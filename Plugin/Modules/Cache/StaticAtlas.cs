// Disk parts of the static cache: an atlas of every zone and a multilingual name index.
// Both come only from the game files: nothing about the character is written here.

using Lumina.Data;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using Lumina.Text.ReadOnly;

namespace GuideFFXIVTerminal;

/// <summary>Names of game things in four languages. Each entry: kind, row id, fr, en, de, ja ("" when absent).</summary>
internal sealed record StaticNames(string[] Languages, List<object[]> Entries);

/// <summary>A point in a zone: name and in-game map coordinates ("X 12.3 · Y 4.5").</summary>
internal sealed record AtlasPoint(uint Id, string Name, string? Position);

internal sealed record AtlasQuest(uint Id, string Name, int Level, string Kind);

/// <summary>Static facts about one zone.</summary>
internal sealed record AtlasZone(uint Id, string Name, string? Expansion, string? Region, uint Map,
    List<AtlasPoint> Aetherytes, List<AtlasQuest> Quests, List<AtlasPoint> Vistas, List<AtlasPoint> FishingSpots, int AetherCurrents);

internal static class StaticAtlas
{
    internal static List<AtlasZone> Zones(GameCatalog data, CancellationToken stop)
    {
        var levels = data.Sheet<Level>();
        var aetherytes = data.Sheet<Aetheryte>().Where(row => row.IsAetheryte && row.Territory.RowId > 0 && row.PlaceName.RowId > 0)
            .ToLookup(row => row.Territory.RowId);
        var quests = data.Sheet<Quest>().Where(row => !row.Name.IsEmpty && row.IssuerLocation.RowId > 0)
            .Select(row => (Quest: row, Level: levels.GetRowOrDefault(row.IssuerLocation.RowId)))
            .Where(entry => entry.Level is not null)
            .ToLookup(entry => entry.Level!.Value.Territory.RowId);
        var vistas = data.Sheet<Adventure>().Where(row => !row.Name.IsEmpty)
            .Select(row => (Vista: row, Level: levels.GetRowOrDefault(row.Level.RowId)))
            .Where(entry => entry.Level is not null)
            .ToLookup(entry => entry.Level!.Value.Territory.RowId);
        var fishing = data.Sheet<FishingSpot>().Where(row => row.PlaceName.RowId > 0 && row.TerritoryType.RowId > 0)
            .ToLookup(row => row.TerritoryType.RowId);
        var currents = data.Flights.Regions.SelectMany(region => region.TerritoryIds.Select(territory => (territory, region.Currents.Length)))
            .GroupBy(entry => entry.territory).ToDictionary(group => group.Key, group => group.Max(entry => entry.Length));
        var icons = data.Sheet<EventIconType>();

        string Kind(Quest quest) => icons.GetRowOrDefault(quest.EventIconType.RowId)?.MapIconAvailable switch
        {
            71000 => "principale",
            71140 => "bleue",
            _ => "annexe",
        };

        var zones = new List<AtlasZone>();
        foreach (var territory in data.Sheet<TerritoryType>().Where(row => data.IsMappedZone(row.RowId)))
        {
            stop.ThrowIfCancellationRequested();
            var name = data.Zone(territory.RowId);
            if (string.IsNullOrEmpty(name))
                continue;
            zones.Add(new AtlasZone(territory.RowId, name,
                data.Sheet<ExVersion>().GetRowOrDefault(territory.ExVersion.RowId)?.Name.ExtractText(),
                data.Place(territory.PlaceNameRegion.RowId),
                territory.Map.RowId,
                aetherytes[territory.RowId].Select(row => new AtlasPoint(row.RowId, data.Place(row.PlaceName.RowId) ?? "",
                    row.Level[0].RowId > 0 ? data.Position(levels.GetRowOrDefault(row.Level[0].RowId)) : null)).ToList(),
                quests[territory.RowId].OrderBy(entry => entry.Quest.ClassJobLevel[0])
                    .Select(entry => new AtlasQuest(entry.Quest.RowId, entry.Quest.Name.ExtractText(), entry.Quest.ClassJobLevel[0], Kind(entry.Quest))).ToList(),
                vistas[territory.RowId].Select(entry => new AtlasPoint(entry.Vista.RowId, entry.Vista.Name.ExtractText(), data.Position(entry.Level))).ToList(),
                fishing[territory.RowId].Select(row => new AtlasPoint(row.RowId, data.Place(row.PlaceName.RowId) ?? "", null)).ToList(),
                currents.GetValueOrDefault(territory.RowId)));
        }
        return zones;
    }

    private static readonly Language[] Languages = [Language.French, Language.English, Language.German, Language.Japanese];

    internal static StaticNames Names(GameCatalog data, CancellationToken stop)
    {
        var entries = new List<object[]>();

        void Add<T>(string kind, Func<T, ReadOnlySeString> name) where T : struct, IExcelRow<T>
        {
            stop.ThrowIfCancellationRequested();
            var sheets = Languages.Select(data.SheetIn<T>).ToArray();
            if (sheets[0] is not { } french)
                return;
            foreach (var row in french)
            {
                var label = name(row).ExtractText();
                if (string.IsNullOrWhiteSpace(label))
                    continue;
                var entry = new object[2 + Languages.Length];
                entry[0] = kind;
                entry[1] = row.RowId;
                entry[2] = label;
                for (var index = 1; index < sheets.Length; index++)
                    entry[2 + index] = sheets[index]?.GetRowOrDefault(row.RowId) is { } other ? name(other).ExtractText() : "";
                entries.Add(entry);
            }
        }

        Add<Quest>("quete", row => row.Name);
        Add<Item>("objet", row => row.Name);
        Add<ContentFinderCondition>("mission", row => row.Name);
        Add<Mount>("monture", row => row.Singular);
        Add<Companion>("mascotte", row => row.Singular);
        Add<Orchestrion>("musique", row => row.Name);
        Add<Achievement>("haut-fait", row => row.Name);
        Add<Emote>("emote", row => row.Name);
        Add<PlaceName>("lieu", row => row.Name);
        Add<BNpcName>("monstre", row => row.Singular);
        Add<ENpcResident>("pnj", row => row.Singular);
        Add<TripleTriadCard>("carte", row => row.Name);
        Add<Title>("titre", row => row.Masculine);
        Add<Ornament>("accessoire", row => row.Singular);
        return new StaticNames(["fr", "en", "de", "ja"], entries);
    }
}

/// <summary>A character with nothing read: used to build the indexes without touching the game.</summary>
internal sealed class StaticCharacter : ICharacter
{
    public bool IsReady => true;
    public uint TerritoryId => 0;
    public uint CurrentJobId => 0;
    public int CurrentJobLevel => 0;
    public uint? EquippedMainHandId => null;
    public IReadOnlySet<uint> UnlockedAetherytes { get; } = new HashSet<uint>();
    public IReadOnlySet<uint> AttunedCurrents { get; } = new HashSet<uint>();
    public IReadOnlySet<uint> FlyingZones { get; } = new HashSet<uint>();
    public byte? Sequence(uint questId) => null;
    public bool Completed(uint questId) => false;
    public (int Rank, int Points)? Reputation(uint tribeId) => null;
    public int InventoryCount(uint itemId, bool hqOnly = false) => 0;
    public int JobLevel(ClassJob job) => 0;
    public bool? DutyUnlocked(ContentFinderCondition duty) => null;
    public bool? ItemUnlocked(Item item) => null;
}
