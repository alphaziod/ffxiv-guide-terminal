// What `nettoyage` and `farm` ask the in-game highlight to colour (see InventoryHighlighter, game side only).

namespace GuideFFXIVTerminal;

internal enum Highlight : byte { None, Sell, Check, Seals }

internal static class HighlightPlan
{
    private sealed record Tagged(IReadOnlyDictionary<(uint Item, bool Hq), Highlight> Plan, string Key);

    /// <summary>A `nettoyage` plan stays valid this long after its scan.</summary>
    internal static readonly TimeSpan CurrentLife = TimeSpan.FromMinutes(30);
    internal static Func<DateTime> Clock = () => DateTime.UtcNow;

    /// <summary>Key of the character whose request is being answered (set by the request runner, background thread).</summary>
    internal static readonly AsyncLocal<string?> Requester = new();

    /// <summary>Key of the character logged in the game (kept up to date on the game thread by the farm ticker).</summary>
    internal static volatile string? Connected;

    private static volatile Tagged? current;
    private static volatile Tagged? farm;

    private static string KeyNow => Requester.Value ?? Connected ?? "";

    /// <summary>(item, HQ) → colour; replaced as a whole (never edited in place), null = nothing coloured. The plan remembers
    /// the character it was made for.</summary>
    internal static IReadOnlyDictionary<(uint Item, bool Hq), Highlight>? Current
    {
        get => current?.Plan;
        set => current = value is null ? null : new(value, KeyNow);
    }

    /// <summary>The `farm` plan (items obtained since its start). While it has entries, only these are coloured in the inventory
    /// (the `nettoyage` plan waits underneath) and in the Grand Company expert delivery list.</summary>
    internal static IReadOnlyDictionary<(uint Item, bool Hq), Highlight>? Farm
    {
        get => farm?.Plan;
        set => farm = value is null ? null : new(value, KeyNow);
    }

    /// <summary>What the inventory windows paint: the farm plan when a farm runs (an empty one does not hide the other plan),
    /// else the `nettoyage` plan while it is recent. A plan made for another character colours nothing.</summary>
    internal static IReadOnlyDictionary<(uint Item, bool Hq), Highlight>? Effective
    {
        get
        {
            var logged = Connected ?? "";
            if (farm is { Plan.Count: > 0 } running && Matches(running.Key, logged))
                return running.Plan;
            if (current is { } scan && Matches(scan.Key, logged) && !CurrentExpired())
                return scan.Plan;
            return null;
        }
    }

    private static bool Matches(string planKey, string logged) => planKey.Length == 0 || logged.Length == 0 || planKey == logged;

    private static bool CurrentExpired()
    {
        var scanned = Interlocked.Read(ref ScannedAt);
        return scanned > 0 && Clock() - new DateTime(scanned, DateTimeKind.Utc) > CurrentLife;
    }

    /// <summary>Last state seen per game window (for `nettoyage diagnostic`): written by the game thread.</summary>
    internal static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> Seen = new();

    /// <summary>When the last `nettoyage` finished (UTC ticks), for the in-game scan button.</summary>
    internal static long ScannedAt;
}
