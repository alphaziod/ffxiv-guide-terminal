// Reads the community CSV tables embedded in Allagan Tools' LuminaSupplemental.Excel.dll, as data only.

using System.Globalization;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Lumina.Excel.Sheets;
using Microsoft.VisualBasic.FileIO;

namespace GuideFFXIVTerminal;

internal readonly record struct QuestItem(uint Id, int Quantity, bool Hq);
internal readonly record struct DutyLoot(uint Item, uint Duty, uint? Fight, string Type);

internal sealed class SupplementalCatalog
{
    private const string ResourcePrefix = "LuminaSupplemental.Excel.Generated.";
    private const int MaxSources = 12;
    internal const string BossCoffer = "coffre de boss";
    private readonly ILookup<uint, DutyLoot> itemDrops;
    private readonly ILookup<uint, DutyLoot> dutyDrops;
    private readonly Dictionary<(uint Duty, uint Fight), uint> bosses;
    private readonly ILookup<uint, uint> mobDrops;
    private readonly ILookup<uint, uint> mobZones;
    private readonly ILookup<uint, (uint TerritoryId, System.Numerics.Vector2 Position)> mobPositions;
    private readonly ILookup<uint, uint> fateDrops;
    private readonly ILookup<uint, uint> ventures;
    private readonly ILookup<uint, QuestItem> questItems;
    private readonly Dictionary<uint, (uint TerritoryId, System.Numerics.Vector2 Position)> npcPlaces;
    private readonly ILookup<uint, uint> shopNpcs;

    private SupplementalCatalog(Dictionary<string, string> tables)
    {
        // Community loot rows use the Duty Finder ID.
        bosses = Rows(tables, "DungeonBoss")
            .GroupBy(row => (row.Id("ContentFinderConditionId"), row.Id("FightNo")))
            .ToDictionary(group => group.Key, group => group.First().Id("BNpcNameId"));
        var chestDuties = Rows(tables, "DungeonChest").Where(row => row.Id("RowId") > 0)
            .GroupBy(row => row.Id("RowId"))
            .ToDictionary(group => group.Key, group => group.First().Id("ContentFinderConditionId"));
        var drops = Rows(tables, "DungeonDrop").Select(row => new DutyLoot(row.Id("ItemId"), row.Id("ContentFinderConditionId"), null, "butin"));
        var bossDrops = Rows(tables, "DungeonBossDrop").Select(row => new DutyLoot(row.Id("ItemId"), row.Id("ContentFinderConditionId"), row.Id("FightNo"), "butin de boss"));
        var bossChests = Rows(tables, "DungeonBossChest").Select(row => new DutyLoot(row.Id("ItemId"), row.Id("ContentFinderConditionId"), row.Id("FightNo"), BossCoffer));
        var otherChests = Rows(tables, "DungeonChestItem").Select(row => new DutyLoot(row.Id("ItemId"), chestDuties.GetValueOrDefault(row.Id("ChestId")), null, "coffre"));
        var loot = drops.Concat(bossDrops).Concat(bossChests).Concat(otherChests)
            .Where(row => row.Item > 0 && row.Duty > 0).Distinct().ToArray();
        itemDrops = loot.ToLookup(row => row.Item);
        dutyDrops = loot.ToLookup(row => row.Duty);

        mobDrops = Links("MobDrop", "ItemId", "BNpcNameId");
        mobZones = Links("MobSpawn", "BNpcNameId", "TerritoryTypeId");
        // Positions are optional: older table versions do not have them.
        mobPositions = Rows(tables, "MobSpawn")
            .Select(row => (Mob: row.Id("BNpcNameId"), Territory: row.Id("TerritoryTypeId"), Position: row.Position()))
            .Where(row => row.Mob > 0 && row.Territory > 0 && row.Position is not null)
            .Distinct().ToLookup(row => row.Mob, row => (row.Territory, row.Position!.Value));
        // NPC positions (map coordinates) and shops held by each NPC, used to place shops that the game sheets do not link.
        npcPlaces = Rows(tables, "ENpcPlace")
            .Select(row => (Npc: row.Id("ENpcResidentId"), Territory: row.Id("TerritoryTypeId"), Position: row.Position()))
            .Where(row => row.Npc > 0 && row.Territory > 0 && row.Position is not null)
            .GroupBy(row => row.Npc).ToDictionary(group => group.Key, group => (group.First().Territory, group.First().Position!.Value));
        shopNpcs = Links("ENpcShop", "ShopId", "ENpcResidentId");
        fateDrops = Links("FateItem", "ItemId", "FateId");
        ventures = Links("RetainerVentureItem", "ItemId", "RetainerTaskRandomId");
        questItems = Rows(tables, "QuestRequiredItem").Select(row => (Quest: row.Id("QuestId"),
                Item: new QuestItem(row.Id("ItemId"), row.Quantity("Quantity"), row.IsTrue("IsHq"))))
            .Where(row => row.Quest > 0 && row.Item.Id > 0 && row.Item.Quantity > 0)
            .Distinct().ToLookup(row => row.Quest, row => row.Item);

        ILookup<uint, uint> Links(string table, string key, string target) => Rows(tables, table)
            .Select(row => (Key: row.Id(key), Target: row.Id(target)))
            .Where(row => row.Key > 0 && row.Target > 0)
            .Distinct().ToLookup(row => row.Key, row => row.Target);
    }

    internal static string? FindInstalled(string pluginConfigDirectory)
    {
        try
        {
            var launcher = new DirectoryInfo(pluginConfigDirectory).Parent?.Parent?.FullName;
            if (launcher is null)
                return null;
            var plugins = Path.Combine(launcher, "installedPlugins", "InventoryTools");
            if (!Directory.Exists(plugins))
                return null;
            return Directory.EnumerateDirectories(plugins)
                .Select(path => (Path: Path.Combine(path, "LuminaSupplemental.Excel.dll"),
                    Version: Version.TryParse(Path.GetFileName(path), out var version) ? version : null))
                .Where(entry => entry.Version is not null && File.Exists(entry.Path))
                .OrderByDescending(entry => entry.Version)
                .Select(entry => entry.Path)
                .FirstOrDefault();
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal static SupplementalCatalog Load(string? filename, Action<Exception>? report = null)
    {
        var tables = new Dictionary<string, string>(StringComparer.Ordinal);
        if (filename is null)
            return new(tables);

        string[] names = ["DungeonBoss", "DungeonBossChest", "DungeonBossDrop", "DungeonChest", "DungeonChestItem",
            "DungeonDrop", "MobDrop", "MobSpawn", "FateItem", "QuestRequiredItem", "RetainerVentureItem", "ENpcPlace", "ENpcShop"];
        try
        {
            // Read only embedded data. No assembly from another plugin runs in this process.
            using var stream = new FileStream(filename, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var image = new PEReader(stream);
            var metadata = image.GetMetadataReader();
            var start = image.PEHeaders.CorHeader?.ResourcesDirectory.RelativeVirtualAddress ?? 0;
            foreach (var handle in metadata.ManifestResources)
            {
                var entry = metadata.GetManifestResource(handle);
                var path = metadata.GetString(entry.Name);
                if (!entry.Implementation.IsNil || !path.StartsWith(ResourcePrefix, StringComparison.Ordinal) ||
                    !path.EndsWith(".csv", StringComparison.Ordinal))
                    continue;
                var name = path[ResourcePrefix.Length..^4];
                if (!names.Contains(name, StringComparer.Ordinal))
                    continue;
                var payload = image.GetSectionData(checked(start + (int)entry.Offset)).GetReader();
                var length = payload.ReadInt32();
                if (length is > 0 and <= 8_000_000 && length <= payload.RemainingBytes)
                    tables[name] = payload.ReadUTF8(length);
            }
            return new(tables);
        }
        catch (Exception error) when (error is IOException or BadImageFormatException or InvalidOperationException or
            UnauthorizedAccessException or MalformedLineException or OverflowException or ArgumentOutOfRangeException)
        {
            report?.Invoke(error);
            return new([]);
        }
    }

    internal IEnumerable<QuestItem> RequiredItems(uint questId) => questItems[questId];
    internal bool HasDutySource(uint itemId) => itemDrops.Contains(itemId);
    internal IEnumerable<uint> SpawnZones(uint monsterNameId) => mobZones[monsterNameId];
    /// <remarks>Positions are in-game map coordinates.</remarks>
    internal IEnumerable<(uint TerritoryId, System.Numerics.Vector2 Position)> SpawnPositions(uint monsterNameId) => mobPositions[monsterNameId];
    /// <summary>Zone and map coordinates of an NPC (ENpcResident row) from the community table, or null.</summary>
    internal (uint TerritoryId, System.Numerics.Vector2 Position)? NpcPlace(uint npcId) => npcPlaces.TryGetValue(npcId, out var place) ? place : null;

    /// <summary>NPCs (ENpcResident rows) holding a shop, from the community table.</summary>
    internal IEnumerable<uint> NpcsOfShop(uint shopId) => shopNpcs[shopId];

    internal bool HasDutyLoot => bosses.Count > 0 || dutyDrops.Count > 0;
    internal IEnumerable<(uint Duty, uint Fight, uint MonsterId)> Encounters =>
        bosses.Select(row => (row.Key.Duty, row.Key.Fight, row.Value));
    internal IEnumerable<DutyLoot> LootFor(uint dutyId) => dutyDrops[dutyId];

    internal IEnumerable<string> ItemSources(GameCatalog game, uint itemId)
    {
        var duties = itemDrops[itemId].Select(drop =>
        {
            var duty = game.Sheet<ContentFinderCondition>().GetRowOrDefault(drop.Duty)?.Name.ExtractText();
            var boss = drop.Fight is uint fight ? Monster(game, bosses.GetValueOrDefault((drop.Duty, fight))) : null;
            return string.IsNullOrWhiteSpace(duty) ? null : Loc.F("Butin d’instance : {0} — {1}{2}.", duty, Loc.T(drop.Type), boss is null ? "" : $" · {boss}");
        });
        var monsters = mobDrops[itemId].Select(id =>
        {
            var name = Monster(game, id);
            var zones = mobZones[id].Select(game.Zone).Where(zone => !string.IsNullOrWhiteSpace(zone)).Distinct().Take(5).ToArray();
            return name is null ? null : Loc.F("Butin de monstre : {0}{1}.", name, zones.Length > 0 ? Loc.F(" — zones relevées : {0}", string.Join(", ", zones)) : "");
        });
        var fates = fateDrops[itemId].Select(id =>
        {
            var row = game.Sheet<Fate>().GetRowOrDefault(id);
            var name = row?.Name.ExtractText();
            if (string.IsNullOrWhiteSpace(name))
                return null;
            var level = row?.ClassJobLevel is > 0 ? Loc.F(" · niv. {0}", row.Value.ClassJobLevel) : "";
            return Loc.F("ALÉA : {0}{1} — conditions de récompense possibles.", name, level);
        });
        var ventureNames = ventures[itemId].Select(id =>
        {
            var name = game.Sheet<RetainerTaskRandom>().GetRowOrDefault(id)?.Name.ExtractText();
            return string.IsNullOrWhiteSpace(name) ? null : Loc.F("Mission de servant : {0} — récompense possible.", name);
        });

        foreach (var source in Limited(duties, 0).Concat(Limited(monsters, 1))
            .Concat(Limited(fates, 2)).Concat(Limited(ventureNames, 3)))
            yield return source;
    }

    internal static string? Monster(GameCatalog game, uint id) =>
        game.Sheet<BNpcName>().GetRowOrDefault(id)?.Singular.ExtractText() is { Length: > 0 } name ? name : null;

    private static IEnumerable<string> Limited(IEnumerable<string?> entries, int category)
    {
        var matches = entries.OfType<string>().Distinct().ToArray();
        foreach (var entry in matches.Take(MaxSources))
            yield return entry;
        if (matches.Length > MaxSources)
            yield return category switch
            {
                0 => Loc.F("{0} autres sources d’instance dans le catalogue.", matches.Length - MaxSources),
                1 => Loc.F("{0} autres sources de monstres dans le catalogue.", matches.Length - MaxSources),
                2 => Loc.F("{0} autres ALÉA dans le catalogue.", matches.Length - MaxSources),
                _ => Loc.F("{0} autres missions de servant dans le catalogue.", matches.Length - MaxSources),
            };
    }

    private static IEnumerable<CsvRow> Rows(Dictionary<string, string> tables, string name)
    {
        if (!tables.TryGetValue(name, out var text))
            yield break;
        using var parser = new TextFieldParser(new StringReader(text));
        parser.SetDelimiters(",");
        var headers = parser.ReadFields();
        if (headers is null)
            yield break;
        var columns = headers.Select((title, index) => (Title: title.TrimStart('\uFEFF'), Index: index))
            .GroupBy(column => column.Title, StringComparer.Ordinal)
            .ToDictionary(column => column.Key, column => column.First().Index, StringComparer.Ordinal);
        while (!parser.EndOfData)
        {
            var row = parser.ReadFields();
            if (row is not null)
                yield return new CsvRow(columns, row);
        }
    }

    private readonly record struct CsvRow(Dictionary<string, int> Columns, string[] Values)
    {
        private string? Value(string column) =>
            Columns.TryGetValue(column, out var index) && index < Values.Length ? Values[index] : null;

        internal uint Id(string column) => uint.TryParse(Value(column), NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : 0;
        internal int Quantity(string column) => int.TryParse(Value(column), NumberStyles.None, CultureInfo.InvariantCulture, out var count) ? count : 0;
        internal bool IsTrue(string column) => bool.TryParse(Value(column), out var value) && value;

        /// <summary>Map coordinates (X, Y shown in game) from the "Position" column, formatted "x;y;z".</summary>
        internal System.Numerics.Vector2? Position()
        {
            var packed = Value("Position");
            if (string.IsNullOrWhiteSpace(packed))
                return null;
            var parts = packed.Trim('(', ')', '<', '>', ' ').Split([';', ','], StringSplitOptions.RemoveEmptyEntries);
            return parts.Length >= 2 &&
                double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var px) &&
                double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var py) &&
                px is > 0 and < 50 && py is > 0 and < 50
                ? new((float)px, (float)py) : null;
        }
    }
}
