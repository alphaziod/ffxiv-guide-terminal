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
/// <param name="SealStart">Seal balance at the start (kept for old saves).</param>
/// <param name="SealEarned">Seals earned during the farm: the sum of the rises of the balance seen (spending never lowers it).</param>
/// <param name="SealLast">Last seal balance seen (-1 = not seen yet).</param>
/// <param name="LastChanged">Last time the tracked inventory changed (null = the start).</param>
/// <param name="DayStart">Start of the game day (daily reset) the farm began in: a new game day ends the session.</param>
/// <param name="Targets">Only these items are counted and coloured; empty = every obtained item.</param>
internal sealed record FarmSession(uint DutyId, string DutyName, DateTimeOffset Started, string Lang, FarmStack[] Baseline, uint SealItem = 0, int? Cap = null,
    string PlanId = "", FarmCompteur Counter = FarmCompteur.Sceaux, long GilStart = 0, uint[]? Targets = null, long SealStart = -1,
    long SealEarned = 0, long SealLast = -1, DateTimeOffset? LastChanged = null, DateTimeOffset? DayStart = null);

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
    /// <summary>A farm ends after this long without any change in the tracked inventory.</summary>
    internal static readonly TimeSpan Idle = TimeSpan.FromHours(6);

    /// <summary>Start of the game day (daily reset) that contains <paramref name="now"/>.</summary>
    internal static DateTimeOffset DayStart(DateTimeOffset now) => ResetClock.Period(ResetKind.Daily, now)?.Start ?? now.Date;

    /// <summary>A session expires after 6 h without a change of the tracked inventory, or when the game day changed.</summary>
    internal static bool Expired(FarmSession session, DateTimeOffset now) =>
        now - (session.LastChanged ?? session.Started) > Idle || (session.DayStart is { } day && DayStart(now) > day);

    /// <summary>Adds the rise of the seal balance since the last look (a fall means seals were spent: nothing is subtracted).</summary>
    internal static FarmSession AdvanceSeals(FarmSession session, long balance)
    {
        if (session.SealItem == 0)
            return session;
        var last = session.SealLast >= 0 ? session.SealLast : session.SealStart >= 0 ? session.SealStart : balance;
        var earned = session.SealEarned + Math.Max(0, balance - last);
        return session.SealLast == balance && session.SealEarned == earned ? session : session with { SealEarned = earned, SealLast = balance };
    }

    /// <summary>The held stacks minus one copy of each gear-set piece that is not worn (that copy is the set's, not spare).</summary>
    internal static FarmStack[] Reserve(FarmStack[] held, IReadOnlySet<uint>? equipped, IReadOnlySet<uint>? gearset)
    {
        if (gearset is null or { Count: 0 })
            return held;
        var kept = new HashSet<uint>(gearset.Where(id => equipped?.Contains(id) != true));
        return [.. held.Select(stack => kept.Remove(stack.Item) ? stack with { Quantity = stack.Quantity - 1 } : stack).Where(stack => stack.Quantity > 0)];
    }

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
    internal static FarmStack[] Candidates(FarmSession session, FarmStack[] held, IReadOnlySet<uint> equipped, Func<uint, Item?> items,
        IReadOnlyDictionary<uint, int> sealsByLevel, int dutyLevel, IReadOnlySet<uint>? gearset = null)
    {
        // Worn pieces are not in the bags: a second copy that is not worn is spare and may leave. One copy of each gear-set
        // piece that is not worn is kept back (it belongs to the set).
        var spare = Reserve(held, equipped, gearset);
        var spareByItem = spare.GroupBy(stack => (stack.Item, stack.Hq)).ToDictionary(group => group.Key, group => group.Sum(stack => stack.Quantity));
        var gained = Gained(session.Baseline, held, null, session.Targets)
            .Select(stack => stack with { Quantity = Math.Min(stack.Quantity, spareByItem.GetValueOrDefault((stack.Item, stack.Hq))) })
            .Where(stack => stack.Quantity > 0).ToArray();
        if (session.Counter != FarmCompteur.Sceaux || dutyLevel <= 0)
            return gained;
        var cap = dutyLevel + 5;
        var deliverable = spare.Where(stack => items(stack.Item) is { } row && row.LevelEquip > 0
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
    private static readonly object FileGate = new();
    private static readonly Dictionary<string, FarmSession> Sessions = [];
    private static readonly HashSet<string> Paused = [];
    private static readonly HashSet<string> Loaded = [];
    private static readonly Dictionary<(uint Item, bool Hq), (double Price, DateTimeOffset Seen)> Net = [];
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private static long version, written;

    /// <summary>A market price is kept this long, then ignored.</summary>
    internal static readonly TimeSpan PriceLife = TimeSpan.FromMinutes(30);
    internal static Func<DateTimeOffset> Clock = () => DateTimeOffset.UtcNow;

    internal static FarmSession? Get(string key, string? directory)
    {
        lock (Gate)
        {
            Load(directory);
            return Sessions.GetValueOrDefault(key);
        }
    }

    /// <summary>The session of a character, or null; an expired one is removed (and its colours are the caller's to drop).</summary>
    internal static FarmSession? GetActive(string key, string? directory, DateTimeOffset now, out bool expired)
    {
        expired = false;
        var session = Get(key, directory);
        if (session is null || !FarmCalc.Expired(session, now))
            return session;
        Put(key, null, directory);
        expired = true;
        return null;
    }

    /// <summary>Saves (or, with null, removes) the farm of a character, and writes farm.json.</summary>
    internal static void Put(string key, FarmSession? session, string? directory)
    {
        string? json;
        long mine;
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
            (json, mine) = Snapshot(directory);
        }
        Write(directory, json, mine);
    }

    /// <summary>Changes the session of a character only if it still exists (a farm stopped meanwhile is never brought back).</summary>
    internal static FarmSession? Update(string key, string? directory, Func<FarmSession, FarmSession> change)
    {
        string? json;
        long mine;
        FarmSession updated;
        lock (Gate)
        {
            Load(directory);
            if (!Sessions.TryGetValue(key, out var current))
                return null;
            updated = change(current);
            if (updated == current)
                return current;
            Sessions[key] = updated;
            (json, mine) = Snapshot(directory);
        }
        Write(directory, json, mine);
        return updated;
    }

    /// <summary>Net market price per unit (tax deducted) of the items seen by the last `farm` answer. The bar only reads this
    /// cache: it never waits for Universalis (the answer, on its own thread, refreshes it). Each price lives 30 minutes.</summary>
    internal static void SetPrices(IReadOnlyDictionary<(uint Item, bool Hq), double> net)
    {
        lock (Gate)
        {
            var now = Clock();
            foreach (var (item, price) in net)
                Net[item] = (price, now);
            foreach (var old in Net.Where(entry => now - entry.Value.Seen > PriceLife).Select(entry => entry.Key).ToArray())
                Net.Remove(old);
        }
    }

    internal static double? Price(uint item, bool hq)
    {
        lock (Gate)
            return Net.TryGetValue((item, hq), out var entry) && Clock() - entry.Seen <= PriceLife ? entry.Price : null;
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

    /// <summary>The file content, copied under the lock (the game thread reads the sessions: it must never wait for the disk).</summary>
    private static (string? Json, long Version) Snapshot(string? directory) =>
        directory is null ? (null, 0) : (JsonSerializer.Serialize(Sessions, Json), ++version);

    private static void Write(string? directory, string? json, long mine)
    {
        if (directory is null || json is null)
            return;
        lock (FileGate)
        {
            if (mine < written)
                return;   // a newer state was already written
            try
            {
                Directory.CreateDirectory(directory);
                var path = Path.Combine(directory, "farm.json");
                var temporary = path + ".tmp";
                File.WriteAllText(temporary, json);
                File.Move(temporary, path, overwrite: true);
                written = mine;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // Not saved: the farm still runs in memory until the plugin reloads.
            }
        }
    }
}

/// <summary>What the game thread did when the farm started (null parts = not done, with the reason in Problem).</summary>
/// <param name="Opened">The mission window was opened on the duty.</param>
/// <param name="Unrestricted">Value written to "Unrestricted Party" (null = not written).</param>
/// <param name="LevelSync">Value written to "Level sync" (null = not written).</param>
/// <param name="GearsetItems">Item ids saved in gear sets (null = not read).</param>
internal sealed record FarmSnapshot(bool Opened, bool? Unrestricted, bool? LevelSync, string? Problem, IReadOnlySet<uint>? GearsetItems = null);
