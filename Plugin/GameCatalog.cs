// Read-only access to the French game sheets, plus the lazily built indexes shared by all commands.

using System.Globalization;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using Dalamud.Utility;
using Lumina;
using Lumina.Data;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using Lumina.Text.Payloads;
using Lumina.Text.ReadOnly;

namespace GuideFFXIVTerminal;

internal sealed class GameCatalog(GameData game, string? supplementalPath = null, Action<Exception>? reportSupplementalError = null)
{
    private readonly Lazy<SupplementalCatalog> supplemental = new(() => SupplementalCatalog.Load(supplementalPath, reportSupplementalError));

    /// <summary>The game files, for the static cache (fingerprints, other languages).</summary>
    internal GameData Game => game;

    /// <summary>A sheet in another client language (English names for searches…), or null when the language is missing.</summary>
    internal ExcelSheet<T>? SheetIn<T>(Lumina.Data.Language language) where T : struct, IExcelRow<T>
    {
        try
        {
            return game.GetExcelSheet<T>(language);
        }
        catch (Exception error) when (error is ArgumentException or KeyNotFoundException or InvalidOperationException or NotSupportedException)
        {
            return null;
        }
    }
    internal SupplementalCatalog Supplemental => supplemental.Value;

    private FlightIndex? flights;
    internal FlightIndex Flights => flights ??= new(this);

    private ZoneIndex? zones;
    internal ZoneIndex Zones => zones ??= new(this);

    private SourceIndex? sources;
    internal SourceIndex Sources => sources ??= new(this);

    private CraftIndex? crafts;
    internal CraftIndex Crafts => crafts ??= new(this);

    private Dictionary<uint, StarterQuest>? starters;

    /// <summary>Introduction quests tied to a starting class or city.</summary>
    internal IReadOnlyCollection<StarterQuest> StarterQuests => (starters ??= BuildStarters()).Values;
    internal StarterQuest? StarterQuest(uint questId) => (starters ??= BuildStarters()).GetValueOrDefault(questId);

    private Dictionary<uint, StarterQuest> BuildStarters() => Sheet<Quest>().Where(row => row.RowId >= 65_536)
        .Select(GuideFFXIVTerminal.StarterQuest.From).OfType<StarterQuest>().ToDictionary(starter => starter.Id);

    /// <summary>Items a quest script asks to bring (RITEM0, RITEM1… parameters).</summary>
    internal IEnumerable<uint> QuestScriptItems(Quest quest) => quest.QuestParams
        .Where(parameter => parameter.ScriptInstruction.ExtractText().StartsWith("RITEM", StringComparison.Ordinal) && parameter.ScriptArg > 0)
        .Select(parameter => parameter.ScriptArg).Distinct();

    private Dictionary<uint, int>? unlockVariants;

    /// <summary>
    /// The class a quest unlocks when that quest is one of several variants for the same class
    /// (starting class intro, city opening, "join later" guild quest...). Null for any other quest,
    /// including single job unlock quests: owning such a job means its only quest is already done.
    /// </summary>
    internal uint? UnlockVariantOf(Quest quest)
    {
        var classId = quest.ClassJobUnlock.RowId;
        if (classId == 0)
            return null;
        unlockVariants ??= Sheet<Quest>().Where(row => row.ClassJobUnlock.RowId > 0)
            .GroupBy(row => row.ClassJobUnlock.RowId).ToDictionary(group => group.Key, group => group.Count());
        return unlockVariants.GetValueOrDefault(classId) > 1 ? classId : null;
    }

    private uint[]? questIds;
    internal uint[] QuestIds => questIds ??= Graph.Quests.Keys.ToArray();

    private QuestGraph? graph;
    internal QuestGraph Graph => graph ??= BuildGraph();

    private Language language = Language.French;

    /// <summary>Game data in the answer language. Every index built from names is rebuilt after a change.</summary>
    internal void UseLanguage(Language wanted)
    {
        if (wanted == language)
            return;
        language = wanted;
        flights = null;
        zones = null;
        sources = null;
        crafts = null;
        starters = null;
        unlockVariants = null;
        questIds = null;
        graph = null;
    }

    internal ExcelSheet<T> Sheet<T>(string? name = null) where T : struct, IExcelRow<T> =>
        game.GetExcelSheet<T>(language, name) ?? throw new InvalidDataException(Loc.F("Table FFXIV manquante : {0}.", name ?? typeof(T).Name));

    internal QuestGraph BuildGraph() => new(Sheet<Quest>()
        .Where(row => row.RowId >= 65_536 && !string.IsNullOrWhiteSpace(row.Name.ExtractText()))
        .Select(row =>
        {
            // These conditions are documented in patch notes 2.2 and 2.45 and absent from PreviousQuest.
            var (previous, any) = row.RowId switch
            {
                66971u => (new uint[] { 66655, 66656, 66657, 66658, 66659, 66660, 66661, 66662, 66663, 67115 }, true),
                65897u => (new uint[] { 65893, 65894, 65895, 65896 }, false),
                _ => (row.PreviousQuest.Where(quest => quest.RowId != 0).Select(quest => quest.RowId).Distinct().ToArray(),
                    row.PreviousQuestJoin == 2),
            };
            return new QuestNode(row.RowId, row.Name.ExtractText(), row.JournalGenre.RowId, previous, any, row.SortKey);
        }));

    [SuppressMessage("Interoperability", "CA1416", Justification = "MapUtil.WorldToMap performs managed coordinate arithmetic and is exercised by the Linux data test.")]
    internal string? Position(Level? level)
    {
        if (level is not { } spot)
            return null;
        var territory = Sheet<TerritoryType>().GetRowOrDefault(spot.Territory.RowId);
        var map = Sheet<Map>().GetRowOrDefault(spot.Map.RowId > 0 ? spot.Map.RowId : territory?.Map.RowId ?? 0);
        var zone = Place(territory?.PlaceName.RowId ?? 0);
        var area = Place(map?.PlaceNameSub.RowId ?? 0);
        var name = string.IsNullOrWhiteSpace(zone) ? Place(map?.PlaceName.RowId ?? 0) : zone;
        if (!string.IsNullOrWhiteSpace(area) && !string.Equals(name, area, StringComparison.Ordinal))
            name = string.IsNullOrWhiteSpace(name) ? area : $"{name}, {area}";
        if (map is not { SizeFactor: > 0 } current)
            return name;
        var point = MapUtil.WorldToMap(new Vector2(spot.X, spot.Z), current);
        return FormattableString.Invariant($"{name} (X {point.X:F1} · Y {point.Y:F1})").TrimStart();
    }

    internal MapPin Pin(Level level, string label)
    {
        var territory = Sheet<TerritoryType>().GetRowOrDefault(level.Territory.RowId);
        var mapId = level.Map.RowId > 0 ? level.Map.RowId : territory?.Map.RowId ?? 0;
        return new MapPin(level.Territory.RowId, mapId, new Vector2(level.X, level.Z), $"{label} — {Position(level) ?? Zone(level.Territory.RowId)}");
    }

    internal MapPin? Pin(uint territoryId, Vector2 world, string label, int radius = 0)
    {
        var mapId = Sheet<TerritoryType>().GetRowOrDefault(territoryId)?.Map.RowId ?? 0;
        if (mapId == 0)
            return null;
        var at = Coordinates(mapId, world);
        var place = at is null ? Zone(territoryId) : $"{Zone(territoryId)} ({at})";
        return new MapPin(territoryId, mapId, world, $"{label} — {place}", radius);
    }

    /// <summary>Converts in-game map coordinates (the X/Y shown on the map) to a world position.</summary>
    internal Vector2? MapToWorld(uint territoryId, Vector2 mapPoint)
    {
        if (Sheet<Map>().GetRowOrDefault(Sheet<TerritoryType>().GetRowOrDefault(territoryId)?.Map.RowId ?? 0) is not { SizeFactor: > 0 } map)
            return null;
        var scale = map.SizeFactor / 100f;
        float Axis(float value, short offset) => ((value - 1f) * scale / 41f * 2048f - 1024f) / scale - offset;
        return new Vector2(Axis(mapPoint.X, map.OffsetX), Axis(mapPoint.Y, map.OffsetY));
    }

    [SuppressMessage("Interoperability", "CA1416", Justification = "Calcul managé.")]
    internal string? Coordinates(uint mapId, Vector2 world)
    {
        if (Sheet<Map>().GetRowOrDefault(mapId) is not { SizeFactor: > 0 } map)
            return null;
        var point = MapUtil.WorldToMap(world, map);
        return FormattableString.Invariant($"X {point.X:F1} · Y {point.Y:F1}");
    }

    /// <summary>World position of a fishing spot.</summary>
    /// <remarks>FishingSpot stores pixels on the 2048 × 2048 map texture, like MapMarker.</remarks>
    internal Vector2? FishingSpotWorld(FishingSpot spot)
    {
        if (spot.X == 0 && spot.Z == 0)
            return null;
        if (Sheet<Map>().GetRowOrDefault(Sheet<TerritoryType>().GetRowOrDefault(spot.TerritoryType.RowId)?.Map.RowId ?? 0) is not { SizeFactor: > 0 } map)
            return null;
        var scale = map.SizeFactor / 100f;
        return new Vector2((spot.X - 1024f) / scale - map.OffsetX, (spot.Z - 1024f) / scale - map.OffsetY);
    }

    /// <summary>True for a playable zone that has a map and a name.</summary>
    internal bool IsMappedZone(uint territoryId) =>
        territoryId > 1 && Sheet<TerritoryType>().GetRowOrDefault(territoryId) is { } row && row.Map.RowId > 0 && row.PlaceName.RowId > 0;

    /// <summary>Gil vendors selling the item, with their position.</summary>
    internal IEnumerable<MapPin> Vendors(uint itemId)
    {
        var index = Sources;
        var names = Sheet<ENpcResident>();
        var npcs = index.ShopItems[itemId].Select(row => row.RowId).Distinct().SelectMany(shop => index.NpcsByShop[shop]).Distinct();
        foreach (var npc in npcs)
        {
            var person = names.GetRowOrDefault(npc)?.Singular.ExtractText();
            if (string.IsNullOrWhiteSpace(person) || index.NpcLevels[npc].FirstOrDefault() is not { RowId: > 0 } level)
                continue;
            yield return Pin(level, Loc.F("Vendeur {0}", person)) with { Icon = MapIcons.Vendor };
        }
    }

    internal string? StartingPoint(Quest row)
    {
        var npc = Sheet<ENpcResident>().GetRowOrDefault(row.IssuerStart.RowId)?.Singular.ExtractText();
        return Join(npc, Position(row.IssuerLocation.ValueNullable));
    }

    internal string? Zone(uint territoryId) =>
        Place(Sheet<TerritoryType>().GetRowOrDefault(territoryId)?.PlaceName.RowId ?? 0);

    internal string? Place(uint id) => id == 0 ? null : Sheet<PlaceName>().GetRowOrDefault(id)?.Name.ExtractText();

    internal IEnumerable<GilShopItem> GilShopItems() =>
        game.GetSubrowExcelSheet<GilShopItem>(language)?.Flatten() ?? Enumerable.Empty<GilShopItem>();

    internal IEnumerable<T> Subrows<T>() where T : struct, IExcelSubrow<T> =>
        game.GetSubrowExcelSheet<T>(language)?.Flatten() ?? Enumerable.Empty<T>();

    internal IEnumerable<MapMarker> MapMarkers() =>
        game.GetSubrowExcelSheet<MapMarker>(language)?.Flatten() ?? Enumerable.Empty<MapMarker>();

    internal string? ClassJobAbbreviation(uint id) =>
        game.GetExcelSheet<ClassJob>(Language.English)?.GetRowOrDefault(id)?.Abbreviation.ExtractText();

    /// <summary>
    /// Text of a game string with its item/NPC references (noun and sheet macros) replaced by the name in the answer
    /// language; ExtractText alone drops them and leaves a hole ("Obtenir  en participant…").
    /// </summary>
    internal string ResolveText(ReadOnlySeString text)
    {
        var result = new System.Text.StringBuilder();
        foreach (var payload in text)
        {
            if (payload.Type == ReadOnlySePayloadType.Macro && payload.MacroCode is MacroCode.JaNoun or MacroCode.EnNoun or MacroCode.DeNoun or MacroCode.FrNoun or MacroCode.ChNoun or MacroCode.Sheet
                && payload.TryGetExpression(out var sheetExpression, out var second, out var third, out var fourth)
                && sheetExpression.TryGetString(out var sheetName))
            {
                var plainSheet = payload.MacroCode == MacroCode.Sheet;
                var rowExpression = plainSheet ? second : third;
                if (!rowExpression.TryGetUInt(out var rowId))
                {
                    result.Append(Loc.T("(objet inconnu)"));
                    continue;
                }
                var article = plainSheet || !second.TryGetUInt(out var articleType) ? 2u : articleType;
                var count = plainSheet || !fourth.TryGetUInt(out var amount) ? 1u : amount;
                var name = NounName(sheetName.ExtractText(), rowId, article, count);
                result.Append(name ?? Loc.F("(objet n° {0})", rowId));
                continue;
            }
            var envelope = new byte[payload.EnvelopeByteLength];
            payload.WriteEnvelopeTo(envelope);
            result.Append(new ReadOnlySeString(envelope).ExtractText());
        }
        return result.ToString();
    }

    /// <summary>Name of an item, key item or NPC with its article (articleType 0 definite, 1 indefinite, 2 none), or null when unknown.</summary>
    private string? NounName(string sheetName, uint rowId, uint articleType, uint count)
    {
        (string Singular, string Plural, string Name, bool Vowel, sbyte Gender)? noun = sheetName switch
        {
            "EventItem" => Sheet<EventItem>().GetRowOrDefault(rowId) is { } row ? (row.Singular.ExtractText(), row.Plural.ExtractText(), row.Name.ExtractText(), row.StartsWithVowel != 0, row.Article) : null,
            "Item" => Sheet<Item>().GetRowOrDefault(rowId) is { } row ? (row.Singular.ExtractText(), row.Plural.ExtractText(), row.Name.ExtractText(), row.StartsWithVowel != 0, row.Article) : null,
            "BNpcName" => Sheet<BNpcName>().GetRowOrDefault(rowId) is { } row ? (row.Singular.ExtractText(), row.Plural.ExtractText(), "", row.StartsWithVowel != 0, row.Article) : null,
            "ENpcResident" => Sheet<ENpcResident>().GetRowOrDefault(rowId) is { } row ? (row.Singular.ExtractText(), row.Plural.ExtractText(), "", row.StartsWithVowel != 0, row.Article) : null,
            _ => null,
        };
        if (noun is not { } found)
            return null;
        var plural = count > 1 && found.Plural.Length > 0;
        var word = plural ? found.Plural : found.Singular;
        if (word.Length == 0)
            word = found.Name;
        if (word.Length == 0)
            return null;
        switch (language)
        {
            case Language.French when articleType < 2:
                return (plural, articleType) switch
                {
                    (true, 1) => "des " + word,
                    (true, _) => "les " + word,
                    (_, 1) => (found.Gender == 1 ? "une " : "un ") + word,
                    _ => found.Vowel ? "l'" + word : (found.Gender == 1 ? "la " : "le ") + word,
                };
            case Language.English when articleType < 2:
                return articleType == 1 ? (plural ? word : (found.Vowel ? "an " : "a ") + word) : "the " + word;
            case Language.German:
                // Singular carries declension tags such as "dubios[a] Notiz": the dictionary form (Name) avoids half-resolved text.
                return found.Name.Length > 0 ? found.Name : word;
            default:
                return word;
        }
    }

    internal IEnumerable<string> ActiveObjectives(Quest quest, byte sequence)
    {
        var id = quest.Id.ExtractText();
        if (id.Length < 5 || !int.TryParse(id.AsSpan(id.Length - 5), NumberStyles.None, CultureInfo.InvariantCulture, out var index))
            yield break;
        var name = $"quest/{index / 100:000}/{id}";
        if (!game.Excel.SheetNames.Contains(name, StringComparer.OrdinalIgnoreCase))
            yield break;

        // The journal objective shown at sequence N is the one that completes at N (seen in game: at sequence 3
        // of "Le mal rongeur d'âme", Yaana waits in Solution Neuf, the step completing at 3, not the next one).
        var steps = quest.TodoParams
            .Select((step, slot) => (Step: step, Slot: slot))
            .Where(entry => entry.Step.ToDoCompleteSeq >= sequence)
            .ToArray();
        if (sequence == byte.MaxValue)
        {
            // At turn-in only the final journal objective can still be relevant.
            steps = quest.TodoParams.Select((step, slot) => (Step: step, Slot: slot))
                .Where(entry => entry.Step.ToDoCompleteSeq == byte.MaxValue).TakeLast(1).ToArray();
        }
        if (steps.Length == 0)
            yield break;

        var next = steps.Min(entry => entry.Step.ToDoCompleteSeq);
        var textBySlot = new Dictionary<int, string>();
        foreach (var row in Sheet<RawRow>(name))
        {
            var key = row.ReadStringColumn(0).ExtractText();
            var split = key.LastIndexOf("_TODO_", StringComparison.Ordinal);
            if (split >= 0 && int.TryParse(key.AsSpan(split + 6), NumberStyles.None, CultureInfo.InvariantCulture, out var slot))
                textBySlot.TryAdd(slot, ResolveText(row.ReadStringColumn(1)).Trim());
        }
        foreach (var (step, slot) in steps.Where(entry => entry.Step.ToDoCompleteSeq == next))
        {
            textBySlot.TryGetValue(slot, out var text);
            var places = step.ToDoLocation.Where(location => location.RowId != 0)
                .Select(location => Position(location.ValueNullable))
                .Where(place => !string.IsNullOrWhiteSpace(place)).Distinct().Take(3);
            var objective = Join(text, string.Join(" / ", places));
            if (objective is not null)
                yield return objective;
        }
    }

    internal IEnumerable<(string Name, uint[] Ids)> JournalGroups(QuestGraph graph)
    {
        var groups = graph.Quests.Values.GroupBy(quest => quest.Genre).ToArray();
        foreach (var group in groups)
        {
            var row = Sheet<JournalGenre>().GetRowOrDefault(group.Key);
            var name = row?.Name.ExtractText();
            if (!string.IsNullOrWhiteSpace(name))
                yield return (name, group.Select(q => q.Id).ToArray());
        }
        foreach (var group in groups.GroupBy(g => Sheet<JournalGenre>().GetRowOrDefault(g.Key)?.JournalCategory.RowId ?? 0))
        {
            var name = Sheet<JournalCategory>().GetRowOrDefault(group.Key)?.Name.ExtractText();
            if (!string.IsNullOrWhiteSpace(name))
                yield return (name, group.SelectMany(g => g.Select(q => q.Id)).ToArray());
        }
    }

    internal IEnumerable<string> ItemSources(Item item)
    {
        var id = item.RowId;
        if (!item.IsUntradable && item.ItemSearchCategory.RowId != 0)
            // Opening words other commands look for (same keys on their side): "Échangeable", "Source de ces données".
            yield return Loc.T("Échangeable") + Loc.T(". Cherche le nom de l’objet au tableau des ventes si tu y as accès.");

        var communitySources = Supplemental.ItemSources(this, id).ToArray();
        foreach (var source in communitySources)
            yield return source;
        if (communitySources.Length > 0)
            yield return Loc.T("Source de ces données") + Loc.T(" communautaires : Lumina Supplemental (Allagan Tools).");

        var index = Sources;
        var shops = index.ShopItems[id].GroupBy(row => row.RowId).ToDictionary(group => group.Key);
        if (shops.Count > 0)
        {
            var names = Sheet<ENpcResident>();
            var sellers = new List<string>();
            foreach (var (shop, rows) in shops)
                foreach (var npc in index.NpcsByShop[shop])
                {
                    var person = names.GetRowOrDefault(npc)?.Singular.ExtractText();
                    if (string.IsNullOrWhiteSpace(person))
                        continue;
                    var position = index.NpcLevels[npc].Select(row => Position(row)).FirstOrDefault(x => x is not null);
                    var shopQuest = Sheet<GilShop>().GetRowOrDefault(shop)?.Quest.RowId ?? 0;
                    var requires = rows.SelectMany(row => row.QuestRequired)
                        .Select(row => row.RowId).Append(shopQuest).Where(row => row > 0).Distinct().ToArray();
                    var locks = requires.Length == 0 ? "" : Loc.F(" (quête associée : {0})", string.Join(", ", requires.Select(k => $"#{k}")));
                    sellers.Add(Loc.F("Vendeur : {0}{1}", Join(person, position), locks));
                }
            foreach (var seller in sellers.Distinct().Take(10))
                yield return seller;
            if (sellers.Count == 0)
                yield return Loc.T("Vendu en boutique (vendeur non associé dans les données locales).");
        }

        var places = index.BasesByItem[id].SelectMany(basis => index.PointsByBase[basis.RowId].Select(row => (Basis: basis, Point: row)))
            .Select(entry =>
            {
                var (basis, row) = entry;
                var territory = Place(Sheet<TerritoryType>().GetRowOrDefault(row.TerritoryType.RowId)?.PlaceName.RowId ?? 0);
                var place = Place(row.PlaceName.RowId);
                var type = Sheet<GatheringType>().GetRowOrDefault(basis.GatheringType.RowId)?.Name.ExtractText();
                var spot = Sheet<ExportedGatheringPoint>().GetRowOrDefault(basis.RowId);
                var at = spot is { } exported && (exported.X != 0 || exported.Y != 0)
                    ? Coordinates(Sheet<TerritoryType>().GetRowOrDefault(row.TerritoryType.RowId)?.Map.RowId ?? 0, new Vector2(exported.X, exported.Y))
                    : null;
                return (Place: Join(territory, place), Name: type, Level: basis.GatheringLevel, At: at);
            }).Where(entry => entry.Place is not null).Distinct().Take(10);
        foreach (var entry in places)
            yield return Loc.F("Récolte : {0}{1} · {2} niv. {3}.", entry.Place, entry.At is null ? "" : $" ({entry.At})", entry.Name, entry.Level);

        var fishingSpots = index.FishingSpots[id]
            .Select(spot => (Position: Join(Zone(spot.TerritoryType.RowId), Place(spot.PlaceName.RowId)) is { } where &&
                    FishingSpotWorld(spot) is { } world && Coordinates(Sheet<TerritoryType>().GetRowOrDefault(spot.TerritoryType.RowId)?.Map.RowId ?? 0, world) is { } at
                    ? $"{where} ({at})" : Join(Zone(spot.TerritoryType.RowId), Place(spot.PlaceName.RowId)), Level: spot.GatheringLevel))
            .Where(spot => spot.Position is not null).Distinct().ToArray();
        foreach (var spot in fishingSpots.Take(12))
            yield return Loc.F("Pêche : {0} · point niv. {1}.", spot.Position, spot.Level);
        if (fishingSpots.Length > 12)
            yield return Loc.F("{0} autres points de pêche dans le carnet.", fishingSpots.Length - 12);

        foreach (var quest in index.QuestRewards[id].Take(10))
            if (Sheet<Quest>().GetRowOrDefault(quest)?.Name.ExtractText() is { Length: > 0 } name)
                yield return Loc.F("Récompense de quête : {0} [#{1}].", name, quest);

        foreach (var achievement in index.AchievementRewards[id].Take(5))
            if (Sheet<Achievement>().GetRowOrDefault(achievement)?.Name.ExtractText() is { Length: > 0 } name)
                yield return Loc.F("Récompense de haut fait : {0}.", name);
    }

    internal static string? Join(string? a, string? b)
    {
        if (string.IsNullOrWhiteSpace(a))
            return string.IsNullOrWhiteSpace(b) ? null : b;
        return string.IsNullOrWhiteSpace(b) || string.Equals(a, b, StringComparison.Ordinal) ? a : $"{a} — {b}";
    }
}
