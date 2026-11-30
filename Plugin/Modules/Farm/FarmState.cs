// `farm DONJON`: farm mode state and arithmetic, with no game memory (the game-thread parts are in FarmReader.cs).
//
// Start = remember what the bags and the armoury hold. Everything obtained since is "current - start", valued with the
// same expert-delivery rule as `nettoyage` (NettoyageModule.ExpertSeals), so both commands always agree.

using System.Text.Json;
using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

/// <summary>One kind of item (and quality) held: the unit the start point and the current inventory are compared in.</summary>
internal readonly record struct FarmStack(uint Item, bool Hq, int Quantity);

/// <summary>The farm being done by one character. Saved on disk (farm.json), so it survives a plugin reload.</summary>
/// <param name="SealItem">Item id of the Grand Company seal (0 = no company), to read how many seals are held.</param>
/// <param name="Cap">Seal cap of the rank, or null when unknown.</param>
/// <param name="Lang">Answer language of the request that started it (the bar text follows it).</param>
/// <param name="DutyId">ContentFinderCondition of a mission plan, else 0. DutyName is the plan's display name.</param>
/// <param name="PlanId">Id of the FarmPlan ("" for a duty found by name).</param>
/// <param name="Counter">What the bar counts.</param>
/// <param name="GilStart">Gils held at the start (gil counter).</param>
/// <param name="Targets">Only these items are counted and coloured; empty = every obtained item.</param>
internal sealed record FarmSession(uint DutyId, string DutyName, DateTimeOffset Started, string Lang, FarmStack[] Baseline, uint SealItem = 0, int? Cap = null,
    string PlanId = "", FarmCompteur Counter = FarmCompteur.Sceaux, long GilStart = 0, uint[]? Targets = null, long SealStart = -1);

/// <summary>What the player gets for one obtained item. Target: "sceaux" (expert delivery), "vendre" (NPC) or "autre".</summary>
/// <param name="Value">Estimated worth in gils: the best of the NPC price and the (cached) market net price.</param>
internal sealed record FarmLine(uint Id, string Name, bool Hq, int Quantity, int Seals, double Vendor, string Target, int Rarity, double Value = 0);

internal sealed record FarmReport(IReadOnlyList<FarmLine> Lines)
{
    internal int Items => Lines.Sum(line => line.Quantity);
    internal int Seals => Lines.Sum(line => line.Seals);
    internal int SealItems => Lines.Where(line => line.Target == "sceaux").Sum(line => line.Quantity);
    internal int SellItems => Lines.Where(line => line.Target == "vendre").Sum(line => line.Quantity);
    internal double Vendor => Lines.Where(line => line.Target == "vendre").Sum(line => line.Vendor);
    /// <summary>Estimated worth of everything obtained that can be sold (gil counter).</summary>
    internal double Worth => Lines.Sum(line => line.Value);

    /// <summary>Colours for the game's inventory windows: only what leaves (seals or NPC).</summary>
    internal IReadOnlyDictionary<(uint Item, bool Hq), Highlight> Plan() =>
        Lines.Where(line => line.Target is "sceaux" or "vendre")
            .GroupBy(line => (line.Id, line.Hq))
            .ToDictionary(group => group.Key, group => group.First().Target == "sceaux" ? Highlight.Seals : Highlight.Sell);
}

internal static class FarmCalc
{
    /// <summary>Places counted by the farm: the bags and the armoury chest (not crystals, saddlebags or retainers).</summary>
    internal static bool Counted(InventoryStack stack) => stack.Place is "sacs" or "arsenal";

    /// <summary>The stacks of the bags and the armoury, summed per item and quality.</summary>
    internal static FarmStack[] Held(IEnumerable<InventoryStack> stacks) =>
        stacks.Where(stack => stack.ItemId > 0 && stack.Quantity > 0 && Counted(stack))
            .GroupBy(stack => (stack.ItemId, stack.Hq))
            .Select(group => new FarmStack(group.Key.ItemId, group.Key.Hq, group.Sum(stack => stack.Quantity)))
            .OrderBy(stack => stack.Item).ThenBy(stack => stack.Hq).ToArray();

    /// <summary>Obtained since the start: current minus start, per item and quality (never negative). Worn items are left out.</summary>
    internal static FarmStack[] Gained(IEnumerable<FarmStack> baseline, IEnumerable<FarmStack> current, IReadOnlySet<uint>? worn = null, IReadOnlyCollection<uint>? only = null)
    {
        var start = baseline.GroupBy(stack => (stack.Item, stack.Hq)).ToDictionary(group => group.Key, group => group.Sum(stack => stack.Quantity));
        return current.GroupBy(stack => (stack.Item, stack.Hq))
            .Select(group => new FarmStack(group.Key.Item, group.Key.Hq, group.Sum(stack => stack.Quantity) - start.GetValueOrDefault(group.Key)))
            .Where(stack => stack.Quantity > 0 && worn?.Contains(stack.Item) != true && (only is null or { Count: 0 } || only.Contains(stack.Item)))
            .OrderBy(stack => stack.Item).ThenBy(stack => stack.Hq).ToArray();
    }

    /// <summary>
    /// What the farm counts. Seal farm of a duty: every deliverable piece of gear held (bags + armoury, not worn) whose level is
    /// at most the duty's level + 5 — the whole set, even the pieces picked up before the start — plus anything gained since the
    /// start. Never the high-level gear. Other farms: only what was gained since the start.
    /// </summary>
    internal static FarmStack[] Candidates(FarmSession session, FarmStack[] held, IReadOnlySet<uint> worn, Func<uint, Item?> items,
        IReadOnlyDictionary<uint, int> sealsByLevel, int dutyLevel)
    {
        var gained = Gained(session.Baseline, held, worn, session.Targets);
        if (session.Counter != FarmCompteur.Sceaux || dutyLevel <= 0)
            return gained;
        var cap = dutyLevel + 5;
        var deliverable = held.Where(stack => !worn.Contains(stack.Item) && items(stack.Item) is { } row && row.LevelEquip > 0
            && row.LevelEquip <= cap && NettoyageModule.ExpertSeals(row, sealsByLevel) is not null);
        // Un équipement au-dessus du niveau du donjon n'est jamais proposé, même gagné pendant le farm (roulette niveau 100…).
        var safeGained = gained.Where(stack => items(stack.Item) is not { } row || row.LevelEquip <= cap);
        return [.. safeGained.Concat(deliverable).GroupBy(stack => (stack.Item, stack.Hq)).Select(group => group.MaxBy(stack => stack.Quantity)!)
            .OrderBy(stack => stack.Item).ThenBy(stack => stack.Hq)];
    }

    /// <summary>Level required by the farmed duty (0 when the farm is not a duty).</summary>
    internal static int DutyLevel(GameCatalog data, FarmSession session) =>
        session.DutyId == 0 ? 0 : data.Sheet<ContentFinderCondition>().GetRowOrDefault(session.DutyId)?.ClassJobLevelRequired ?? 0;

    /// <summary>Values the obtained items: seals when the expert delivery pays, else the NPC price, else nothing.</summary>
    internal static FarmReport Report(IEnumerable<FarmStack> gained, Func<uint, Item?> items, IReadOnlyDictionary<uint, int> sealsByLevel,
        Func<uint, bool, double?>? marketNet = null)
    {
        var lines = new List<FarmLine>();
        foreach (var stack in gained)
        {
            if (items(stack.Item) is not { } row || row.Name.IsEmpty)
                continue;
            var vendor = row.PriceLow * stack.Quantity * (stack.Hq ? 1.1 : 1);
            var worth = Math.Max(vendor, (marketNet?.Invoke(row.RowId, stack.Hq) ?? 0) * stack.Quantity);
            if (NettoyageModule.ExpertSeals(row, sealsByLevel) is { } perPiece)
                lines.Add(new(row.RowId, row.Name.ExtractText(), stack.Hq, stack.Quantity, perPiece * stack.Quantity, vendor, "sceaux", row.Rarity, worth));
            // Old fallback: sold to an NPC (never rare items: those are checked by hand).
            else if (row.PriceLow > 0 && row.Rarity < 4 && !row.IsIndisposable)
                lines.Add(new(row.RowId, row.Name.ExtractText(), stack.Hq, stack.Quantity, 0, vendor, "vendre", row.Rarity, worth));
            else
                lines.Add(new(row.RowId, row.Name.ExtractText(), stack.Hq, stack.Quantity, 0, 0, "autre", row.Rarity, worth));
        }
        return new(lines.OrderByDescending(line => line.Seals).ThenByDescending(line => line.Vendor).ThenBy(line => line.Name, StringComparer.Ordinal).ToArray());
    }

    /// <summary>"1 240" with a no-break space, the way gils and seals are written elsewhere.</summary>
    internal static string Number(int value) => Gil.Number(value);

    /// <summary>"+1 240" or "-300".</summary>
    internal static string Signed(long value) => (value < 0 ? "-" : "+") + Gil.Number(Math.Abs(value));
}

/// <summary>Farms saved per character (key = anonymous character key). In memory when there is no folder (tests).</summary>
internal static class FarmStore
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, FarmSession> Sessions = [];
    private static readonly HashSet<string> Paused = [];
    private static readonly HashSet<string> Loaded = [];
    private static readonly Dictionary<(uint Item, bool Hq), double> Net = [];
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    internal static FarmSession? Get(string key, string? directory)
    {
        lock (Gate)
        {
            Load(directory);
            return Sessions.GetValueOrDefault(key);
        }
    }

    /// <summary>Saves (or, with null, removes) the farm of a character, and writes farm.json.</summary>
    internal static void Put(string key, FarmSession? session, string? directory)
    {
        lock (Gate)
        {
            Load(directory);
            if (session is null)
            {
                Sessions.Remove(key);
                Paused.Remove(key);
            }
            else
                Sessions[key] = session;
            Save(directory);
        }
    }

    /// <summary>Net market price per unit (tax deducted) of the items seen by the last `farm` answer. The bar only reads this
    /// cache: it never waits for Universalis (the answer, on its own thread, refreshes it).</summary>
    internal static void SetPrices(IReadOnlyDictionary<(uint Item, bool Hq), double> net)
    {
        lock (Gate)
        {
            Net.Clear();
            foreach (var (item, price) in net)
                Net[item] = price;
        }
    }

    internal static double? Price(uint item, bool hq)
    {
        lock (Gate)
            return Net.TryGetValue((item, hq), out var price) ? price : null;
    }

    /// <summary>The display toggled by a click on the bar entry: lives in memory only.</summary>
    internal static bool IsPaused(string key)
    {
        lock (Gate)
            return Paused.Contains(key);
    }

    internal static bool TogglePause(string key)
    {
        lock (Gate)
            return !Paused.Remove(key) && Paused.Add(key);
    }

    private static void Load(string? directory)
    {
        if (directory is null || !Loaded.Add(directory))
            return;
        try
        {
            var path = Path.Combine(directory, "farm.json");
            if (File.Exists(path) && JsonSerializer.Deserialize<Dictionary<string, FarmSession>>(File.ReadAllText(path), Json) is { } saved)
                foreach (var (key, session) in saved)
                    Sessions.TryAdd(key, session);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            // A damaged file only loses the start point: the next `farm DONJON` writes a new one.
        }
    }

    private static void Save(string? directory)
    {
        if (directory is null)
            return;
        try
        {
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, "farm.json");
            var temporary = path + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(Sessions, Json));
            File.Move(temporary, path, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Not saved: the farm still runs in memory until the plugin reloads.
        }
    }
}

/// <summary>What the game thread did when the farm started (null parts = not done, with the reason in Problem).</summary>
/// <param name="Opened">The mission window was opened on the duty.</param>
/// <param name="Unrestricted">Value written to "Unrestricted Party" (null = not written).</param>
/// <param name="LevelSync">Value written to "Level sync" (null = not written).</param>
internal sealed record FarmSnapshot(bool Opened, bool? Unrestricted, bool? LevelSync, string? Problem);
