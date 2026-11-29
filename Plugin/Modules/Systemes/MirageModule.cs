// `mirage [texte] [--manquants]`: which glamour appearances the character has (prism box, armoire,
// bags), by name, with the job / level / race restrictions of the item and where to get a missing one.

using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

internal sealed partial class MirageModule : IGuideModule
{
    private const int Cap = 25;
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<GameCatalog, GlamourIndex> Indexes = [];

    public IReadOnlyCollection<string> Modes => ["mirage"];

    /// <summary>The game stores HQ (+1 000 000) and collectable (+500 000) variants under shifted ids.</summary>
    internal static uint Normalize(uint id) => id >= 1_000_000 ? id - 1_000_000 : id >= 500_000 ? id - 500_000 : id;

    /// <summary>The index of this catalog, rebuilt when the answer language (and so the item names) changed.</summary>
    private static GlamourIndex IndexFor(GameCatalog data)
    {
        if (Indexes.TryGetValue(data, out var known) && known.Language == Loc.GameLanguage)
            return known;
        Indexes.Remove(data);
        var built = new GlamourIndex(data);
        Indexes.Add(data, built);
        return built;
    }

    private sealed class GlamourIndex
    {
        internal Lumina.Data.Language Language { get; } = Loc.GameLanguage;
        internal Item[] Items { get; }
        internal IReadOnlyDictionary<uint, uint> CabinetRowByItem { get; }
        internal GlamourIndex(GameCatalog data)
        {
            Items = data.Sheet<Item>().Where(item => item.RowId > 0 && item.IsGlamorous && item.EquipSlotCategory.RowId > 0 && !item.Name.IsEmpty).ToArray();
            var names = data.Sheet<Item>();
            CabinetRowByItem = data.Sheet<Cabinet>().Where(row => row.Item.RowId > 0 && names.GetRowOrDefault(row.Item.RowId) is { Name.IsEmpty: false }).GroupBy(row => row.Item.RowId).ToDictionary(group => group.Key, group => group.First().RowId);
        }
    }

    public GuideReply Run(ModuleContext context, GuideRequest request)
    {
        var data = context.Data;
        var index = IndexFor(data);
        var snapshot = context.SnapshotAs<MirageSnapshot>();
        var cache = new LocalCache<MirageCacheFile>(context.StorageDirectory, "mirage", context.Character.CharacterKey, "mirage.json");
        var file = cache.Load() ?? new MirageCacheFile();
        bool prismLive = false, cabinetLive = false;
        if (snapshot?.PrismItems is { } prismItems)
        {
            file.Prism = prismItems.Distinct().ToList();
            file.PrismReadAt = context.Now;
            prismLive = true;
        }
        if (snapshot?.CabinetItems is { } cabinetItems)
        {
            file.Cabinet = [.. cabinetItems];
            file.CabinetReadAt = context.Now;
            cabinetLive = true;
        }
        if (prismLive || cabinetLive)
            cache.Save(file);
        var prism = file.Prism?.ToHashSet();
        var cabinet = file.Cabinet?.ToHashSet();
        var prismSource = RetainerStore.Provenance(prismLive, file.PrismReadAt, context.Now);
        var cabinetSource = RetainerStore.Provenance(cabinetLive, file.CabinetReadAt, context.Now);

        var lines = new List<string>();
        var query = QuestGraph.Normalize(request.Query);
        var missingOnly = request.Flag("manquants");
        lines.Add(prism is null ? Loc.F("Prisme mirage : {0}.", PrismHint)
            : prism.Count > 1 ? Loc.F("Prisme mirage : {0} objets différents · {1}.", prism.Count, prismSource) : Loc.F("Prisme mirage : {0} objet différent · {1}.", prism.Count, prismSource));
        lines.Add(cabinet is null ? Loc.F("Bahut (armoire) : {0}.", CabinetHint)
            : Loc.F("Bahut (armoire) : {0}/{1} objets rangés · {2}.", cabinet.Count, index.CabinetRowByItem.Count, cabinetSource));

        bool? Has(uint id)
        {
            if (prism?.Contains(id) == true || cabinet?.Contains(id) == true || context.Character.InventoryCount(id) > 0 || context.Character.EquippedItems.Contains(id))
                return true;
            // Not found: only "absent" when every place that could hold it has been read.
            return prism is null || (cabinet is null && index.CabinetRowByItem.ContainsKey(id)) ? null : false;
        }

        if (query.Length == 0)
        {
            if (!missingOnly)
            {
                lines.Add(Loc.T("Chercher une apparence : `ffxiv-guide mirage NOM` ; ce qui manque au bahut : `ffxiv-guide mirage --manquants`."));
                return new GuideReply(true, lines) { Data = new { prisme = prism?.Count, prismeSource = prismSource, bahut = cabinet?.Count, bahutTotal = index.CabinetRowByItem.Count, bahutSource = cabinetSource } };
            }
            if (cabinet is null)
                return new GuideReply(true, lines);
            var missing = index.CabinetRowByItem.Where(pair => !cabinet.Contains(pair.Key))
                .Select(pair => (Item: data.Sheet<Item>().GetRowOrDefault(pair.Key), Order: pair.Value)).Where(pair => pair.Item is { } item && !item.Name.IsEmpty)
                .OrderBy(pair => pair.Order).ToArray();
            lines.Add(Loc.F("Bahut : {0} objet(s) du bahut pas encore rangés (calculé : lignes du bahut moins le contenu {1}).", missing.Length, cabinetSource));
            foreach (var (item, _) in missing.Take(Cap))
                lines.Add("  " + Describe(data, item!.Value, false));
            if (missing.Length > Cap)
                lines.Add("  " + SystemeText.More(missing.Length - Cap, Loc.T("`mirage NOM --manquants` pour la source d’un objet")));
            return new GuideReply(true, lines) { Data = new { bahutManquants = missing.Select(pair => new { objet = pair.Item!.Value.RowId, nom = pair.Item.Value.Name.ExtractText() }), bahutSource = cabinetSource } };
        }

        var matches = index.Items.Where(item => QuestGraph.Normalize(item.Name.ExtractText()).Contains(query, StringComparison.Ordinal))
            .OrderByDescending(item => QuestGraph.Normalize(item.Name.ExtractText()) == query).ThenByDescending(item => item.LevelEquip).ThenBy(item => item.RowId).ToArray();
        if (matches.Length == 0)
            return new GuideReply(true, [.. lines, Loc.F("Aucune apparence ne correspond à « {0} ».", request.Query)]);
        var states = matches.Select(item => (Item: item, Has: Has(item.RowId))).ToArray();
        var shown = (missingOnly ? states.Where(state => state.Has != true) : states).ToArray();
        lines.Add(Loc.F("{0} apparence(s) pour « {1} » : {2} disponible(s), {3} absente(s), {4} inconnue(s) (source non lue).", matches.Length, request.Query, states.Count(state => state.Has == true), states.Count(state => state.Has == false), states.Count(state => state.Has is null)));
        foreach (var (item, has) in shown.Take(Cap))
        {
            var where = new List<string>();
            if (prism?.Contains(item.RowId) == true)
                where.Add(Loc.F("prisme ({0})", prismSource));
            if (cabinet?.Contains(item.RowId) == true)
                where.Add(Loc.F("bahut ({0})", cabinetSource));
            if (context.Character.InventoryCount(item.RowId) > 0 || context.Character.EquippedItems.Contains(item.RowId))
                where.Add(Loc.T("sur toi (sacs ou équipé, détecté)"));
            lines.Add(Loc.F("  {0}{1}", Describe(data, item, has), where.Count > 0 ? Loc.F(" · dans : {0}", string.Join(", ", where)) : ""));
            if (has != true)
                foreach (var source in data.ItemSources(item).Where(source => !source.StartsWith(Loc.T("Échangeable"), StringComparison.Ordinal)).Take(2))
                    lines.Add(Loc.F("      source : {0}", source));
        }
        if (shown.Length > Cap)
            lines.Add("  " + SystemeText.More(shown.Length - Cap, "précise le nom"));
        return new GuideReply(true, lines)
        {
            Data = new
            {
                requete = request.Query, apparences = shown.Take(Cap).Select(state => new { objet = state.Item.RowId, nom = state.Item.Name.ExtractText(), niveau = (int)state.Item.LevelEquip,
                    metier = state.Item.ClassJobCategory.ValueNullable?.Name.ExtractText(), races = Races(data, state.Item), disponible = state.Has }),
                prismeSource = prismSource, bahutSource = cabinetSource,
            },
        };
    }

    private static string PrismHint => Loc.T("non lu : ouvre le prisme mirage une fois");
    private static string CabinetHint => Loc.T("non lu : ouvre le bahut une fois");

    /// <summary>"Nom [#id] — niv. N · Métiers · races" with the availability when known.</summary>
    private static string Describe(GameCatalog data, Item item, bool? has) =>
        Loc.F("{0} [#{1}] — niv. {2} · {3} · {4}", item.Name.ExtractText(), item.RowId, item.LevelEquip, item.ClassJobCategory.ValueNullable?.Name.ExtractText() ?? Loc.T("tous métiers"), Races(data, item)) +
        (has switch { true => Loc.T(" · disponible"), false => Loc.T(" · absent"), _ => Loc.T(" · source non lue") });

    /// <summary>Race and gender restriction in words ("toutes races", "Hyur, Elfe — femmes seulement").</summary>
    private static string Races(GameCatalog data, Item item)
    {
        if (item.EquipRestriction.ValueNullable is not { RowId: > 0 } restriction)
            return Loc.T("toutes races");
        var allowed = new[] { restriction.Hyur, restriction.Elezen, restriction.Lalafell, restriction.Miqote, restriction.Roegadyn, restriction.AuRa, restriction.Hrothgar, restriction.Viera };
        var races = data.Sheet<Race>();
        var names = allowed.Select((ok, position) => ok ? races.GetRowOrDefault((uint)position + 1)?.Masculine.ExtractText() : null).OfType<string>().ToArray();
        var who = allowed.All(ok => ok) ? Loc.T("toutes races") : string.Join(", ", names);
        var gender = restriction.Male && restriction.Female ? "" : restriction.Male ? Loc.T(" — hommes seulement") : restriction.Female ? Loc.T(" — femmes seulement") : "";
        return who + gender;
    }
}
