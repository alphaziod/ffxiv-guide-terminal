// `collection` reads its unlock states in small parts, one per frame (see ISteppedReader): the game never
// stalls on a long read. The parts themselves are read in CollectionsReader.cs (game thread).

namespace GuideFFXIVTerminal;

/// <summary>One part of one collection: at most <see cref="CollectionModule.StepSize"/> entries.</summary>
internal sealed record CollectionStep(string Key, IReadOnlyList<CollectionEntry> Entries);

internal sealed partial class CollectionModule : ISteppedReader
{
    internal const int StepSize = 250;

    public IReadOnlyList<object> Steps(GameCatalog data, GuideRequest request) =>
        CollectionCatalog.For(data).Kinds
            .SelectMany(kind => kind.Entries.Count == 0
                ? [new CollectionStep(kind.Key, [])]
                : kind.Entries.Chunk(StepSize).Select(part => new CollectionStep(kind.Key, part)))
            .ToArray<object>();

    public object? Combine(IReadOnlyList<object?> parts)
    {
        var read = parts.OfType<(string Key, HashSet<uint>? Ids)>().ToArray();
        // One unreadable part makes the whole collection "non lu": never a partial count shown as complete.
        var failed = read.Where(part => part.Ids is null).Select(part => part.Key).ToHashSet();
        return new CollectionSnapshot(read.Where(part => !failed.Contains(part.Key)).GroupBy(part => part.Key)
            .ToDictionary(group => group.Key, group => (IReadOnlySet<uint>)group.SelectMany(part => part.Ids!).ToHashSet()));
    }
}
