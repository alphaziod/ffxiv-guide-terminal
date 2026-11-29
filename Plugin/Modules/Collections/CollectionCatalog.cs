// What can be collected, built from the French game sheets: one "kind" per collection
// (mounts, minions, emotes…), each with its obtainable entries and the items that unlock them.
//
// Links between an unlock item and the thing it unlocks come from Item.ItemAction (the action
// type is the first column, named "Action" by Lumina; Data[0] is the target id) or from
// Item.AdditionalData (orchestrion rolls, glasses). They were checked against real items
// (e.g. "Sifflet chocobo" -> mount 1, "Méthode de coiffure “Boucles”" -> unlock link 287).

using System.Runtime.CompilerServices;
using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

/// <summary>One obtainable element. <see cref="Probe"/> is the sheet row given to IUnlockState (it differs from Id for hairstyles).</summary>
internal sealed record CollectionEntry(uint Id, uint Probe, string Name, uint[] Items, uint[] Quests, string? Note = null);

/// <param name="Key">Stable key used in the snapshot and in --json ("montures").</param>
/// <param name="Excluded">Sheet rows left out of the totals (empty or unused lines).</param>
internal sealed record CollectionKind(string Key, string Label, string[] Aliases, IReadOnlyList<CollectionEntry> Entries, int Excluded, string ExclusionReason)
{
    /// <summary>Label and exclusion reason in the answer language (the stored texts are French, like the keys on disk).</summary>
    internal string Display => Loc.T(Label);
    internal string ExclusionDisplay => Loc.T(ExclusionReason);
}

internal sealed class CollectionCatalog
{
    // ItemAction types (first column of the ItemAction sheet) that unlock a collection element.
    private const uint MountAction = 1322, MinionAction = 853, CardAction = 3357, OrnamentAction = 20086,
        BuddyEquipAction = 1013, UnlockLinkAction = 2633, GlassesAction = 37312;
    private const uint OrchestrionRollCategory = 94;

    private static readonly LanguageCache<CollectionCatalog> Cache = new();

    internal static CollectionCatalog For(GameCatalog data) => Cache.Get(data, static key => new CollectionCatalog(key));

    internal IReadOnlyList<CollectionKind> Kinds { get; }

    /// <summary>Achievements that give each title (Achievement.Title), by title id.</summary>
    internal ILookup<uint, string> TitleAchievements { get; private set; } = Array.Empty<string>().ToLookup(_ => 0u);

    /// <summary>Item (unlock object) name by id, from the French sheet.</summary>
    internal string ItemName(uint id) => items.GetValueOrDefault(id).Name ?? Loc.F("objet #{0}", id);

    private readonly Dictionary<uint, (string Name, uint ItemAction)> items = [];

    private CollectionCatalog(GameCatalog data)
    {
        var byAction = new Dictionary<(uint Type, uint Target), List<uint>>();
        var orchestrion = new Dictionary<uint, List<uint>>();
        var glasses = new Dictionary<uint, List<uint>>();
        foreach (var item in data.Sheet<Item>())
        {
            if (item.Name.IsEmpty)
                continue;
            var type = item.ItemAction.RowId > 0 ? item.ItemAction.ValueNullable?.Action.RowId ?? 0 : 0;
            items[item.RowId] = (item.Name.ExtractText(), type);
            if (item.ItemAction.RowId > 0 && item.ItemAction.ValueNullable is { } action)
            {
                if (type is MountAction or MinionAction or CardAction or OrnamentAction or BuddyEquipAction or UnlockLinkAction && action.Data[0] > 0)
                    Add(byAction, (type, action.Data[0]), item.RowId);
                else if (type == GlassesAction && item.AdditionalData.RowId > 0)
                    Add(glasses, item.AdditionalData.RowId, item.RowId);
            }
            if (item.ItemUICategory.RowId == OrchestrionRollCategory && item.AdditionalData.RowId > 0)
                Add(orchestrion, item.AdditionalData.RowId, item.RowId);
        }
        uint[] Of(uint type, uint target) => byAction.TryGetValue((type, target), out var list) ? [.. list] : [];

        var emoteQuests = data.Sheet<Quest>().Where(quest => quest.RowId >= 65_536 && quest.EmoteReward.RowId > 0)
            .ToLookup(quest => quest.EmoteReward.RowId, quest => quest.RowId);

        var kinds = new List<CollectionKind>();

        var mounts = data.Sheet<Mount>().Where(row => row.RowId > 0).ToArray();
        var mountRows = mounts.Where(row => row.Icon > 0 && !row.Singular.IsEmpty).ToArray();
        kinds.Add(new("montures", "Montures", ["monture", "montures", "mount", "mounts"],
            [.. mountRows.Select(row => new CollectionEntry(row.RowId, row.RowId, row.Singular.ExtractText(), Of(MountAction, row.RowId), [])).OrderBy(Name)],
            mounts.Length - mountRows.Length, "lignes sans nom ni icône"));

        var minions = data.Sheet<Companion>().Where(row => row.RowId > 0).ToArray();
        var minionRows = minions.Where(row => row.Icon > 0 && !row.Singular.IsEmpty).ToArray();
        kinds.Add(new("mini-familiers", "Mini-familiers", ["mini-familier", "mini-familiers", "minifamilier", "familier", "familiers", "minion", "minions", "mascotte", "mascottes"],
            [.. minionRows.Select(row => new CollectionEntry(row.RowId, row.RowId, row.Singular.ExtractText(), Of(MinionAction, row.RowId), [])).OrderBy(Name)],
            minions.Length - minionRows.Length, "lignes sans nom ni icône"));

        // Emotes with UnlockLink 0 are known by every character: they are not a collection to complete.
        var emotes = data.Sheet<Emote>().Where(row => row.RowId > 0 && !row.Name.IsEmpty).ToArray();
        var emoteRows = emotes.Where(row => row.Icon > 0 && row.UnlockLink > 0).ToArray();
        kinds.Add(new("emotes", "Émotes", ["emote", "emotes", "emotion", "emotions"],
            [.. emoteRows.Select(row => new CollectionEntry(row.RowId, row.RowId, row.Name.ExtractText(), Of(UnlockLinkAction, row.UnlockLink), [.. emoteQuests[row.RowId]])).OrderBy(Name)],
            emotes.Length - emoteRows.Length, "émotes connues de tous les personnages dès le départ"));

        // Hairstyles: one entry per unlock link (every race/gender row shares it); only those unlocked by an item.
        var customizes = data.Sheet<CharaMakeCustomize>().Where(row => row.UnlockLink > 0).ToArray();
        var hair = customizes.GroupBy(row => (uint)row.UnlockLink)
            .Select(group => (Link: group.Key, Probe: group.Min(row => row.RowId), Items: Of(UnlockLinkAction, group.Key)))
            .Where(entry => entry.Items.Length > 0).ToArray();
        kinds.Add(new("coiffures", "Coiffures", ["coiffure", "coiffures", "cheveux", "hairstyle", "hairstyles"],
            [.. hair.Select(entry => new CollectionEntry(entry.Link, entry.Probe, HairName(items[entry.Items[0]].Name), entry.Items, [])).OrderBy(Name)],
            customizes.Select(row => row.UnlockLink).Distinct().Count() - hair.Length, "options sans objet de déblocage connu (cérémonie, événements…)"));

        var orchestrions = data.Sheet<Orchestrion>().Where(row => row.RowId > 0).ToArray();
        var orchestrionRows = orchestrions.Where(row => !row.Name.IsEmpty).ToArray();
        kinds.Add(new("orchestrions", "Partitions d’orchestrion", ["orchestrion", "orchestrions", "partition", "partitions", "musique", "musiques", "rouleau", "rouleaux"],
            [.. orchestrionRows.Select(row => new CollectionEntry(row.RowId, row.RowId, row.Name.ExtractText(), orchestrion.TryGetValue(row.RowId, out var list) ? [.. list] : [], [])).OrderBy(Name)],
            orchestrions.Length - orchestrionRows.Length, "lignes vides"));

        var cards = data.Sheet<TripleTriadCard>().Where(row => row.RowId > 0).ToArray();
        var residents = data.Sheet<TripleTriadCardResident>();
        var cardRows = cards.Where(row => !row.Name.IsEmpty && residents.GetRowOrDefault(row.RowId) is { Order: > 0 }).ToArray();
        kinds.Add(new("cartes", "Cartes de Triple Triade", ["carte", "cartes", "triple triade", "triad", "cartes triple triade"],
            [.. cardRows.Select(row => new CollectionEntry(row.RowId, row.RowId, row.Name.ExtractText(), Of(CardAction, row.RowId), [])).OrderBy(Name)],
            cards.Length - cardRows.Length, "cartes sans ordre d’affichage dans le jeu"));

        var ornaments = data.Sheet<Ornament>().Where(row => row.RowId > 0).ToArray();
        var ornamentRows = ornaments.Where(row => row.Icon > 0 && !row.Singular.IsEmpty).ToArray();
        kinds.Add(new("accessoires", "Accessoires de mode", ["accessoire", "accessoires", "accessoire de mode", "accessoires de mode", "ornement", "ornements", "ornament", "ornaments"],
            [.. ornamentRows.Select(row => new CollectionEntry(row.RowId, row.RowId, row.Singular.ExtractText(), Of(OrnamentAction, row.RowId), [])).OrderBy(Name)],
            ornaments.Length - ornamentRows.Length, "lignes sans nom ni icône"));

        var allGlasses = data.Sheet<Glasses>().Where(row => row.RowId > 0).ToArray();
        var glassesRows = allGlasses.Where(row => !row.Name.IsEmpty).ToArray();
        kinds.Add(new("lunettes", "Lunettes", ["lunette", "lunettes", "glasses"],
            [.. glassesRows.Select(row => new CollectionEntry(row.RowId, row.RowId, row.Name.ExtractText(), glasses.TryGetValue(row.RowId, out var list) ? [.. list] : [], [])).OrderBy(Name)],
            allGlasses.Length - glassesRows.Length, "lignes vides"));

        var buddies = data.Sheet<BuddyEquip>().Where(row => row.RowId > 0 || !row.Name.IsEmpty).ToArray();
        var buddyRows = buddies.Where(row => !row.Name.IsEmpty && row.Order > 0).ToArray();
        kinds.Add(new("bardes", "Bardes de chocobo", ["barde", "bardes", "barde de chocobo", "bardes de chocobo", "chocobo", "harnachement"],
            [.. buddyRows.Select(row => new CollectionEntry(row.RowId, row.RowId, row.Name.ExtractText(), Of(BuddyEquipAction, row.RowId), [])).OrderBy(Name)],
            buddies.Length - buddyRows.Length, "lignes vides ou sans ordre d’affichage"));

        var guffins = data.Sheet<McGuffin>().Where(row => row.RowId > 0).ToArray();
        var guffinNames = data.Sheet<McGuffinUIData>();
        var guffinRows = guffins.Where(row => row.UIData.RowId > 0 && guffinNames.GetRowOrDefault(row.UIData.RowId) is { Name.IsEmpty: false }).ToArray();
        kinds.Add(new("souvenirs", "Souvenirs", ["souvenir", "souvenirs", "mcguffin", "carnet", "carnets"],
            [.. guffinRows.Select(row => new CollectionEntry(row.RowId, row.RowId, guffinNames.GetRow(row.UIData.RowId).Name.ExtractText(), [], [])).OrderBy(Name)],
            guffins.Length - guffinRows.Length, "lignes vides"));

        // Titles: shown "masculin / féminin" when the two forms differ; almost all come from achievements.
        TitleAchievements = data.Sheet<Achievement>().Where(row => row.Title.RowId > 0 && !row.Name.IsEmpty)
            .ToLookup(row => row.Title.RowId, row => row.Name.ExtractText());
        var titles = data.Sheet<Title>().Where(row => row.RowId > 0).ToArray();
        var titleRows = titles.Where(row => !row.Masculine.IsEmpty).ToArray();
        kinds.Add(new("titres", "Titres", ["titre", "titres", "title", "titles"],
            [.. titleRows.Select(row => new CollectionEntry(row.RowId, row.RowId, TitleName(row.Masculine.ExtractText(), row.Feminine.ExtractText()), [], [])).OrderBy(Name)],
            titles.Length - titleRows.Length, "lignes vides"));

        // Portrait (banner) parts: rows without unlock condition are given to everyone, so they are not counted.
        var frames = data.Sheet<BannerFrame>().Where(row => row.RowId > 0 && !row.Name.IsEmpty).ToArray();
        var frameRows = frames.Where(row => row.UnlockCondition.RowId > 0).ToArray();
        kinds.Add(new("cadres", "Cadres de portrait", ["cadre", "cadres", "cadre de portrait", "cadres de portrait", "frame", "frames"],
            [.. frameRows.Select(row => new CollectionEntry(row.RowId, row.RowId, row.Name.ExtractText(), [], [])).OrderBy(Name)],
            frames.Length - frameRows.Length, "disponibles pour tous dès le départ"));
        var backgrounds = data.Sheet<BannerBg>().Where(row => row.RowId > 0 && !row.Name.IsEmpty).ToArray();
        var backgroundRows = backgrounds.Where(row => row.UnlockCondition.RowId > 0).ToArray();
        kinds.Add(new("fonds", "Fonds de portrait", ["fond", "fonds", "fond de portrait", "fonds de portrait", "background", "backgrounds"],
            [.. backgroundRows.Select(row => new CollectionEntry(row.RowId, row.RowId, row.Name.ExtractText(), [], [])).OrderBy(Name)],
            backgrounds.Length - backgroundRows.Length, "disponibles pour tous dès le départ"));
        var decorations = data.Sheet<BannerDecoration>().Where(row => row.RowId > 0 && !row.Name.IsEmpty).ToArray();
        var decorationRows = decorations.Where(row => row.UnlockCondition.RowId > 0).ToArray();
        kinds.Add(new("decorations", "Décorations de portrait", ["decoration", "decorations", "décoration", "décorations", "accessoire de portrait"],
            [.. decorationRows.Select(row => new CollectionEntry(row.RowId, row.RowId, row.Name.ExtractText(), [], [])).OrderBy(Name)],
            decorations.Length - decorationRows.Length, "disponibles pour tous dès le départ"));

        Kinds = kinds;
        return;

        static string TitleName(string masculine, string feminine) =>
            feminine.Length == 0 || feminine == masculine ? masculine : $"{masculine} / {feminine}";

        static string Name(CollectionEntry entry) => entry.Name;
        static void Add<TKey>(Dictionary<TKey, List<uint>> map, TKey key, uint value) where TKey : notnull
        {
            if (!map.TryGetValue(key, out var list))
                map[key] = list = [];
            list.Add(value);
        }
    }

    /// <summary>"Méthode de coiffure “Boucles”" -> "Boucles".</summary>
    private static string HairName(string itemName)
    {
        var open = itemName.IndexOf('“');
        var close = itemName.LastIndexOf('”');
        return open >= 0 && close > open ? itemName[(open + 1)..close] : itemName;
    }

    /// <summary>Finds the kind a player typed ("montures", "mini familier", "Carte"…), or null.</summary>
    internal CollectionKind? Find(string word)
    {
        var key = CollectionsText.Key(word);
        return key.Length == 0 ? null : Kinds.FirstOrDefault(kind => kind.Aliases.Any(alias => CollectionsText.Key(alias) == key)
            || CollectionsText.Key(kind.Label) == key || kind.Key == key);
    }
}
