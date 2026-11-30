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

    /// <summary>Rejection kinds shared by the scan and the engine (French: they are keys, translated when shown).</summary>
    internal const string IrregularKind = "ventes irrégulières ou absentes sur ton monde";
    internal const string StaleKind = "données trop anciennes";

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
            return Loc.T("aucune vente récente");
        // Sales are counted over 7 days, scaled when the window covered less.
        var needed = Math.Max(2, (int)Math.Ceiling(MinSalesPerWeek * Math.Min(1, stats.WindowDays / 7)));
        if (stats.Sales < needed)
            return Loc.F("ventes trop rares ({0} vente(s) sur {1}, au moins {2} demandées)", stats.Sales, Days(stats.WindowDays), needed);
        if (stats.ActiveDays < MinActiveDays && stats.WindowDays >= 3)
            return Loc.F("ventes concentrées sur {0} jour(s) seulement", stats.ActiveDays);
        if (stats.Last is { } last && now - last > MaxSilence)
            return Loc.F("aucune vente depuis {0}", Age(now - last));
        return null;
    }

    internal static string Days(double days) => days >= 1.5 ? Loc.F("{0:0} j", Math.Round(days)) : Loc.F("{0:0} h", Math.Round(days * 24));

    internal static string Age(TimeSpan span) =>
        span.TotalMinutes < 60 ? Loc.F("{0} min", Math.Max(1, (int)span.TotalMinutes))
        : span.TotalHours < 48 ? Loc.F("{0} h", (int)span.TotalHours)
        : Loc.F("{0} j", (int)span.TotalDays);

    /// <summary>"il y a 3 h", or "date inconnue".</summary>
    internal static string Ago(DateTimeOffset? instant, DateTimeOffset now) =>
        instant is { } when ? Loc.F("il y a {0}", Age(now - when < TimeSpan.Zero ? TimeSpan.Zero : now - when)) : Loc.T("date inconnue");

    /// <summary>Age of the data of a world: its last upload, or the item's last upload when the world is not listed.</summary>
    internal static DateTimeOffset? Upload(MarketBook book, uint worldId) =>
        book.WorldUploads.TryGetValue(worldId, out var at) ? at : book.WorldUploads.Count == 0 ? book.LastUpload : null;

    internal static string Rate(double value) => value.ToString(value < 10 ? "0.##" : "0.#", Gil.Culture);

    internal static string Percent(double value) => Loc.F("{0:0} %", Math.Round(value * 100));
}

/// <summary>One buy-elsewhere / resell-at-home opportunity, with every figure that led to it.</summary>
/// <param name="Revenue">Net revenue of the resale (after the sale tax).</param>
/// <param name="BuyTax">Tax paid on the purchase (gil), counted on top of the displayed price (cautious).</param>
internal sealed record Opportunity(uint ItemId, bool Hq, uint BuyWorldId, string BuyWorld, int Units, double AverageBuyUnit, double Cost, double BuyTax,
    double SellReference, double Revenue, double Profit, double Margin, double UnitsPerDay, double DaysToSell, string Risk, IReadOnlyList<string> RiskNotes,
    SalesStats Stats, DateTimeOffset? HomeUpload, DateTimeOffset? BuyUpload, int QueueAhead);

/// <summary>Result of evaluating one candidate: an opportunity, or the reason it was rejected.</summary>
/// <param name="Kind">The rejection grouped for the summary, always in French (a key: translated when shown).</param>
internal sealed record Evaluation(Opportunity? Result, string? Rejection, string? Kind = null);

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

    /// <summary>Share of the daily sales a single seller can realistically capture on the home world.</summary>
    internal const double MarketShare = 0.3;
    private const double QueueDiscountPerDay = 0.02;
    private const double MaxQueueDiscount = 0.25;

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
            return new Evaluation(null, irregular, MarketAnalysis.IrregularKind);

        var homeUpload = MarketAnalysis.Upload(home, settings.HomeWorldId);
        if (homeUpload is { } uploaded && now - uploaded > MarketAnalysis.StaleLimit)
            return new Evaluation(null, Loc.F("données du monde d’origine trop anciennes ({0})", MarketAnalysis.Ago(uploaded, now)), MarketAnalysis.StaleKind);

        var homeListings = home.Listings.Where(listing => listing.Hq == hq && (listing.WorldId == settings.HomeWorldId || listing.WorldId == 0)).ToArray();
        // Realistic resale price: the cheapest current listing, never above what the item really sold for.
        var reference = homeListings.Length > 0 ? Math.Min(stats.Median, homeListings.Min(listing => listing.Unit)) : stats.Median;
        if (reference <= 0)
            return new Evaluation(null, Loc.T("aucun prix de revente exploitable"), "aucun prix de revente exploitable");
        // Listings already cheaper than the resale price sell first: the longer that queue, the lower the price we must accept.
        var queueAhead = homeListings.Where(listing => listing.Unit <= reference).Sum(listing => listing.Quantity);
        var waitDays = queueAhead / Math.Max(stats.UnitsPerDay * MarketShare, 0.01);
        var queueDiscount = Math.Clamp((waitDays - settings.TargetDays) * QueueDiscountPerDay, 0, MaxQueueDiscount);
        reference *= 1 - queueDiscount;
        var netUnit = reference * (1 - settings.SellTax);

        var offers = buy.Where(listing => listing.Hq == hq && listing.WorldId != settings.HomeWorldId).ToArray();
        if (offers.Length == 0)
            return new Evaluation(null, Loc.T("aucune annonce sur les autres mondes"), "aucune annonce sur les autres mondes");

        // We never capture all the sales: plan for a realistic share of the daily volume.
        var maxUnits = (int)Math.Clamp(Math.Floor(stats.UnitsPerDay * MarketShare * settings.TargetDays), 1, MaxUnits);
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
            var (units, cost, tax) = BestWholeLots(world, netUnit, maxUnits, settings);
            if (units == 0)
                continue;
            var profit = units * netUnit - cost;
            if (best is null || profit > best.Profit)
                best = Build(itemId, hq, world.Key, world.First().World, units, cost, tax, reference, netUnit, profit, stats, homeUpload, buyUpload, homeListings, settings);
        }
        if (best is null)
            return tooOld ? new Evaluation(null, Loc.T("données d’achat trop anciennes"), MarketAnalysis.StaleKind)
                : new Evaluation(null, Loc.T("aucune annonce moins chère avec une marge suffisante"), "aucune annonce moins chère avec une marge suffisante");
        return new Evaluation(best, null);
    }

    /// <summary>
    /// The most profitable set of WHOLE listings of one world (the game sells a listing entire, never part of it), within the unit
    /// cap and the budget. Exact 0/1 knapsack on the unit count (at most 999): for each total, the cheapest set reaching it, then the
    /// total with the best profit that fits the budget. Only listings that keep the minimum margin are candidates.
    /// </summary>
    internal static (int Units, double Cost, double Tax) BestWholeLots(IEnumerable<MarketListing> listings, double netUnit, int maxUnits, ArbitrageSettings settings)
    {
        var lots = new List<(int Quantity, double Cost, double Tax)>();
        foreach (var listing in listings.OrderBy(listing => listing.Unit))
        {
            if (listing.Quantity <= 0 || listing.Quantity > maxUnits)
                continue;
            // The tax is a separate field of the listing (not in the unit price): counted as extra cost, estimated at 5 % when absent.
            var unitTax = listing.Tax is { } known ? known / Math.Max(1, listing.Quantity) : listing.Unit * IMarket.DefaultTax;
            var unitCost = listing.Unit + unitTax;
            if ((netUnit - unitCost) / unitCost < settings.MinMargin)
                continue;
            var lotCost = listing.Quantity * unitCost;
            if (settings.Budget > 0 && lotCost > settings.Budget)
                continue;
            lots.Add((listing.Quantity, lotCost, listing.Quantity * unitTax));
            if (lots.Count == 40)   // the cheapest 40 are plenty; keeps the search tiny
                break;
        }
        if (lots.Count == 0)
            return (0, 0, 0);

        var cheapest = new double[maxUnits + 1];
        var taxOf = new double[maxUnits + 1];
        Array.Fill(cheapest, double.PositiveInfinity);
        cheapest[0] = 0;
        foreach (var lot in lots)
            for (var total = maxUnits; total >= lot.Quantity; total--)
            {
                var candidate = cheapest[total - lot.Quantity] + lot.Cost;
                if (candidate < cheapest[total])
                {
                    cheapest[total] = candidate;
                    taxOf[total] = taxOf[total - lot.Quantity] + lot.Tax;
                }
            }

        var best = (Units: 0, Cost: 0.0, Tax: 0.0);
        var bestProfit = 0.0;
        for (var total = 1; total <= maxUnits; total++)
        {
            var cost = cheapest[total];
            if (double.IsPositiveInfinity(cost) || (settings.Budget > 0 && cost > settings.Budget))
                continue;
            var profit = total * netUnit - cost;
            if (profit > bestProfit)
            {
                bestProfit = profit;
                best = (total, cost, taxOf[total]);
            }
        }
        return best;
    }

    private static Opportunity Build(uint itemId, bool hq, uint worldId, string world, int units, double cost, double tax, double reference, double netUnit,
        double profit, SalesStats stats, DateTimeOffset? homeUpload, DateTimeOffset? buyUpload, MarketListing[] homeListings, ArbitrageSettings settings)
    {
        var queue = homeListings.Where(listing => listing.Unit <= reference).Sum(listing => listing.Quantity);
        var perDay = Math.Max(stats.UnitsPerDay * MarketShare, 0.01);
        var days = (queue + units) / perDay;
        var margin = profit / cost;
        var notes = new List<string>();
        var points = 0;
        if (stats.Dispersion > 0.8) { points += 2; notes.Add(Loc.F("prix de vente très dispersés ({0})", MarketAnalysis.Percent(stats.Dispersion))); }
        else if (stats.Dispersion > 0.4) { points += 1; notes.Add(Loc.F("prix de vente assez dispersés ({0})", MarketAnalysis.Percent(stats.Dispersion))); }
        if (stats.Stability is > 0.25) { points += 1; notes.Add(Loc.F("prix des 48 dernières heures éloigné de la médiane ({0})", MarketAnalysis.Percent(stats.Stability.Value))); }
        if (homeUpload is { } uploaded && settings.Now - uploaded > MarketAnalysis.FreshLimit) { points += 1; notes.Add(Loc.F("données du monde d’origine anciennes ({0})", MarketAnalysis.Ago(uploaded, settings.Now))); }
        if (days > 7) { points += 2; notes.Add(Loc.F("revente lente (≈ {0} avec {1} unité(s) devant toi)", MarketAnalysis.Days(days), queue)); }
        else if (days > 3) { points += 1; notes.Add(Loc.F("revente en plusieurs jours (≈ {0})", MarketAnalysis.Days(days))); }
        if (margin > 1.5) { points += 1; notes.Add(Loc.F("marge très élevée ({0}) : à vérifier en jeu avant d’acheter", MarketAnalysis.Percent(margin))); }
        if (buyUpload is { } bought && settings.Now - bought > MarketAnalysis.FreshLimit) { points += 1; notes.Add(Loc.F("annonces d’achat anciennes ({0}) : le prix a pu changer", MarketAnalysis.Ago(bought, settings.Now))); }
        else if (buyUpload is null) { points += 1; notes.Add(Loc.T("fraîcheur des annonces d’achat inconnue")); }
        var risk = points >= 4 ? "élevé" : points >= 2 ? "moyen" : "faible";
        return new Opportunity(itemId, hq, worldId, world, units, cost / units, cost, tax, reference, units * netUnit, profit, margin, stats.UnitsPerDay, days, risk,
            notes, stats, homeUpload, buyUpload, queue);
    }
}
