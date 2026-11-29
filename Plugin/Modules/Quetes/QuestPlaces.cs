// Places of NPCs for the structured data of `quete` and `chasse`: zone, map coordinates, nearest
// aetheryte and nearest aethernet shard. Indexes are built once per catalog.

using System.Numerics;
using System.Runtime.CompilerServices;
using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

internal sealed record NpcPlace(string? Npc, string? Zone, double? X, double? Y, string? Etherite, string? SousEtherite);

internal sealed class QuestPlaces
{
    private const byte NpcLevelType = 8;
    private static readonly ConditionalWeakTable<GameCatalog, QuestPlaces> Cache = [];

    private readonly GameCatalog data;
    private readonly Lumina.Data.Language language = Loc.GameLanguage;
    private readonly Lazy<ILookup<uint, Level>> npcLevels;
    private readonly Lazy<ILookup<uint, (string Name, Vector2 Position)>> shards;

    private QuestPlaces(GameCatalog data)
    {
        this.data = data;
        npcLevels = new(() => data.Sheet<Level>().Where(row => row.Object.RowId > 0 && row.Territory.RowId > 0 && row.Type == NpcLevelType)
            .ToLookup(row => row.Object.RowId));
        shards = new(() => data.Sheet<Aetheryte>()
            .Where(row => !row.IsAetheryte && row.AethernetName.RowId > 0 && row.Territory.RowId > 0)
            .Select(row => (Row: row, Level: row.Level.Select(entry => entry.ValueNullable).FirstOrDefault(entry => entry?.Territory.RowId == row.Territory.RowId)))
            .Where(entry => entry.Level is not null && data.Place(entry.Row.AethernetName.RowId) is { Length: > 0 })
            .ToLookup(entry => entry.Row.Territory.RowId,
                entry => (data.Place(entry.Row.AethernetName.RowId)!, new Vector2(entry.Level!.Value.X, entry.Level.Value.Z))));
    }

    /// <summary>The places index of the catalog, rebuilt when the answer language changes (names come from the sheets).</summary>
    internal static QuestPlaces For(GameCatalog data)
    {
        var places = Cache.GetValue(data, key => new QuestPlaces(key));
        if (places.language == Loc.GameLanguage)
            return places;
        Cache.Remove(data);
        return Cache.GetValue(data, key => new QuestPlaces(key));
    }

    /// <summary>Where an NPC (ENpcResident id) stands, preferring a given zone when it has several positions; null when unknown.</summary>
    internal Level? NpcLevel(uint npc, uint preferredTerritory = 0)
    {
        if (npc == 0)
            return null;
        var levels = npcLevels.Value[npc].ToArray();
        return levels.FirstOrDefault(level => preferredTerritory > 0 && level.Territory.RowId == preferredTerritory) is { RowId: > 0 } same
            ? same
            : levels.FirstOrDefault() is { RowId: > 0 } first ? first : null;
    }

    internal string? NpcName(uint npc) =>
        data.Sheet<ENpcResident>().GetRowOrDefault(npc)?.Singular.ExtractText() is { Length: > 0 } name ? name : null;

    internal string? Etherite(Level? level)
    {
        if (level is not { Territory.RowId: > 0 } spot)
            return null;
        return ZoneIndex.Nearest(spot, data.Zones.TeleportsFor(spot.Territory.RowId).ToArray())?.Name;
    }

    /// <summary>Nearest aethernet shard (sous-éthérite) of the same zone, or null.</summary>
    internal string? SecondaryAetheryte(Level? level)
    {
        if (level is not { Territory.RowId: > 0 } spot)
            return null;
        var position = new Vector2(spot.X, spot.Z);
        var nearest = shards.Value[spot.Territory.RowId].OrderBy(entry => Vector2.DistanceSquared(entry.Position, position)).FirstOrDefault();
        return string.IsNullOrEmpty(nearest.Name) ? null : nearest.Name;
    }

    internal NpcPlace Place(uint npc, Level? level)
    {
        var (x, y) = StructuredPoints.At(data, level);
        return new NpcPlace(NpcName(npc), level is { Territory.RowId: > 0 } ? data.Zone(level.Value.Territory.RowId) : null, x, y,
            Etherite(level), SecondaryAetheryte(level));
    }
}
