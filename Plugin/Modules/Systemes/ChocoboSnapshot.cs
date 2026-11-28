// Chocobo companion state copied on the game thread (null parts = not read).

namespace GuideFFXIVTerminal;

/// <param name="Rank">Companion rank (0 = never read or no chocobo yet).</param>
/// <param name="CurrentXp">Experience gained in the current rank.</param>
/// <param name="TimeLeft">Seconds of companion time left (0 when none is summoned).</param>
/// <param name="FavoriteFeed">Raw favourite feed index read from the companion.</param>
/// <param name="UnlockedBarding">BuddyEquip rows unlocked, or null when the game function is unavailable.</param>
/// <param name="UnlockedCommands">BuddyAction rows whose unlock link is set, or null when unreadable.</param>
internal sealed record ChocoboSnapshot(int Rank, long CurrentXp, int Stars, int SkillPoints, double TimeLeft, int FavoriteFeed,
    IReadOnlySet<uint>? UnlockedBarding, IReadOnlySet<uint>? UnlockedCommands);
