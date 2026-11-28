// Game-thread readers of the collection modules (excluded from the test build: game memory is not available there).
// Every collection is read on its own: one that the game cannot answer stays absent ("non lu").

using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

internal sealed partial class CollectionModule
{
    public object? ReadGame(GameReadContext context, GuideRequest request) => CollectionsReader.ReadCollections(context, null);
}

internal sealed partial class TripleTriadModule
{
    public object? ReadGame(GameReadContext context, GuideRequest request) => CollectionsReader.ReadCollections(context, "cartes");
}

internal static class CollectionsReader
{
    /// <summary>Reads IUnlockState for every collection (or only <paramref name="only"/>).</summary>
    internal static CollectionSnapshot ReadCollections(GameReadContext context, string? only)
    {
        var unlocked = new Dictionary<string, IReadOnlySet<uint>>();
        var unlocks = context.Unlocks;
        foreach (var kind in CollectionCatalog.For(context.Data).Kinds.Where(kind => only is null || kind.Key == only))
        {
            try
            {
                Func<uint, bool>? test = kind.Key switch
                {
                    "montures" => Test<Mount>(context, unlocks.IsMountUnlocked),
                    "mini-familiers" => Test<Companion>(context, unlocks.IsCompanionUnlocked),
                    "emotes" => Test<Emote>(context, unlocks.IsEmoteUnlocked),
                    "orchestrions" => Test<Orchestrion>(context, unlocks.IsOrchestrionUnlocked),
                    "cartes" => Test<TripleTriadCard>(context, unlocks.IsTripleTriadCardUnlocked),
                    "accessoires" => Test<Ornament>(context, unlocks.IsOrnamentUnlocked),
                    "lunettes" => Test<Glasses>(context, unlocks.IsGlassesUnlocked),
                    "bardes" => Test<BuddyEquip>(context, unlocks.IsBuddyEquipUnlocked),
                    "souvenirs" => Test<McGuffin>(context, unlocks.IsMcGuffinUnlocked),
                    "coiffures" => Test<CharaMakeCustomize>(context, unlocks.IsCharaMakeCustomizeUnlocked),
                    _ => null,
                };
                if (test is null)
                    continue;
                // Hairstyles are keyed by unlock link but detected on one representative row.
                unlocked[kind.Key] = kind.Entries.Where(entry => test(entry.Probe)).Select(entry => entry.Id).ToHashSet();
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                // This collection is not readable with the running game version: it stays "non lu".
            }
        }
        return new CollectionSnapshot(unlocked);
    }

    private static Func<uint, bool> Test<T>(GameReadContext context, Func<T, bool> unlocked) where T : struct, Lumina.Excel.IExcelRow<T>
    {
        var sheet = context.Data.Sheet<T>();
        return row => sheet.GetRowOrDefault(row) is { } found && unlocked(found);
    }
}
