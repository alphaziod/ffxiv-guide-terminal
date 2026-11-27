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
    /// <summary>Realistic sale price on the world: the lowest listing, capped near the recent average sale.</summary>
    internal double? SellPrice => (WorldListing, WorldAverage ?? DcAverage) switch
    {
        ({ } listing, { } average) => Math.Min(listing, average * 1.15),
        ({ } listing, null) => WorldRecent is { } recent ? Math.Min(listing, recent * 1.15) : listing,
        (null, { } average) => average,
        _ => WorldRecent,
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

/// <summary>
/// Read-only client for the public Universalis API (https://docs.universalis.app/).
/// Uses the aggregated endpoint (100 ids per call, values computed over 4 days). Prices are cached 30 minutes.
/// </summary>
internal sealed class UniversalisMarket : IMarket, IDisposable
{
    private const int BatchSize = 100;
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan TaxLifetime = TimeSpan.FromHours(6);
    private readonly HttpClient http = new() { BaseAddress = new Uri("https://universalis.app/"), Timeout = TimeSpan.FromSeconds(20) };
    private readonly Dictionary<(uint World, uint Item, bool Hq), (DateTime At, MarketPrice? Price)> cache = [];
    private readonly Lock gate = new();
    private readonly Dictionary<uint, (DateTime At, double Rate, string? City)> taxes = [];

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
            using var document = Get($"api/v2/aggregated/{worldId}/{string.Join(',', batch)}");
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
            using var document = Get($"api/v2/tax-rates?world={worldId}");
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

    /// <summary>GET with one retry after a short pause when Universalis answers 429 (rate limit).</summary>
    private JsonDocument Get(string path)
    {
        for (var attempt = 0; ; attempt++)
        {
            using var response = http.GetAsync(path).GetAwaiter().GetResult();
            if (response.StatusCode == System.Net.HttpStatusCode.TooManyRequests && attempt == 0)
            {
                Thread.Sleep(TimeSpan.FromSeconds(2));
                continue;
            }
            response.EnsureSuccessStatusCode();
            using var stream = response.Content.ReadAsStream();
            return JsonDocument.Parse(stream);
        }
    }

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
                    updated);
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
    internal static string Format(double amount) => $"{Math.Round(amount).ToString("#,0", French)} gils";
    internal static string Rate(double value) => value.ToString("0.#", French);
    /// <summary>A plain French number ("1 234 567"), for amounts that are not gil.</summary>
    internal static string Number(double amount) => Math.Round(amount).ToString("#,0", French);
}
