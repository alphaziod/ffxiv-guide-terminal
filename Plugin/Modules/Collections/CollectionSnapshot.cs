// What the game says is unlocked, copied on the game thread (see CollectionsReader.cs).

namespace GuideFFXIVTerminal;

/// <summary>
/// Unlocked ids per collection key ("montures", "emotes"…). A key that is missing means "not read"
/// (the game did not answer for that collection); an empty set means "read, nothing unlocked".
/// </summary>
internal sealed record CollectionSnapshot(IReadOnlyDictionary<string, IReadOnlySet<uint>> Unlocked);
