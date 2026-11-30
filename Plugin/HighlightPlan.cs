// What `nettoyage` asks the in-game highlight to colour (see InventoryHighlighter, game side only).

namespace GuideFFXIVTerminal;

internal enum Highlight : byte { None, Sell, Check, Seals }

internal static class HighlightPlan
{
    /// <summary>(item, HQ) → colour; replaced as a whole (never edited in place), null = nothing coloured.</summary>
    internal static volatile IReadOnlyDictionary<(uint Item, bool Hq), Highlight>? Current;

    /// <summary>The `farm` plan (items obtained since its start). While not null, only these are coloured in the inventory
    /// (the `nettoyage` plan waits underneath) and in the Grand Company expert delivery list.</summary>
    internal static volatile IReadOnlyDictionary<(uint Item, bool Hq), Highlight>? Farm;

    /// <summary>What the inventory windows paint: the farm plan when a farm runs, else the `nettoyage` plan.</summary>
    internal static IReadOnlyDictionary<(uint Item, bool Hq), Highlight>? Effective => Farm ?? Current;

    /// <summary>Last state seen per game window (for `nettoyage diagnostic`): written by the game thread.</summary>
    internal static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> Seen = new();

    /// <summary>When the last `nettoyage` finished (UTC ticks), for the in-game scan button.</summary>
    internal static long ScannedAt;
}
