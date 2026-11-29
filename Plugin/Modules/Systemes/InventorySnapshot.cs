// Plain records for the inventory commands: what the game thread copies (snapshot) and what is
// kept on disk per retainer (cache). Retainer inventories only exist in memory while the player has
// opened them, hence the cache.

namespace GuideFFXIVTerminal;

/// <summary>One stack in one of the player's own spaces ("sacs", "arsenal", "équipement porté", "sacoche"…).</summary>
internal sealed record SpaceStack(uint ItemId, int Quantity, bool Hq, string Space);

/// <summary>One item of a retainer's inventory pages.</summary>
internal sealed record RetainerStack(uint ItemId, int Quantity, bool Hq);

/// <summary>One item a retainer has for sale, with its unit price.</summary>
internal sealed record RetainerListing(uint ItemId, int Quantity, bool Hq, uint Price);

/// <summary>A retainer as read right now. Null lists mean "this part is not loaded in game memory".</summary>
internal sealed record RetainerRead(string Id, string Name, int ItemCount, IReadOnlyList<RetainerStack>? Stacks, IReadOnlyList<RetainerListing>? Listings);

/// <param name="Mine">Everything the player carries or wears, or null when unreadable.</param>
/// <param name="Retainers">Retainers of the character, or null while the game has not loaded the list.</param>
internal sealed record InventorySnapshot(IReadOnlyList<SpaceStack>? Mine, IReadOnlyList<RetainerRead>? Retainers);

/// <summary>What is saved on disk for one retainer (each part has its own date).</summary>
internal sealed class RetainerCacheEntry
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public DateTimeOffset? StacksReadAt { get; set; }
    public List<RetainerStack>? Stacks { get; set; }
    public DateTimeOffset? ListingsReadAt { get; set; }
    public List<RetainerListing>? Listings { get; set; }
}

internal sealed class RetainerCacheFile
{
    public List<RetainerCacheEntry> Retainers { get; set; } = [];
}

/// <summary>A retainer after merging the live read with the cache.</summary>
internal sealed record RetainerView(string Id, string Name, IReadOnlyList<RetainerStack>? Stacks, DateTimeOffset? StacksReadAt, bool StacksLive,
    IReadOnlyList<RetainerListing>? Listings, DateTimeOffset? ListingsReadAt, bool ListingsLive);

internal static class RetainerStore
{
    private const string Module = "inventaire";
    private const string FileName = "servants.json";

    /// <summary>
    /// Merges what the game has loaded now into the local cache, saves it and returns one view per retainer.
    /// When the retainer list is not loaded, the cached retainers are returned as they were.
    /// </summary>
    internal static IReadOnlyList<RetainerView> Merge(string? storage, string characterKey, InventorySnapshot? snapshot, DateTimeOffset now)
    {
        var cache = new LocalCache<RetainerCacheFile>(storage, Module, characterKey, FileName);
        var file = cache.Load() ?? new RetainerCacheFile();
        var live = new Dictionary<string, (bool Stacks, bool Listings)>();
        var changed = false;
        if (snapshot?.Retainers is { } retainers)
        {
            // The retainer list is the truth: retainers that no longer exist leave the cache.
            var ids = retainers.Select(retainer => retainer.Id).ToHashSet();
            changed |= file.Retainers.RemoveAll(entry => !ids.Contains(entry.Id)) > 0;
            foreach (var read in retainers)
            {
                var entry = file.Retainers.FirstOrDefault(candidate => candidate.Id == read.Id);
                if (entry is null)
                {
                    entry = new RetainerCacheEntry { Id = read.Id };
                    file.Retainers.Add(entry);
                    changed = true;
                }
                if (entry.Name != read.Name)
                {
                    entry.Name = read.Name;
                    changed = true;
                }
                if (read.Stacks is not null)
                {
                    entry.Stacks = [.. read.Stacks];
                    entry.StacksReadAt = now;
                    changed = true;
                }
                if (read.Listings is not null)
                {
                    entry.Listings = [.. read.Listings];
                    entry.ListingsReadAt = now;
                    changed = true;
                }
                live[read.Id] = (read.Stacks is not null, read.Listings is not null);
            }
        }
        if (changed)
            cache.Save(file);
        return file.Retainers.Select(entry =>
        {
            var state = live.GetValueOrDefault(entry.Id);
            return new RetainerView(entry.Id, entry.Name, entry.Stacks, entry.StacksReadAt, state.Stacks, entry.Listings, entry.ListingsReadAt, state.Listings);
        }).ToArray();
    }

    /// <summary>"lu maintenant" or "en cache (relevé il y a X)", for a part that has been read at least once.</summary>
    internal static string Provenance(bool live, DateTimeOffset? readAt, DateTimeOffset now) =>
        live ? Loc.T("détecté") : readAt is { } at ? Loc.F("en cache (relevé {0})", SystemeText.Age(at, now)) : Loc.T("non lu");

    /// <summary>"relevé il y a X" for a part that is only known from the cache.</summary>
    internal static string CacheNote(DateTimeOffset? readAt, DateTimeOffset now) =>
        readAt is { } at ? Loc.F("relevé {0}", SystemeText.Age(at, now)) : Loc.T("non lu");

    internal static string OpenRetainersHint => Loc.T("non lu : ouvre l’inventaire de tes servants une fois");
    internal static string OpenListingsHint => Loc.T("non lu : ouvre la liste de vente du servant une fois");
}
