// Market board prices from Universalis.

using System.Globalization;
using System.Net.Http;
using System.Text.Json;

namespace GuideFFXIVTerminal;

/// <summary>Aggregated prices of one item on the home world and its data center.</summary>
internal sealed record MarketPrice(
    uint ItemId,
    bool Hq,
    double? WorldListing,
    double? WorldAverage,
    double? WorldRecent,
    double WorldVelocity,
    double? DcListing,
    double? DcAverage,
    double DcVelocity,
    DateTimeOffset? Updated)
{
    /// <summary>Cheapest listing on the whole region and the world that holds it (aggregated endpoint).</summary>
    internal double? RegionListing { get; init; }
    internal uint? RegionListingWorld { get; init; }
    internal uint? DcListingWorld { get; init; }
    internal double? RegionAverage { get; init; }
    internal double RegionVelocity { get; init; }

    /// <summary>Realistic sale price on the world: the lowest listing, capped near the recent average sale.</summary>
    internal double? SellPrice => (WorldListing, WorldAverage ?? DcAverage) switch
    {
        ({ } listing, { } average) => Math.Min(listing, average * 1.15),
        ({ } listing, null) => WorldRecent is { } recent ? Math.Min(listing, recent * 1.15) : listing,
        (null, { } average) => average,
        _ => WorldRecent,
    };

    /// <summary>Price used to DECIDE an NPC sale: the best of the cheapest listing and the recent sale price, so one cheap listing cannot condemn an item.</summary>
    internal double? DecisionPrice => (WorldListing, WorldRecent) switch
    {
        ({ } listing, { } recent) => Math.Max(listing, recent),
        ({ } listing, null) => (WorldAverage ?? DcAverage) is { } average ? Math.Max(listing, average) : listing,
        (null, { } recent) => recent,
        _ => WorldAverage ?? DcAverage,
    };

    /// <summary>
    /// False when the only figure is a listing nobody bought recently: such prices are often
    /// placeholders (20 000 000 gils for a starter bow) and must not be counted as money to earn.
    /// </summary>
    internal bool Reliable => WorldAverage is not null || DcAverage is not null || WorldRecent is not null;

    /// <summary>Cheapest purchase on the data center (cross-world buying is allowed).</summary>
    internal double? BuyPrice => DcListing ?? WorldListing ?? DcAverage;
}

internal interface IMarket
{
    /// <summary>Known prices. Items absent from the market have no entry.</summary>
    IReadOnlyDictionary<(uint Item, bool Hq), MarketPrice> Prices(IReadOnlyCollection<uint> itemIds, uint worldId);

    /// <summary>
    /// Lowest retainer-city tax this week (0, 3 or 5 %) and the city that offers it.
    /// Sellers can list from any city, so the cheapest one is what matters.
    /// </summary>
    (double Rate, string? City) TaxRate(uint worldId) => (DefaultTax, null);

    internal const double DefaultTax = 0.05;
}

/// <summary>One listing of the market board (per unit price, one stack).</summary>
/// <param name="Tax">Tax shown by Universalis for this listing (gil, separate from the unit price and the total), or null.</param>
internal sealed record MarketListing(uint WorldId, string World, double Unit, int Quantity, bool Hq, string? Retainer, double? Tax, DateTimeOffset? Reviewed);

/// <summary>One completed sale.</summary>
internal sealed record MarketSale(string World, double Unit, int Quantity, bool Hq, DateTimeOffset At);

/// <summary>Listings and sales of one item over a scope (world, data center or region).</summary>
/// <param name="Scope">Name used in the request ("Cerberus", "Chaos", "Europe").</param>
/// <param name="WorldUploads">Last data upload per world id (age of the figures).</param>
internal sealed record MarketBook(uint ItemId, string Scope, IReadOnlyList<MarketListing> Listings, IReadOnlyList<MarketSale> Sales,
    IReadOnlyDictionary<uint, DateTimeOffset> WorldUploads, DateTimeOffset? LastUpload, double SaleVelocity, double NqVelocity, double HqVelocity,
    int UnitsForSale);

/// <summary>A data center and the ids of its worlds, as listed by Universalis.</summary>
internal sealed record MarketDataCenter(string Name, string Region, IReadOnlyList<uint> Worlds);

/// <summary>
/// Multi-world access to Universalis (listings per world, recent sales). Implemented by the real client and by test doubles.
/// A scope is a world name, a data-center name or a region name ("Europe", "North-America", "Japan", "Oceania").
/// </summary>
internal interface IMarketData : IMarket
{
    /// <summary>Cheapest <paramref name="listings"/> listings and latest <paramref name="entries"/> sales over the scope. Items without data are absent.</summary>
    IReadOnlyDictionary<uint, MarketBook> Books(string scope, IReadOnlyCollection<uint> itemIds, int listings = 20, int entries = 20);

    /// <summary>Sales history (up to <paramref name="entries"/> sales within <paramref name="within"/>), no listings.</summary>
    IReadOnlyDictionary<uint, MarketBook> History(string scope, IReadOnlyCollection<uint> itemIds, int entries = 200, TimeSpan? within = null);

    /// <summary>Data centers with their worlds (Universalis lists them; the game sheets do not separate Chaos from Light). Empty when unknown.</summary>
    IReadOnlyList<MarketDataCenter> DataCenters() => [];

    /// <summary>Requests that failed since the start (compare before/after a call to detect a partial answer).</summary>
    int FailedRequests => 0;
}

/// <summary>
/// Read-only client for the public Universalis API (https://docs.universalis.app/).
/// Uses the aggregated endpoint (100 ids per call, values computed over 4 days). Prices are cached 30 minutes.
/// </summary>
internal sealed class UniversalisMarket : IMarketData, IDisposable
{
    private const int BatchSize = 100;
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan TaxLifetime = TimeSpan.FromHours(6);
    private readonly HttpClient http = new() { BaseAddress = new Uri("https://universalis.app/"), Timeout = TimeSpan.FromSeconds(15) };
    private readonly Dictionary<(uint World, uint Item, bool Hq), (DateTime At, MarketPrice? Price)> cache = [];
    private readonly Lock gate = new();
    private readonly Dictionary<uint, (DateTime At, double Rate, string? City)> taxes = [];

    // Multi-world books (listings and sales per scope). Prices stay fresh 20 minutes, history 30.
    private const int MaxConcurrent = 8;
    private const int BooksPerRequest = 50;
    private static readonly TimeSpan MinInterval = TimeSpan.FromMilliseconds(40); // 25 requests per second at most
    private static readonly TimeSpan BookLifetime = TimeSpan.FromMinutes(20);
    private static readonly TimeSpan HistoryLifetime = TimeSpan.FromMinutes(30);
    private readonly SemaphoreSlim concurrency = new(MaxConcurrent);
    private readonly Lock rate = new();
    private DateTime nextSlot = DateTime.MinValue;
    private int consecutiveFailures;
    private DateTime blockedUntil = DateTime.MinValue;
    private int failedRequests;
    private readonly Dictionary<(string Kind, string Scope, uint Item, int A, int B, long Within), (DateTime At, MarketBook? Book)> books = [];

    public int FailedRequests => Volatile.Read(ref failedRequests);

    internal UniversalisMarket()
    {
        http.DefaultRequestHeaders.UserAgent.ParseAdd("GuideFFXIVTerminal/0.7 (plugin Dalamud)");
    }

    public IReadOnlyDictionary<(uint Item, bool Hq), MarketPrice> Prices(IReadOnlyCollection<uint> itemIds, uint worldId)
    {
        var result = new Dictionary<(uint, bool), MarketPrice>();
        var missing = new List<uint>();
        var now = DateTime.UtcNow;
        lock (gate)
        {
            foreach (var id in itemIds.Distinct())
            {
                if (cache.TryGetValue((worldId, id, false), out var nq) && now - nq.At < CacheLifetime &&
                    cache.TryGetValue((worldId, id, true), out var hq) && now - hq.At < CacheLifetime)
                {
                    if (nq.Price is not null) result[(id, false)] = nq.Price;
                    if (hq.Price is not null) result[(id, true)] = hq.Price;
                }
                else
                    missing.Add(id);
            }
        }

        foreach (var batch in missing.Chunk(BatchSize))
        {
            using var document = Get($"api/v2/aggregated/{worldId}/{string.Join(',', batch)}")!;
            var parsed = Parse(document);
            lock (gate)
            {
                foreach (var id in batch)
                {
                    parsed.TryGetValue((id, false), out var nq);
                    parsed.TryGetValue((id, true), out var hq);
                    cache[(worldId, id, false)] = (now, nq);
                    cache[(worldId, id, true)] = (now, hq);
                    if (nq is not null) result[(id, false)] = nq;
                    if (hq is not null) result[(id, true)] = hq;
                }
            }
        }
        return result;
    }

    public (double Rate, string? City) TaxRate(uint worldId)
    {
        lock (gate)
            if (taxes.TryGetValue(worldId, out var known) && DateTime.UtcNow - known.At < TaxLifetime)
                return (known.Rate, known.City);
        try
        {
            using var document = Get($"api/v2/tax-rates?world={worldId}")!;
            var best = document.RootElement.EnumerateObject()
                .Where(city => city.Value.ValueKind == JsonValueKind.Number)
                .Select(city => (Rate: city.Value.GetDouble() / 100, City: (string?)city.Name))
                .DefaultIfEmpty((IMarket.DefaultTax, null)).MinBy(city => city.Rate);
            lock (gate)
                taxes[worldId] = (DateTime.UtcNow, best.Rate, best.City);
            return best;
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
        {
            return (IMarket.DefaultTax, null);
        }
    }

    /// <summary>
    /// GET with at most 8 requests in flight, 25 requests per second and one retry after a 429 (rate limit).
    /// After 3 failures in a row the client pauses 20 s so that a dead service never blocks a command for long.
    /// Returns null for a 404 when <paramref name="allowNotFound"/> is set (unknown item or scope).
    /// </summary>
    private JsonDocument? Get(string path, bool allowNotFound = false)
    {
        if (DateTime.UtcNow < blockedUntil)
            throw new HttpRequestException(Loc.T("Universalis ne répond pas (pause après des échecs répétés)."));
        concurrency.Wait();
        try
        {
            for (var attempt = 0; ; attempt++)
            {
                WaitForSlot();
                using var response = http.GetAsync(path).GetAwaiter().GetResult();
                if (response.StatusCode == System.Net.HttpStatusCode.TooManyRequests && attempt == 0)
                {
                    var pause = response.Headers.RetryAfter?.Delta is { } asked ? TimeSpan.FromSeconds(Math.Clamp(asked.TotalSeconds, 1, 5)) : TimeSpan.FromSeconds(2);
                    Thread.Sleep(pause);
                    continue;
                }
                if (allowNotFound && response.StatusCode == System.Net.HttpStatusCode.NotFound)
                    return null;
                response.EnsureSuccessStatusCode();
                using var stream = response.Content.ReadAsStream();
                var document = JsonDocument.Parse(stream);
                Interlocked.Exchange(ref consecutiveFailures, 0);
                return document;
            }
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
        {
            Interlocked.Increment(ref failedRequests);
            if (Interlocked.Increment(ref consecutiveFailures) >= 3)
                blockedUntil = DateTime.UtcNow.AddSeconds(20);
            throw;
        }
        finally
        {
            concurrency.Release();
        }
    }

    private void WaitForSlot()
    {
        TimeSpan wait;
        lock (rate)
        {
            var now = DateTime.UtcNow;
            var at = nextSlot > now ? nextSlot : now;
            nextSlot = at + MinInterval;
            wait = at - now;
        }
        if (wait > TimeSpan.Zero)
            Thread.Sleep(wait);
    }

    private (DateTime At, MarketDataCenter[] Centers)? centers;

    /// <summary>Data centers and worlds, cached 24 hours. An outage gives an empty list (the caller falls back on the game sheets).</summary>
    public IReadOnlyList<MarketDataCenter> DataCenters()
    {
        lock (gate)
            if (centers is { } known && DateTime.UtcNow - known.At < TimeSpan.FromHours(24))
                return known.Centers;
        try
        {
            using var document = Get("api/v2/data-centers")!;
            var parsed = document.RootElement.EnumerateArray()
                .Select(entry => new MarketDataCenter(Text(entry, "name") ?? "", Text(entry, "region") ?? "",
                    entry.TryGetProperty("worlds", out var worlds) && worlds.ValueKind == JsonValueKind.Array
                        ? worlds.EnumerateArray().Where(world => world.ValueKind == JsonValueKind.Number).Select(world => world.GetUInt32()).ToArray() : []))
                .Where(center => center.Name.Length > 0).ToArray();
            lock (gate)
                centers = (DateTime.UtcNow, parsed);
            return parsed;
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
        {
            return [];
        }
    }

    public IReadOnlyDictionary<uint, MarketBook> Books(string scope, IReadOnlyCollection<uint> itemIds, int listings = 20, int entries = 20) =>
        FetchBooks("book", scope, itemIds, listings, entries, TimeSpan.Zero, BookLifetime);

    public IReadOnlyDictionary<uint, MarketBook> History(string scope, IReadOnlyCollection<uint> itemIds, int entries = 200, TimeSpan? within = null) =>
        FetchBooks("history", scope, itemIds, 0, entries, within ?? TimeSpan.FromDays(14), HistoryLifetime);

    private const string BookFields = "itemID,worldID,worldName,lastUploadTime,listings.pricePerUnit,listings.quantity,listings.hq,listings.worldID,listings.worldName,listings.retainerName,listings.tax,listings.lastReviewTime," +
        "recentHistory.pricePerUnit,recentHistory.quantity,recentHistory.hq,recentHistory.worldName,recentHistory.timestamp,worldUploadTimes,regularSaleVelocity,nqSaleVelocity,hqSaleVelocity,unitsForSale";
    private const string HistoryFields = "itemID,worldID,worldName,lastUploadTime,entries.pricePerUnit,entries.quantity,entries.hq,entries.worldName,entries.timestamp,regularSaleVelocity,nqSaleVelocity,hqSaleVelocity";

    private IReadOnlyDictionary<uint, MarketBook> FetchBooks(string kind, string scope, IReadOnlyCollection<uint> itemIds, int listings, int entries, TimeSpan within, TimeSpan lifetime)
    {
        var result = new Dictionary<uint, MarketBook>();
        var missing = new List<uint>();
        var now = DateTime.UtcNow;
        var seconds = (long)within.TotalSeconds;
        lock (gate)
            foreach (var id in itemIds.Distinct())
                if (books.TryGetValue((kind, scope, id, listings, entries, seconds), out var known) && now - known.At < lifetime)
                {
                    if (known.Book is not null)
                        result[id] = known.Book;
                }
                else
                    missing.Add(id);

        var errors = new System.Collections.Concurrent.ConcurrentQueue<Exception>();
        Parallel.ForEach(missing.Chunk(BooksPerRequest), new ParallelOptions { MaxDegreeOfParallelism = MaxConcurrent }, batch =>
        {
            var ids = string.Join(',', batch);
            var path = kind == "history"
                ? $"api/v2/history/{Uri.EscapeDataString(scope)}/{ids}?entriesToReturn={entries}&entriesWithin={seconds}&fields={Fields(HistoryFields, batch.Length > 1)}"
                : $"api/v2/{Uri.EscapeDataString(scope)}/{ids}?listings={listings}&entries={entries}&fields={Fields(BookFields, batch.Length > 1)}";
            try
            {
                using var document = Get(path, allowNotFound: true);
                var parsed = document is null ? [] : ParseBooks(document, scope);
                lock (gate)
                    foreach (var id in batch)
                    {
                        parsed.TryGetValue(id, out var book);
                        books[(kind, scope, id, listings, entries, seconds)] = (now, book);
                        if (book is not null)
                            result[id] = book;
                    }
            }
            catch (Exception error) when (error is HttpRequestException or TaskCanceledException or JsonException)
            {
                errors.Enqueue(error);
            }
        });
        if (errors.TryPeek(out var first) && result.Count == 0 && missing.Count > 0)
            throw first;
        return result;
    }

    /// <summary>Field filter of the API: a multi-item answer nests everything under "items.".</summary>
    private static string Fields(string fields, bool multiple) =>
        multiple ? string.Join(',', fields.Split(',').Select(field => "items." + field)) + ",itemIDs" : fields;

    /// <summary>Parses the listings/history answer: one item at the root, or several under "items".</summary>
    internal static Dictionary<uint, MarketBook> ParseBooks(JsonDocument document, string scope)
    {
        var books = new Dictionary<uint, MarketBook>();
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            return books;
        if (root.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Object)
        {
            foreach (var entry in items.EnumerateObject())
                if (ParseBook(entry.Value, scope) is { } book)
                    books[book.ItemId] = book;
        }
        else if (ParseBook(root, scope) is { } single)
            books[single.ItemId] = single;
        return books;
    }

    private static MarketBook? ParseBook(JsonElement item, string scope)
    {
        if (item.ValueKind != JsonValueKind.Object || !item.TryGetProperty("itemID", out var idElement) || !idElement.TryGetUInt32(out var id))
            return null;
        // A single-world answer names the world once, at item level.
        var itemWorld = Text(item, "worldName") ?? "";
        var itemWorldId = (uint)(Number(item, "worldID") ?? 0);
        var listings = new List<MarketListing>();
        if (item.TryGetProperty("listings", out var listingArray) && listingArray.ValueKind == JsonValueKind.Array)
            foreach (var listing in listingArray.EnumerateArray())
            {
                if (Number(listing, "pricePerUnit") is not { } price)
                    continue;
                listings.Add(new MarketListing((uint)(Number(listing, "worldID") ?? itemWorldId), Text(listing, "worldName") ?? itemWorld, price,
                    (int)(Number(listing, "quantity") ?? 1), Flag(listing, "hq"), Text(listing, "retainerName"), Number(listing, "tax"),
                    Number(listing, "lastReviewTime") is { } review ? DateTimeOffset.FromUnixTimeSeconds((long)review) : null));
            }
        var sales = new List<MarketSale>();
        foreach (var name in new[] { "recentHistory", "entries" })
            if (item.TryGetProperty(name, out var saleArray) && saleArray.ValueKind == JsonValueKind.Array)
                foreach (var sale in saleArray.EnumerateArray())
                    if (Number(sale, "pricePerUnit") is { } price && Number(sale, "timestamp") is { } stamp)
                        sales.Add(new MarketSale(Text(sale, "worldName") ?? itemWorld, price, (int)(Number(sale, "quantity") ?? 1), Flag(sale, "hq"),
                            DateTimeOffset.FromUnixTimeSeconds((long)stamp)));
        var uploads = new Dictionary<uint, DateTimeOffset>();
        if (item.TryGetProperty("worldUploadTimes", out var times))
        {
            if (times.ValueKind == JsonValueKind.Object)
                foreach (var entry in times.EnumerateObject())
                {
                    if (uint.TryParse(entry.Name, out var world) && entry.Value.ValueKind == JsonValueKind.Number && entry.Value.TryGetInt64(out var ms))
                        uploads[world] = DateTimeOffset.FromUnixTimeMilliseconds(ms);
                }
            else if (times.ValueKind == JsonValueKind.Array)
                foreach (var entry in times.EnumerateArray())
                    if (Number(entry, "worldId") is { } world && Number(entry, "timestamp") is { } ms)
                        uploads[(uint)world] = DateTimeOffset.FromUnixTimeMilliseconds((long)ms);
        }
        DateTimeOffset? last = Number(item, "lastUploadTime") is { } upload ? DateTimeOffset.FromUnixTimeMilliseconds((long)upload) : null;
        return new MarketBook(id, scope, listings.OrderBy(listing => listing.Unit).ToArray(), sales.OrderByDescending(sale => sale.At).ToArray(), uploads, last,
            Number(item, "regularSaleVelocity") ?? 0, Number(item, "nqSaleVelocity") ?? 0, Number(item, "hqSaleVelocity") ?? 0, (int)(Number(item, "unitsForSale") ?? 0));
    }

    private static double? Number(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out var number) ? number : null;

    private static string? Text(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool Flag(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    internal static Dictionary<(uint, bool), MarketPrice> Parse(JsonDocument document)
    {
        var prices = new Dictionary<(uint, bool), MarketPrice>();
        if (!document.RootElement.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
            return prices;
        foreach (var entry in results.EnumerateArray())
        {
            if (!entry.TryGetProperty("itemId", out var idElement) || !idElement.TryGetUInt32(out var id))
                continue;
            DateTimeOffset? updated = null;
            if (entry.TryGetProperty("worldUploadTimes", out var uploads) && uploads.ValueKind == JsonValueKind.Array)
                foreach (var upload in uploads.EnumerateArray())
                    if (upload.TryGetProperty("timestamp", out var stamp) && stamp.TryGetInt64(out var ms))
                    {
                        var time = DateTimeOffset.FromUnixTimeMilliseconds(ms);
                        if (updated is null || time > updated)
                            updated = time;
                    }
            foreach (var (key, hq) in new[] { ("nq", false), ("hq", true) })
            {
                if (!entry.TryGetProperty(key, out var quality) || quality.ValueKind != JsonValueKind.Object)
                    continue;
                var price = new MarketPrice(id, hq,
                    Number(quality, "minListing", "world", "price"),
                    Number(quality, "averageSalePrice", "world", "price"),
                    Number(quality, "recentPurchase", "world", "price"),
                    Number(quality, "dailySaleVelocity", "world", "quantity") ?? 0,
                    Number(quality, "minListing", "dc", "price"),
                    Number(quality, "averageSalePrice", "dc", "price"),
                    Number(quality, "dailySaleVelocity", "dc", "quantity") ?? 0,
                    updated)
                {
                    RegionListing = Number(quality, "minListing", "region", "price"),
                    RegionListingWorld = Number(quality, "minListing", "region", "worldId") is { } regionWorld ? (uint)regionWorld : null,
                    DcListingWorld = Number(quality, "minListing", "dc", "worldId") is { } dcWorld ? (uint)dcWorld : null,
                    RegionAverage = Number(quality, "averageSalePrice", "region", "price"),
                    RegionVelocity = Number(quality, "dailySaleVelocity", "region", "quantity") ?? 0,
                };
                if (price.WorldListing is not null || price.WorldAverage is not null || price.DcListing is not null ||
                    price.DcAverage is not null || price.WorldRecent is not null)
                    prices[(id, hq)] = price;
            }
        }
        return prices;
    }

    private static double? Number(JsonElement element, params string[] path)
    {
        foreach (var step in path)
            if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(step, out element))
                return null;
        return element.ValueKind == JsonValueKind.Number && element.TryGetDouble(out var value) && value > 0 ? value : null;
    }

    public void Dispose() => http.Dispose();
}

internal static class Gil
{
    private static readonly CultureInfo French = CultureInfo.GetCultureInfo("fr-FR");
    private static readonly CultureInfo English = CultureInfo.GetCultureInfo("en-US");
    private static readonly CultureInfo German = CultureInfo.GetCultureInfo("de-DE");
    private static readonly CultureInfo Japanese = CultureInfo.GetCultureInfo("ja-JP");

    /// <summary>Number conventions (grouping, decimal mark) of the language of the answer.</summary>
    internal static CultureInfo Culture => Loc.Lang switch { "en" => English, "de" => German, "ja" => Japanese, _ => French };

    internal static string Format(double amount) => Loc.F("{0} gils", Math.Round(amount).ToString("#,0", Culture));
    internal static string Rate(double value) => value.ToString("0.#", Culture);
    /// <summary>A plain number in the conventions of the answer language ("1 234 567" in French), for amounts that are not gil.</summary>
    internal static string Number(double amount) => Math.Round(amount).ToString("#,0", Culture);
}
