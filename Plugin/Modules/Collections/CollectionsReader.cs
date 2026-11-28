// Game-thread readers of the collection modules (excluded from the test build: game memory is not available there).
// Every collection is read on its own: one that the game cannot answer stays absent ("non lu").

using Dalamud.Plugin.Services;
using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

internal sealed partial class CollectionModule
{
    public object? ReadStep(GameReadContext context, object step) =>
        step is CollectionStep part ? CollectionsReader.ReadPart(context, part.Key, part.Entries) : null;

    public void Prepare(GameCatalog data, GuideRequest request) => _ = CollectionCatalog.For(data);

    public object? ReadGame(GameReadContext context, GuideRequest request) => CollectionsReader.ReadCollections(context, null);
}

internal static class CollectionsReader
{
    /// <summary>One part of one collection (game thread). Null ids: not readable with this game version.</summary>
    internal static (string Key, HashSet<uint>? Ids) ReadPart(GameReadContext context, string key, IReadOnlyList<CollectionEntry> entries)
    {
        try
        {
            var test = TestFor(context, key);
            return test is null ? (key, null) : (key, entries.Where(entry => test(entry.Probe)).Select(entry => entry.Id).ToHashSet());
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return (key, null);
        }
    }

    private static Func<uint, bool>? TestFor(GameReadContext context, string key)
    {
        var unlocks = context.Unlocks;
        return key switch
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
    }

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

internal sealed partial class AchievementsModule
{
    public void Prepare(GameCatalog data, GuideRequest request) => _ = AchievementCatalog.For(data);

    public object? ReadGame(GameReadContext context, GuideRequest request)
    {
        var unlocks = context.Unlocks;
        var sheet = context.Data.Sheet<Lumina.Excel.Sheets.Achievement>();
        HashSet<uint>? complete = null;
        try
        {
            if (unlocks.IsAchievementListLoaded)
                complete = AchievementCatalog.For(context.Data).All.Where(info => sheet.GetRowOrDefault(info.Id) is { } row && unlocks.IsAchievementComplete(row)).Select(info => info.Id).ToHashSet();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            // Not readable: stays "non lu".
        }
        HashSet<uint>? titles = null;
        var titlesLoaded = false;
        try
        {
            titlesLoaded = unlocks.IsTitleListLoaded;
            if (titlesLoaded)
                titles = context.Data.Sheet<Lumina.Excel.Sheets.Title>().Where(row => row.RowId > 0 && unlocks.IsTitleUnlocked(row)).Select(row => row.RowId).ToHashSet();
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            titlesLoaded = false;
        }
        return new AchievementSnapshot(complete is not null, complete, titlesLoaded, titles, CollectionsReader.ReadCollections(context, null));
    }
}

internal sealed partial class ExplorationModule
{
    public void Prepare(GameCatalog data, GuideRequest request) => _ = VistaCatalog.For(data);

    public object? ReadGame(GameReadContext context, GuideRequest request)
    {
        try
        {
            var sheet = context.Data.Sheet<Adventure>();
            byte? logState = null;
            int? direct = null;
            var first = sheet.First().RowId;
            unsafe
            {
                var state = FFXIVClientStructs.FFXIV.Client.Game.UI.PlayerState.Instance();
                if (state is not null && state->IsLoaded)
                {
                    logState = state->SightseeingLogUnlockState;
                    direct = VistaCatalog.For(context.Data).All.Count(vista => vista.Id >= first && state->IsAdventureComplete(vista.Id - first));
                }
            }
            return new ExplorationSnapshot(VistaCatalog.For(context.Data).All
                .Where(vista => sheet.GetRowOrDefault(vista.Id) is { } row && context.Unlocks.IsAdventureComplete(row)).Select(vista => vista.Id).ToHashSet(),
                logState, direct);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return new ExplorationSnapshot(null);
        }
    }
}

internal sealed partial class BlueMageModule
{
    public void Prepare(GameCatalog data, GuideRequest request) => _ = BlueSpellCatalog.For(data);

    public object? ReadGame(GameReadContext context, GuideRequest request)
    {
        try
        {
            var sheet = context.Data.Sheet<AozAction>();
            return new BlueMageSnapshot(BlueSpellCatalog.For(context.Data).All
                .Where(spell => sheet.GetRowOrDefault(spell.Id) is { } row && context.Unlocks.IsAozActionUnlocked(row)).Select(spell => spell.Id).ToHashSet());
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return new BlueMageSnapshot(null);
        }
    }
}

internal sealed partial class FishingModule
{
    public void Prepare(GameCatalog data, GuideRequest request) => _ = FishCatalog.For(data);

    public object? ReadGame(GameReadContext context, GuideRequest request) => ReadLog(context);

    // PlayerState is native memory: read it here on the game thread, only once the log is loaded.
    private static unsafe FishingSnapshot ReadLog(GameReadContext context)
    {
        try
        {
            var state = FFXIVClientStructs.FFXIV.Client.Game.UI.PlayerState.Instance();
            if (state is null || !state->IsLoaded)
                return new FishingSnapshot(null, null);
            var all = FishCatalog.For(context.Data).All;
            return new FishingSnapshot(
                all.Where(info => !info.Spear && state->IsFishCaught(info.LogId)).Select(info => info.LogId).ToHashSet(),
                all.Where(info => info.Spear && state->IsSpearfishCaught(info.LogId)).Select(info => info.LogId).ToHashSet());
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return new FishingSnapshot(null, null);
        }
    }
}
