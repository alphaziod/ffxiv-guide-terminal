// Pure market maths shared by the economy commands (prix, liquidite, arbitrage, investissement).
// Nothing here touches the network or game memory, so every rule is covered by offline tests.

using System.Globalization;

namespace GuideFFXIVTerminal;

/// <summary>Statistics of the completed sales of one item over a window.</summary>
/// <param name="Sales">Number of sales (a sale = one buyer purchase, whatever its quantity).</param>
/// <param name="WindowDays">Length of the window actually covered (shorter than asked when the history was cut by its size cap).</param>
/// <param name="ActiveDays">Distinct calendar days (UTC) with at least one sale.</param>
/// <param name="Dispersion">(P75 − P25) / median of the sale prices: 0 = identical prices.</param>
/// <param name="RecentMedian">Median of the last 48 hours of sales, or null with fewer than 2 sales.</param>
/// <param name="Stability">|recent median − median| / median, or null when there is no recent median.</param>
internal sealed record SalesStats(int Sales, int Units, double WindowDays, double SalesPerDay, double UnitsPerDay, int ActiveDays, DateTimeOffset? Last,
    double Min, double P25, double Median, double P75, double Max, double Dispersion, double? RecentMedian, double? Stability)
{
    internal static readonly SalesStats Empty = new(0, 0, 0, 0, 0, 0, null, 0, 0, 0, 0, 0, 0, null, null);
}

internal static class MarketAnalysis
{
    /// <summary>A price is only trusted with at least this many sales over 7 days…</summary>
    internal const int MinSalesPerWeek = 5;

    /// <summary>…spread over at least this many distinct days…</summary>
    internal const int MinActiveDays = 3;

    /// <summary>…and with a sale in the last 48 hours.</summary>
    internal static readonly TimeSpan MaxSilence = TimeSpan.FromHours(48);

    /// <summary>Data older than this is rejected; older than <see cref="FreshLimit"/> it is flagged as a risk.</summary>
    internal static readonly TimeSpan StaleLimit = TimeSpan.FromHours(24);
    internal static readonly TimeSpan FreshLimit = TimeSpan.FromHours(6);

    private static readonly CultureInfo French = CultureInfo.GetCultureInfo("fr-FR");

    internal static double Percentile(IReadOnlyList<double> sorted, double fraction)
    {
        if (sorted.Count == 0)
            return 0;
        var position = fraction * (sorted.Count - 1);
        var low = (int)Math.Floor(position);
        var high = (int)Math.Ceiling(position);
        return sorted[low] + (sorted[high] - sorted[low]) * (position - low);
    }

    internal static double Median(IEnumerable<double> values)
    {
        var sorted = values.OrderBy(value => value).ToArray();
        return Percentile(sorted, 0.5);
    }

    /// <summary>
    /// Sale statistics over <paramref name="window"/>. <paramref name="entryCap"/> is the number of entries asked from
    /// Universalis: when the answer is full, the window really covered starts at the oldest sale returned.
    /// </summary>
    internal static SalesStats Analyze(IEnumerable<MarketSale> sales, bool? hq, DateTimeOffset now, TimeSpan window, int entryCap = 0)
    {
        var all = sales.Where(sale => hq is null || sale.Hq == hq).ToArray();
        var from = now - window;
        var windowDays = window.TotalDays;
        if (entryCap > 0 && all.Length >= entryCap && all.Min(sale => sale.At) > from)
            windowDays = Math.Max(1.0 / 24, (now - all.Min(sale => sale.At)).TotalDays);
        var inside = all.Where(sale => sale.At >= from && sale.At <= now.AddMinutes(5)).ToArray();
        if (inside.Length == 0)
            return SalesStats.Empty with { WindowDays = windowDays };
        var prices = inside.Select(sale => sale.Unit).OrderBy(price => price).ToArray();
        var median = Percentile(prices, 0.5);
        var p25 = Percentile(prices, 0.25);
        var p75 = Percentile(prices, 0.75);
        var recent = inside.Where(sale => sale.At >= now - TimeSpan.FromHours(48)).Select(sale => sale.Unit).ToArray();
        double? recentMedian = recent.Length >= 2 ? Median(recent) : null;
        var units = inside.Sum(sale => sale.Quantity);
        return new SalesStats(inside.Length, units, windowDays, inside.Length / windowDays, units / windowDays,
            inside.Select(sale => sale.At.UtcDateTime.Date).Distinct().Count(), inside.Max(sale => sale.At),
            prices[0], p25, median, p75, prices[^1], median > 0 ? (p75 - p25) / median : 0,
            recentMedian, recentMedian is { } r && median > 0 ? Math.Abs(r - median) / median : null);
    }

    /// <summary>Why the sales are not regular enough to trust a price (null when they are).</summary>
    internal static string? Irregular(SalesStats stats, DateTimeOffset now)
    {
        if (stats.Sales == 0)
            return "aucune vente récente";
        // Sales are counted over 7 days, scaled when the window covered less.
        var needed = Math.Max(2, (int)Math.Ceiling(MinSalesPerWeek * Math.Min(1, stats.WindowDays / 7)));
        if (stats.Sales < needed)
            return $"ventes trop rares ({stats.Sales} vente(s) sur {Days(stats.WindowDays)}, au moins {needed} demandées)";
        if (stats.ActiveDays < MinActiveDays && stats.WindowDays >= 3)
            return $"ventes concentrées sur {stats.ActiveDays} jour(s) seulement";
        if (stats.Last is { } last && now - last > MaxSilence)
            return $"aucune vente depuis {Age(now - last)}";
        return null;
    }

    internal static string Days(double days) => days >= 1.5 ? $"{Math.Round(days):0} j" : $"{Math.Round(days * 24):0} h";

    internal static string Age(TimeSpan span) =>
        span.TotalMinutes < 60 ? $"{Math.Max(1, (int)span.TotalMinutes)} min"
        : span.TotalHours < 48 ? $"{(int)span.TotalHours} h"
        : $"{(int)span.TotalDays} j";

    /// <summary>"il y a 3 h", or "date inconnue".</summary>
    internal static string Ago(DateTimeOffset? instant, DateTimeOffset now) =>
        instant is { } when ? $"il y a {Age(now - when < TimeSpan.Zero ? TimeSpan.Zero : now - when)}" : "date inconnue";

    /// <summary>Age of the data of a world: its last upload, or the item's last upload when the world is not listed.</summary>
    internal static DateTimeOffset? Upload(MarketBook book, uint worldId) =>
        book.WorldUploads.TryGetValue(worldId, out var at) ? at : book.WorldUploads.Count == 0 ? book.LastUpload : null;

    internal static string Rate(double value) => value.ToString(value < 10 ? "0.##" : "0.#", French);

    internal static string Percent(double value) => $"{Math.Round(value * 100):0} %";
}

/// <summary>One buy-elsewhere / resell-at-home opportunity, with every figure that led to it.</summary>
/// <param name="Revenue">Net revenue of the resale (after the sale tax).</param>
/// <param name="BuyTax">Tax paid on the purchase (gil), counted on top of the displayed price (cautious).</param>
internal sealed record Opportunity(uint ItemId, bool Hq, uint BuyWorldId, string BuyWorld, int Units, double AverageBuyUnit, double Cost, double BuyTax,
    double SellReference, double Revenue, double Profit, double Margin, double UnitsPerDay, double DaysToSell, string Risk, IReadOnlyList<string> RiskNotes,
    SalesStats Stats, DateTimeOffset? HomeUpload, DateTimeOffset? BuyUpload, int QueueAhead);

/// <summary>Result of evaluating one candidate: an opportunity, or the reason it was rejected.</summary>
internal sealed record Evaluation(Opportunity? Result, string? Rejection);

/// <param name="SellTax">Retainer-city tax rate applied to the resale (0.05 = 5 %).</param>
/// <param name="MinMargin">Minimum net profit / cost (0.15 = 15 %).</param>
/// <param name="Budget">Gil available for this item (0 or less = no limit besides the sales rate).</param>
/// <param name="TargetDays">The quantity bought is what the home world sells in about this many days.</param>
internal sealed record ArbitrageSettings(uint HomeWorldId, double SellTax, double MinMargin, double Budget, DateTimeOffset Now, double TargetDays = 3);

internal static class ArbitrageEngine
{
    /// <summary>Entries asked for the home world's sales (the window covered is derived from the answer).</summary>
    internal const int HomeEntries = 100;

    private const int MaxUnits = 999;

    /// <summary>
    /// Decides whether buying <paramref name="item"/> on another world and reselling it at home is worth it.
    /// Never trusts a price alone: the home world must show regular recent sales
    /// (see <see cref="MarketAnalysis.Irregular"/>) and fresh enough data.
    /// </summary>
    /// <param name="home">Listings and sales of the home world.</param>
    /// <param name="buy">Listings of the other worlds (data center and/or region), already limited to accessible worlds.</param>
    /// <param name="buyUploads">Last upload per world id for those listings (a world absent from it has unknown freshness).</param>
    internal static Evaluation Evaluate(uint itemId, bool hq, MarketBook home, IReadOnlyList<MarketListing> buy,
        IReadOnlyDictionary<uint, DateTimeOffset> buyUploads, ArbitrageSettings settings)
    {
        var now = settings.Now;
        var stats = MarketAnalysis.Analyze(home.Sales, hq, now, TimeSpan.FromDays(7), HomeEntries);
        if (MarketAnalysis.Irregular(stats, now) is { } irregular)
            return new Evaluation(null, irregular);

        var homeUpload = MarketAnalysis.Upload(home, settings.HomeWorldId);
        if (homeUpload is { } uploaded && now - uploaded > MarketAnalysis.StaleLimit)
            return new Evaluation(null, $"données du monde d’origine trop anciennes ({MarketAnalysis.Ago(uploaded, now)})");

        var homeListings = home.Listings.Where(listing => listing.Hq == hq && (listing.WorldId == settings.HomeWorldId || listing.WorldId == 0)).ToArray();
        // Realistic resale price: the cheapest current listing, never above what the item really sold for.
        var reference = homeListings.Length > 0 ? Math.Min(stats.Median, homeListings.Min(listing => listing.Unit)) : stats.Median;
        if (reference <= 0)
            return new Evaluation(null, "aucun prix de revente exploitable");
        var netUnit = reference * (1 - settings.SellTax);

        var offers = buy.Where(listing => listing.Hq == hq && listing.WorldId != settings.HomeWorldId).ToArray();
        if (offers.Length == 0)
            return new Evaluation(null, "aucune annonce sur les autres mondes");

        var maxUnits = (int)Math.Clamp(Math.Ceiling(stats.UnitsPerDay * settings.TargetDays), 1, MaxUnits);
        Opportunity? best = null;
        var tooOld = false;
        foreach (var world in offers.GroupBy(listing => listing.WorldId))
        {
            DateTimeOffset? buyUpload = buyUploads.TryGetValue(world.Key, out var at) ? at : null;
            if (buyUpload is { } seen && now - seen > MarketAnalysis.StaleLimit)
            {
                tooOld = true;
                continue;
            }
            var units = 0;
            double cost = 0, tax = 0;
            foreach (var listing in world.OrderBy(listing => listing.Unit))
            {
                if (units >= maxUnits)
                    break;
                // The tax is a separate field of the listing (not in the unit price): counted as extra cost, estimated at 5 % when absent.
                var unitTax = listing.Tax is { } known ? known / Math.Max(1, listing.Quantity) : listing.Unit * IMarket.DefaultTax;
                var unitCost = listing.Unit + unitTax;
                if ((netUnit - unitCost) / unitCost < settings.MinMargin)
                    break;
                var take = Math.Min(listing.Quantity, maxUnits - units);
                if (settings.Budget > 0 && cost + take * unitCost > settings.Budget)
                    take = (int)Math.Floor((settings.Budget - cost) / unitCost);
                if (take <= 0)
                    break;
                units += take;
                cost += take * unitCost;
                tax += take * unitTax;
            }
            if (units == 0)
                continue;
            var profit = units * netUnit - cost;
            if (best is null || profit > best.Profit)
                best = Build(itemId, hq, world.Key, world.First().World, units, cost, tax, reference, netUnit, profit, stats, homeUpload, buyUpload, homeListings, settings);
        }
        if (best is null)
            return new Evaluation(null, tooOld ? "données d’achat trop anciennes" : "aucune annonce moins chère avec une marge suffisante");
        return new Evaluation(best, null);
    }

    private static Opportunity Build(uint itemId, bool hq, uint worldId, string world, int units, double cost, double tax, double reference, double netUnit,
        double profit, SalesStats stats, DateTimeOffset? homeUpload, DateTimeOffset? buyUpload, MarketListing[] homeListings, ArbitrageSettings settings)
    {
        var queue = homeListings.Where(listing => listing.Unit <= reference).Sum(listing => listing.Quantity);
        var perDay = Math.Max(stats.UnitsPerDay, 0.01);
        var days = (queue + units) / perDay;
        var margin = profit / cost;
        var notes = new List<string>();
        var points = 0;
        if (stats.Dispersion > 0.8) { points += 2; notes.Add($"prix de vente très dispersés ({MarketAnalysis.Percent(stats.Dispersion)})"); }
        else if (stats.Dispersion > 0.4) { points += 1; notes.Add($"prix de vente assez dispersés ({MarketAnalysis.Percent(stats.Dispersion)})"); }
        if (stats.Stability is > 0.25) { points += 1; notes.Add($"prix des 48 dernières heures éloigné de la médiane ({MarketAnalysis.Percent(stats.Stability.Value)})"); }
        if (homeUpload is { } uploaded && settings.Now - uploaded > MarketAnalysis.FreshLimit) { points += 1; notes.Add($"données du monde d’origine anciennes ({MarketAnalysis.Ago(uploaded, settings.Now)})"); }
        if (days > 7) { points += 2; notes.Add($"revente lente (≈ {MarketAnalysis.Days(days)} avec {queue} unité(s) devant toi)"); }
        else if (days > 3) { points += 1; notes.Add($"revente en plusieurs jours (≈ {MarketAnalysis.Days(days)})"); }
        if (margin > 1.5) { points += 1; notes.Add($"marge très élevée ({MarketAnalysis.Percent(margin)}) : à vérifier en jeu avant d’acheter"); }
        if (buyUpload is { } bought && settings.Now - bought > MarketAnalysis.FreshLimit) { points += 1; notes.Add($"annonces d’achat anciennes ({MarketAnalysis.Ago(bought, settings.Now)}) : le prix a pu changer"); }
        else if (buyUpload is null) { points += 1; notes.Add("fraîcheur des annonces d’achat inconnue"); }
        var risk = points >= 4 ? "élevé" : points >= 2 ? "moyen" : "faible";
        return new Opportunity(itemId, hq, worldId, world, units, cost / units, cost, tax, reference, units * netUnit, profit, margin, stats.UnitsPerDay, days, risk,
            notes, stats, homeUpload, buyUpload, queue);
    }
}
