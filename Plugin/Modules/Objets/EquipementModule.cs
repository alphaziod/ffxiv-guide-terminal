// `equipement`: the worn gear with item level, melded materia, free slots and the shop upgrades
// that exist for each piece. Read-only.
//
// Average item level rule used here (calculé): the 12 gear slots (main hand, off hand, head, body,
// hands, legs, feet, ears, neck, wrists, two rings) are added and divided by 12, rounded down; the
// soul crystal does not count, an empty slot counts 0, and a two-handed weapon (off hand blocked in
// EquipSlotCategory) counts for both hands. The game's own figure is shown beside it when it was read.

using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

internal sealed partial class EquipementModule : IGuideModule
{
    private const int UpgradesPerPiece = 3;
    private const int GearSlots = 12;

    private static readonly (int Slot, string Label)[] Slots =
    [
        (0, "Arme principale"), (1, "Main secondaire"), (2, "Tête"), (3, "Corps"), (4, "Mains"), (6, "Jambes"), (7, "Pieds"),
        (8, "Boucles d’oreilles"), (9, "Collier"), (10, "Bracelet"), (11, "Anneau droit"), (12, "Anneau gauche"), (13, "Cristal d’âme"),
    ];

    public IReadOnlyCollection<string> Modes => ["equipement"];

    public GuideReply Run(ModuleContext context, GuideRequest request)
    {
        if (context.SnapshotAs<EquipementSnapshot>() is not { } snapshot)
            return GuideReply.Error("Équipement non lu : attends que le personnage soit chargé.");
        var data = context.Data;
        var relations = new ItemRelations(data, context.Character, snapshot.Pieces.Select(piece => piece.ItemId).ToArray());
        var items = data.Sheet<Item>();
        var worn = snapshot.Pieces.GroupBy(piece => piece.Slot).ToDictionary(group => group.Key, group => group.First());

        int Level(WornPiece? piece) => piece is null ? 0 : items.GetRowOrDefault(piece.ItemId) is { } item ? (int)item.LevelItem.RowId : 0;
        var twoHanded = worn.TryGetValue(0, out var main) && items.GetRowOrDefault(main.ItemId) is { } weapon
            && data.Sheet<EquipSlotCategory>().GetRowOrDefault(weapon.EquipSlotCategory.RowId) is { OffHand: -1 };
        var counted = new[] { 0, 1, 2, 3, 4, 6, 7, 8, 9, 10, 11, 12 };
        var sum = counted.Sum(slot => slot == 1 && twoHanded ? Level(main) : Level(worn.GetValueOrDefault(slot)));
        var average = sum / GearSlots;
        var empty = Slots.Where(entry => entry.Slot != 13 && !worn.ContainsKey(entry.Slot) && !(entry.Slot == 1 && twoHanded)).Select(entry => entry.Label).ToArray();

        var lines = new List<string>
        {
            $"Équipement porté — niveau d’objet moyen {average} (calculé) · jeu : {(snapshot.GameItemLevel is { } game ? $"{game} (détecté)" : "non lu")}.",
            "  Règle : somme des 12 emplacements ÷ 12 (arrondi à l’inférieur), cristal d’âme exclu, emplacement vide = 0, arme à deux mains comptée pour les deux mains.",
        };
        var pieces = new List<object>();
        foreach (var (slot, label) in Slots)
        {
            if (!worn.TryGetValue(slot, out var piece) || items.GetRowOrDefault(piece.ItemId) is not { } item)
                continue;
            var materias = piece.Materia.Select(applied => (Applied: applied, Name: MateriaName(data, applied))).ToArray();
            var total = (int)item.MateriaSlotCount;
            var free = Math.Max(0, total - materias.Length);
            var upgrades = relations.Upgrades(piece.ItemId);
            var shown = upgrades.Rows.Take(UpgradesPerPiece).ToArray();
            pieces.Add(new
            {
                emplacement = label, slot, id = piece.ItemId, nom = item.Name.ExtractText(),
                niveauObjet = Level(piece) is > 0 and var level ? (int?)level : null,
                hq = piece.Hq,
                materias = materias.Select(entry => entry.Name).ToArray(),
                materiasDetail = materias.Select(entry => new { materia = (int)entry.Applied.Materia, grade = entry.Applied.Grade + 1, nom = entry.Name }).ToArray(),
                emplacementsLibres = free,
                emplacementsTotal = total,
                surchargePossible = item.IsAdvancedMeldingPermitted,
                etat = piece.ConditionPercent,
                lienSpirituel = piece.SpiritbondPercent,
                ameliorations = shown,
                ameliorationsTotal = upgrades.Total,
            });
            lines.Add($"  {label} : {item.Name.ExtractText()} [#{piece.ItemId}]{(piece.Hq ? " HQ" : "")} · niv. {Level(piece)}"
                + (total > 0 || materias.Length > 0 ? $" · matérias : {(materias.Length == 0 ? "aucune" : string.Join(", ", materias.Select(entry => entry.Name)))} · {free} emplacement(s) libre(s) sur {total}"
                    + (item.IsAdvancedMeldingPermitted ? " (surcharge possible)" : "") : "")
                + (piece.ConditionPercent is { } condition ? $" · état {condition} %" : "")
                + (piece.SpiritbondPercent is { } bond && bond > 0 ? $" · lien spirituel {bond} %" : ""));
            foreach (var entry in upgrades.Rows.Take(UpgradesPerPiece))
                lines.Add($"      amélioration : {Describe(entry)}");
            if (upgrades.Total > UpgradesPerPiece)
                lines.Add($"      … et {upgrades.Total - UpgradesPerPiece} autre(s) échange(s) possible(s) : `ffxiv-guide objet {piece.ItemId}`");
        }
        if (empty.Length > 0)
            lines.Add($"Emplacements vides (comptés 0) : {string.Join(", ", empty)}.");
        if (pieces.Count == 0)
            lines.Add("Aucune pièce lue dans l’équipement porté.");
        return new GuideReply(true, lines)
        {
            Data = new
            {
                niveauObjetMoyen = average,
                niveauObjetJeu = snapshot.GameItemLevel,
                regle = "somme des 12 emplacements ÷ 12 arrondie à l’inférieur ; cristal d’âme exclu ; vide = 0 ; arme à deux mains comptée pour les deux mains",
                fiabilite = "calculé",
                emplacementsVides = empty,
                pieces,
            },
        };
    }

    /// <summary>"Nom [#id] niv. N · coût … · manque … · PNJ — Zone".</summary>
    private static string Describe(UpgradeEntry entry)
    {
        var cost = entry.cout.Select(part => $"{part.nom} ×{part.quantite}" + (part.possede is { } owned ? $" (possédé {owned})" : " (possédé : non lu)"));
        var missing = entry.manque.Select(part => $"{part.nom} ×{part.quantite}").ToArray();
        return $"{entry.resultat.nom} [#{entry.resultat.id}]{(entry.resultat.niveauObjet is { } level ? $" niv. {level}" : "")}"
            + $" · coût : {string.Join(" + ", cost)}"
            + (missing.Length > 0 ? $" · manque {string.Join(", ", missing)}" : entry.assez == true ? " · tu as assez" : "")
            + (entry.pnj is null ? " · PNJ non localisé" : $" · {entry.pnj}{(entry.zone is null ? "" : $" — {entry.zone}")}");
    }

    /// <summary>Name of a melded materia from the Materia sheet (row, grade), in French.</summary>
    private static string MateriaName(GameCatalog data, WornMateria applied)
    {
        var row = data.Sheet<Materia>().GetRowOrDefault(applied.Materia);
        if (row is null || applied.Grade >= row.Value.Item.Count)
            return $"matéria #{applied.Materia} (grade {applied.Grade + 1})";
        return SystemeText.ItemName(data, row.Value.Item[applied.Grade].RowId);
    }
}
