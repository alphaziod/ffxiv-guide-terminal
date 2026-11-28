// Glamour data copied on the game thread: the glamour dresser (prism box) and the armoire (cabinet).
// Both only exist in memory once the player opened them in game, hence the null = "not loaded" parts and the local cache.

namespace GuideFFXIVTerminal;

/// <param name="PrismItems">Base item ids stored in the prism box (duplicates kept), or null while the box is not loaded.</param>
/// <param name="CabinetItems">Item ids currently stored in the armoire, or null while the armoire is not loaded.</param>
internal sealed record MirageSnapshot(IReadOnlyList<uint>? PrismItems, IReadOnlyList<uint>? CabinetItems);

/// <summary>What is saved on disk: each part has its own reading date.</summary>
internal sealed class MirageCacheFile
{
    public DateTimeOffset? PrismReadAt { get; set; }
    public List<uint>? Prism { get; set; }
    public DateTimeOffset? CabinetReadAt { get; set; }
    public List<uint>? Cabinet { get; set; }
}
