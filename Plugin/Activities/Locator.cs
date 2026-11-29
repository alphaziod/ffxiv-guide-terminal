// Turns a place of the game into directions for the player: NPC, zone, coordinates, nearest
// aetheryte and nearest aethernet shard (sub-aetheryte).

using System.Numerics;
using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

internal sealed class Locator(GameCatalog data)
{
    private const byte NpcLevelType = 8;
    private ILookup<uint, Level>? npcLevels;
    private ILookup<uint, (string Name, Vector2 Position)>? shards;

    /// <summary>"Quête « X » : PNJ — Zone (X · Y) · éthérite A · sous-éthérite B".</summary>
    internal string Quest(uint questId)
    {
        if (data.Sheet<Quest>().GetRowOrDefault(questId) is not { } quest)
            return Loc.F("quête #{0}", questId);
        var npc = data.Sheet<ENpcResident>().GetRowOrDefault(quest.IssuerStart.RowId)?.Singular.ExtractText();
        var where = Describe(quest.IssuerLocation.ValueNullable, npc);
        return where is null
            ? Loc.F("quête « {0} » [#{1}]", quest.Name.ExtractText(), questId)
            : Loc.F("quête « {0} » [#{1}] : {2}", quest.Name.ExtractText(), questId, where);
    }

    /// <summary>Where an NPC stands, found by its name (first match), or null.</summary>
    internal string? Npc(string name)
    {
        var wanted = QuestGraph.Normalize(name);
        npcLevels ??= data.Sheet<Level>().Where(row => row.Type == NpcLevelType && row.Territory.RowId > 0).ToLookup(row => row.Object.RowId);
        foreach (var npc in data.Sheet<ENpcResident>())
            if (QuestGraph.Normalize(npc.Singular.ExtractText()) == wanted && npcLevels[npc.RowId].FirstOrDefault() is { RowId: > 0 } level)
                return Describe(level, npc.Singular.ExtractText());
        return null;
    }

    /// <summary>NPC, zone with coordinates, nearest aetheryte and aethernet shard.</summary>
    internal string? Describe(Level? level, string? npc = null)
    {
        if (data.Position(level) is not { } position)
            return npc;
        var parts = new List<string> { string.IsNullOrWhiteSpace(npc) ? position : $"{npc} — {position}" };
        var points = data.Zones.TeleportsFor(level!.Value.Territory.RowId).ToArray();
        if (ZoneIndex.Nearest(level, points) is { } aetheryte)
            parts.Add(Loc.F("éthérite {0}", aetheryte.Name));
        if (NearestShard(level.Value) is { } shard)
            parts.Add(Loc.F("sous-éthérite {0}", shard));
        return string.Join(" · ", parts);
    }

    private string? NearestShard(Level level)
    {
        shards ??= data.Sheet<Aetheryte>()
            .Where(row => !row.IsAetheryte && row.AethernetName.RowId > 0 && row.Territory.RowId > 0)
            .Select(row => (Row: row, Level: row.Level.Select(entry => entry.ValueNullable).FirstOrDefault(entry => entry?.Territory.RowId == row.Territory.RowId)))
            .Where(entry => entry.Level is not null && data.Place(entry.Row.AethernetName.RowId) is { Length: > 0 })
            .ToLookup(entry => entry.Row.Territory.RowId,
                entry => (data.Place(entry.Row.AethernetName.RowId)!, new Vector2(entry.Level!.Value.X, entry.Level.Value.Z)));
        var position = new Vector2(level.X, level.Z);
        var nearest = shards[level.Territory.RowId].OrderBy(entry => Vector2.DistanceSquared(entry.Position, position)).FirstOrDefault();
        return nearest.Name;
    }
}
