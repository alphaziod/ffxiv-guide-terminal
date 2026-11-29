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
            return GuideReply.Error(Loc.T("Équipement non lu : attends que le personnage soit chargé."));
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
        var empty = Slots.Where(entry => entry.Slot != 13 && !worn.ContainsKey(entry.Slot) && !(entry.Slot == 1 && twoHanded)).Select(entry => Loc.T(entry.Label)).ToArray();

        var lines = new List<string>
        {
            Loc.F("Équipement porté — niveau d’objet moyen {0} (calculé) · jeu : {1}.", average,
                snapshot.GameItemLevel is { } game ? Loc.F("{0} (détecté)", game) : Loc.T("non lu")),
            Loc.T("  Règle : somme des 12 emplacements ÷ 12 (arrondi à l’inférieur), cristal d’âme exclu, emplacement vide = 0, arme à deux mains comptée pour les deux mains."),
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
                emplacement = Loc.T(label), slot, id = piece.ItemId, nom = item.Name.ExtractText(),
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
            var materiaText = total > 0 || materias.Length > 0
                ? Loc.F(" · matérias : {0} · {1} emplacement(s) libre(s) sur {2}", materias.Length == 0 ? Loc.T("aucune") : string.Join(", ", materias.Select(entry => entry.Name)), free, total)
                    + (item.IsAdvancedMeldingPermitted ? Loc.T(" (surcharge possible)") : "")
                : "";
            lines.Add(Loc.F("  {0} : {1} [#{2}]{3} · niv. {4}{5}{6}{7}", Loc.T(label), item.Name.ExtractText(), piece.ItemId, piece.Hq ? " HQ" : "", Level(piece), materiaText,
                piece.ConditionPercent is { } condition ? Loc.F(" · état {0} %", condition) : "",
                piece.SpiritbondPercent is { } bond && bond > 0 ? Loc.F(" · lien spirituel {0} %", bond) : ""));
            foreach (var entry in upgrades.Rows.Take(UpgradesPerPiece))
                lines.Add(Loc.F("      amélioration : {0}", Describe(entry)));
            if (upgrades.Total > UpgradesPerPiece)
                lines.Add(Loc.F("      … et {0} autre(s) échange(s) possible(s) : `ffxiv-guide objet {1}`", upgrades.Total - UpgradesPerPiece, piece.ItemId));
        }
        if (empty.Length > 0)
            lines.Add(Loc.F("Emplacements vides (comptés 0) : {0}.", string.Join(", ", empty)));
        if (pieces.Count == 0)
            lines.Add(Loc.T("Aucune pièce lue dans l’équipement porté."));
        return new GuideReply(true, lines)
        {
            Data = new
            {
                niveauObjetMoyen = average,
                niveauObjetJeu = snapshot.GameItemLevel,
                regle = Loc.T("somme des 12 emplacements ÷ 12 arrondie à l’inférieur ; cristal d’âme exclu ; vide = 0 ; arme à deux mains comptée pour les deux mains"),
                fiabilite = "calculé",
                emplacementsVides = empty,
                pieces,
            },
        };
    }

    /// <summary>"Nom [#id] niv. N · coût … · manque … · PNJ — Zone".</summary>
    private static string Describe(UpgradeEntry entry)
    {
        var cost = entry.cout.Select(part => Loc.F("{0} ×{1}", part.nom, part.quantite)
            + (part.possede is { } owned ? Loc.F(" (possédé {0})", owned) : Loc.T(" (possédé : non lu)")));
        var missing = entry.manque.Select(part => Loc.F("{0} ×{1}", part.nom, part.quantite)).ToArray();
        return Loc.F("{0} [#{1}]{2} · coût : {3}{4}{5}", entry.resultat.nom, entry.resultat.id,
            entry.resultat.niveauObjet is { } level ? Loc.F(" niv. {0}", level) : "", string.Join(" + ", cost),
            missing.Length > 0 ? Loc.F(" · manque {0}", string.Join(", ", missing)) : entry.assez == true ? Loc.T(" · tu as assez") : "",
            entry.pnj is null ? Loc.T(" · PNJ non localisé") : Loc.F(" · {0}{1}", entry.pnj, entry.zone is null ? "" : Loc.F(" — {0}", entry.zone)));
    }

    /// <summary>Name of a melded materia from the Materia sheet (row, grade), in French.</summary>
    private static string MateriaName(GameCatalog data, WornMateria applied)
    {
        var row = data.Sheet<Materia>().GetRowOrDefault(applied.Materia);
        if (row is null || applied.Grade >= row.Value.Item.Count)
            return Loc.F("matéria #{0} (grade {1})", applied.Materia, applied.Grade + 1);
        return SystemeText.ItemName(data, row.Value.Item[applied.Grade].RowId);
    }
}
