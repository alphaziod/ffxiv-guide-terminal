// Shared helpers of the `mission` and `autour` commands: where a quest or an NPC stands, as data.

using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

/// <summary>Where a quest starts: NPC, zone, map coordinates and nearest aetheryte (every part nullable).</summary>
internal sealed record QuestPlace(uint Id, string Nom, string? Pnj, string? Zone, double? X, double? Y, string? Etherite)
{
    /// <summary>"« Nom » [#id] : PNJ — Zone (X · Y) · éthérite A".</summary>
    internal string Text()
    {
        var where = Locate.Text(Pnj, Zone, X, Y, Etherite);
        return Loc.F("quête « {0} » [#{1}]{2}", Nom, Id, where is null ? "" : Loc.F(" : {0}", where));
    }
}

internal static class Locate
{
    /// <summary>Nearest aetheryte of a Level row (by distance inside its zone, or the network of the city).</summary>
    internal static string? NearestAetheryte(GameCatalog data, Level? level)
    {
        if (level is not { Territory.RowId: > 0 } spot)
            return null;
        var points = data.Zones.TeleportsFor(spot.Territory.RowId).ToArray();
        return points.Length == 0 ? null : ZoneIndex.Nearest(level, points)?.Name;
    }

    internal static QuestPlace? OfQuest(GameCatalog data, uint questId)
    {
        if (data.Sheet<Quest>().GetRowOrDefault(questId) is not { } quest || quest.Name.IsEmpty)
            return null;
        var npc = data.Sheet<ENpcResident>().GetRowOrDefault(quest.IssuerStart.RowId)?.Singular.ExtractText();
        var level = quest.IssuerLocation.ValueNullable;
        var (x, y) = StructuredPoints.At(data, level);
        return new QuestPlace(questId, quest.Name.ExtractText(), string.IsNullOrWhiteSpace(npc) ? null : npc,
            level is { Territory.RowId: > 0 } ? data.Zone(level.Value.Territory.RowId) : null, x, y, NearestAetheryte(data, level));
    }

    /// <summary>"PNJ — Zone (X · Y) · éthérite A", or null when nothing is known.</summary>
    internal static string? Text(string? npc, string? zone, double? x, double? y, string? aetheryte)
    {
        var parts = new List<string>();
        var spot = string.IsNullOrWhiteSpace(zone) ? null : x is { } px && y is { } py
            ? FormattableString.Invariant($"{zone} (X {px:F1} · Y {py:F1})") : zone;
        var head = string.Join(" — ", new[] { npc, spot }.Where(part => !string.IsNullOrWhiteSpace(part)));
        if (head.Length > 0)
            parts.Add(head);
        if (!string.IsNullOrWhiteSpace(aetheryte))
            parts.Add(Loc.F("éthérite {0}", aetheryte));
        return parts.Count == 0 ? null : string.Join(" · ", parts);
    }
}
