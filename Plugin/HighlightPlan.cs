// What `nettoyage` asks the in-game highlight to colour (see InventoryHighlighter, game side only).

namespace GuideFFXIVTerminal;

internal enum Highlight : byte { None, Sell, Check, Seals }

internal static class HighlightPlan
{
    /// <summary>(item, HQ) → colour; replaced as a whole (never edited in place), null = nothing coloured.</summary>
    internal static volatile IReadOnlyDictionary<(uint Item, bool Hq), Highlight>? Current;

    /// <summary>Last state seen per game window (for `nettoyage diagnostic`): written by the game thread.</summary>
    internal static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> Seen = new();

    /// <summary>When the last `nettoyage` finished (UTC ticks), for the in-game scan button.</summary>
    internal static long ScannedAt;
}
