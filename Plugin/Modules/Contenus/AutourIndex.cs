// `autour`: indexes built once from the game files — fates per zone, shops per zone, duties per zone.
//
// Fates: Fate.Location is the instance id of a fate range object in the zone's planevent.lgb layout file
// (bg/<territory bg path>/planevent.lgb). Reading those files for the open-world zones gives each fate its zone.
// Only fates found in such a file are attached to a zone; the others (Eureka, Bozja, removed fates…) are left out.

using System.Runtime.CompilerServices;
using Lumina.Data.Files;
using Lumina.Excel;
using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

internal sealed record ShopNpc(uint NpcId, string Name, Level Spot, string[] Shops);

internal sealed record ZoneContent(ContentFinderCondition Duty, string Link, QuestPlace? Quest);

internal sealed class AutourIndex
{
    /// <summary>One index per answer language: names and labels follow the language of the sheets.</summary>
    private static readonly ConditionalWeakTable<GameCatalog, Dictionary<string, AutourIndex>> Cache = new();

    internal static AutourIndex For(GameCatalog data)
    {
        var perLanguage = Cache.GetValue(data, _ => []);
        lock (perLanguage)
        {
            if (!perLanguage.TryGetValue(Loc.Lang, out var index))
                perLanguage[Loc.Lang] = index = new AutourIndex(data);
            return index;
        }
    }

    private const uint OpenWorld = 1;
    private const byte NpcLevelType = 8;

    private readonly ILookup<uint, Fate> fates;
    private readonly ILookup<uint, ShopNpc> shops;
    private readonly ILookup<uint, ZoneContent> contents;

    private AutourIndex(GameCatalog data)
    {
        fates = BuildFates(data);
        shops = BuildShops(data);
        contents = BuildContents(data);
    }

    internal IEnumerable<Fate> Fates(uint territory) => fates[territory];
    internal IEnumerable<ShopNpc> Shops(uint territory) => shops[territory];
    internal IEnumerable<ZoneContent> Contents(uint territory) => contents[territory];

    private static ILookup<uint, Fate> BuildFates(GameCatalog data)
    {
        // Rows whose French text is missing keep the Japanese name in the sheet: they are unused or removed fates, left out.
        // The test is made on the French sheet, so that it does not depend on the answer language.
        var french = data.Game.GetExcelSheet<Fate>(Lumina.Data.Language.French) ?? data.Sheet<Fate>();
        var kept = french.Where(row => !row.Name.IsEmpty && row.Location > 0 && !row.AdventEvent && !row.MoonFaireEvent
                && !row.Name.ExtractText().Any(letter => letter is >= '\u3040' and <= '\u9FFF')).Select(row => row.RowId).ToHashSet();
        var byLocation = data.Sheet<Fate>().Where(row => kept.Contains(row.RowId) && !row.Name.IsEmpty)
            .ToLookup(row => row.Location);
        var pairs = new List<(uint Territory, Fate Row)>();
        foreach (var territory in data.Sheet<TerritoryType>().Where(row => row.TerritoryIntendedUse.RowId == OpenWorld && !row.Bg.IsEmpty))
        {
            var bg = territory.Bg.ExtractText();
            var cut = bg.LastIndexOf('/');
            if (cut <= 0)
                continue;
            LgbFile? layout;
            try
            {
                layout = data.Game.GetFile<LgbFile>($"bg/{bg[..cut]}/planevent.lgb");
            }
            catch (Exception error) when (error is IOException or InvalidDataException or NotSupportedException or ArgumentException)
            {
                continue;
            }
            if (layout is null)
                continue;
            foreach (var layer in layout.Layers)
                foreach (var entry in layer.InstanceObjects)
                    foreach (var fate in byLocation[entry.InstanceId])
                        pairs.Add((territory.RowId, fate));
        }
        return pairs.DistinctBy(pair => (pair.Territory, pair.Row.RowId)).ToLookup(pair => pair.Territory, pair => pair.Row);
    }

    private static ILookup<uint, ShopNpc> BuildShops(GameCatalog data)
    {
        var spots = data.Sheet<Level>().Where(row => row.Type == NpcLevelType && row.Territory.RowId > 0 && row.Object.RowId > 0)
            .ToLookup(row => row.Object.RowId);
        var names = data.Sheet<ENpcResident>();
        var gil = data.Sheet<GilShop>();
        var special = data.Sheet<SpecialShop>();
        var topics = data.Sheet<TopicSelect>();

        string? Shop(RowRef entry)
        {
            if (entry.RowId == 0)
                return null;
            if (entry.Is<GilShop>())
                return Label(gil.GetRowOrDefault(entry.RowId)?.Name.ExtractText(), Loc.T("boutique de gils"));
            if (entry.Is<SpecialShop>())
                return Label(special.GetRowOrDefault(entry.RowId)?.Name.ExtractText(), Loc.T("échanges"));
            return null;
        }

        var result = new List<ShopNpc>();
        foreach (var npc in data.Sheet<ENpcBase>())
        {
            if (!spots.Contains(npc.RowId))
                continue;
            var labels = new List<string>();
            foreach (var entry in npc.ENpcData)
            {
                if (entry.RowId == 0)
                    continue;
                if (entry.Is<TopicSelect>() && topics.GetRowOrDefault(entry.RowId) is { } topic)
                    labels.AddRange(topic.Shop.Select(Shop).OfType<string>());
                else if (Shop(entry) is { } label)
                    labels.Add(label);
            }
            var name = names.GetRowOrDefault(npc.RowId)?.Singular.ExtractText();
            if (labels.Count == 0 || string.IsNullOrWhiteSpace(name))
                continue;
            var distinct = labels.Distinct().ToArray();
            foreach (var spot in spots[npc.RowId].DistinctBy(row => row.Territory.RowId))
                result.Add(new ShopNpc(npc.RowId, name, spot, distinct));
        }
        return result.ToLookup(row => row.Spot.Territory.RowId);
    }

    private static string Label(string? text, string fallback) => string.IsNullOrWhiteSpace(text) ? fallback : text;

    private static ILookup<uint, ZoneContent> BuildContents(GameCatalog data)
    {
        var index = MissionIndex.For(data);
        var found = new List<(uint Territory, ZoneContent Content)>();
        foreach (var (dutyId, questId) in index.AllUnlockLinks)
            if (index.Duty(dutyId) is { } duty && data.Sheet<Quest>().GetRowOrDefault(questId)?.IssuerLocation.ValueNullable is { Territory.RowId: > 0 } spot)
                found.Add((spot.Territory.RowId, new ZoneContent(duty, Loc.T("quête de déblocage dans la zone"), Locate.OfQuest(data, questId))));
        // Duties that take place in an open zone itself (Eureka, Bozja, Occult Crescent…): their entry is the zone.
        var territories = data.Sheet<TerritoryType>();
        foreach (var duty in index.Duties.Where(row => row.TerritoryType.RowId > 0 &&
            territories.GetRowOrDefault(row.TerritoryType.RowId) is { TerritoryIntendedUse.RowId: OpenWorld }))
            found.Add((duty.TerritoryType.RowId, new ZoneContent(duty, Loc.T("se déroule dans la zone"), null)));
        return found.DistinctBy(entry => (entry.Territory, entry.Content.Duty.RowId)).ToLookup(entry => entry.Territory, entry => entry.Content);
    }
}
