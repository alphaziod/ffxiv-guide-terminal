// `arbitrage` and `investissement`: buy cheaper on another world of the data center or region, resell on the home world.
// Method (printed to the player): sheet-derived candidates → one aggregated Universalis call per 100 items to
// pre-screen → full listings and sales for the best few → evaluation that demands regular recent sales.

using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

/// <summary>High-rotation candidates drawn from the sheets: crafting and gathering materials, materia, crafted consumables.</summary>
internal static class ArbitragePool
{
    /// <summary>Items kept (the most recent first): 6 aggregated requests at most, then cached 30 minutes.</summary>
    internal const int Size = 600;

    private static (GameCatalog Catalog, uint[] Ids)? cache;

    internal static uint[] Ids(GameCatalog data)
    {
        if (cache is { } known && ReferenceEquals(known.Catalog, data))
            return known.Ids;
        var items = data.Sheet<Item>();
        var wanted = new HashSet<uint>();
        foreach (var recipe in data.Sheet<Recipe>())
        {
            foreach (var ingredient in recipe.Ingredient)
                if (ingredient.RowId > 0)
                    wanted.Add(ingredient.RowId);
            // Crafted consumables (food, potions) sell steadily; crafted gear does not.
            if (recipe.ItemResult.RowId > 0 && items.GetRowOrDefault(recipe.ItemResult.RowId) is { ItemAction.RowId: > 0 })
                wanted.Add(recipe.ItemResult.RowId);
        }
        foreach (var gathered in data.Sheet<GatheringItem>().Where(row => !row.IsHidden && row.Item.RowId > 0))
            wanted.Add(gathered.Item.RowId);
        foreach (var materia in data.Sheet<Materia>())
            foreach (var item in materia.Item)
                if (item.RowId > 0)
                    wanted.Add(item.RowId);
        var ids = wanted.Select(id => items.GetRowOrDefault(id)).OfType<Item>()
            .Where(item => !item.Name.IsEmpty && TradeGuide.IsTradable(item) && item.ItemUICategory.RowId is not (63 or 100))
            .OrderByDescending(item => item.LevelItem.RowId).ThenByDescending(item => item.RowId)
            .Take(Size).Select(item => item.RowId).ToArray();
        cache = (data, ids);
        return ids;
    }
}

internal sealed partial class EconomieModule
{
    /// <summary>Items verified in depth after the pre-screen (one listings request each, batched).</summary>
    private const int VerifiedCount = 24;
    private const double DefaultMargin = 0.15;
    private const int ListedOpportunities = 12;

    /// <summary>One verified candidate; <see cref="WithBudget"/> re-evaluates it with another budget (investissement).</summary>
    private sealed record Verified(uint ItemId, bool Hq, Evaluation First, Func<double, Evaluation> WithBudget);

    private sealed record Scan(int Pool, int Screened, IReadOnlyList<Verified> Items, IReadOnlyDictionary<string, int> Rejections, bool Partial);

    private static string RejectionKind(string reason) =>
        reason.StartsWith("ventes", StringComparison.Ordinal) || reason.StartsWith("aucune vente", StringComparison.Ordinal) ? "ventes irrégulières ou absentes sur ton monde"
        : reason.StartsWith("données", StringComparison.Ordinal) ? "données trop anciennes"
        : reason;

    /// <summary>Candidates ranked by a cheap guess (aggregated prices), kept when a cheaper offer elsewhere could leave the margin.</summary>
    internal static IReadOnlyList<(uint Item, bool Hq)> Prescreen(IReadOnlyDictionary<(uint Item, bool Hq), MarketPrice> prices, uint homeWorldId,
        double sellTax, double minMargin, int keep)
    {
        var ranked = new List<((uint, bool), double)>();
        foreach (var ((item, hq), price) in prices)
        {
            // Resale reference: what it really sold for recently on the home world.
            var sell = price.WorldAverage ?? price.WorldRecent;
            if (sell is not { } reference || price.WorldVelocity < 1)
                continue;
            var offers = new[]
            {
                price.DcListingWorld != homeWorldId ? price.DcListing : null,
                price.RegionListingWorld != homeWorldId ? price.RegionListing : null,
            }.Where(offer => offer is > 0).Select(offer => offer!.Value).ToArray();
            if (offers.Length == 0)
                continue;
            var cost = offers.Min() * (1 + IMarket.DefaultTax);
            var edge = reference * (1 - sellTax) - cost;
            if (edge / cost < minMargin)
                continue;
            ranked.Add(((item, hq), edge * Math.Min(price.WorldVelocity, 5)));
        }
        return ranked.OrderByDescending(entry => entry.Item2).Take(keep).Select(entry => entry.Item1).ToArray();
    }

    private Scan RunScan(ModuleContext context, IMarketData market, WorldScope scope, double budget, double minMargin, (double Rate, string? City) tax)
    {
        var pool = ArbitragePool.Ids(context.Data);
        var failedBefore = market.FailedRequests;
        var prices = market.Prices(pool, scope.HomeId);
        var picks = Prescreen(prices, scope.HomeId, tax.Rate, minMargin, VerifiedCount);
        var ids = picks.Select(pick => pick.Item).Distinct().ToArray();
        IReadOnlyDictionary<uint, MarketBook> homeBooks = new Dictionary<uint, MarketBook>(), dcBooks = homeBooks, regionBooks = homeBooks;
        if (ids.Length > 0)
            InParallel(
                () => homeBooks = market.Books(scope.HomeName, ids, 40, ArbitrageEngine.HomeEntries),
                () => dcBooks = market.Books(scope.DcName, ids, 40, 1),
                () => regionBooks = scope.RegionName is { } region ? market.Books(region, ids, 60, 1) : new Dictionary<uint, MarketBook>());

        var verified = new List<Verified>();
        var rejections = new Dictionary<string, int>();
        foreach (var (item, hq) in picks)
        {
            if (!homeBooks.TryGetValue(item, out var home))
            {
                rejections["aucune donnée de ventes sur ton monde"] = rejections.GetValueOrDefault("aucune donnée de ventes sur ton monde") + 1;
                continue;
            }
            var listings = new List<MarketListing>();
            var uploads = new Dictionary<uint, DateTimeOffset>();
            foreach (var book in new[] { dcBooks.GetValueOrDefault(item), regionBooks.GetValueOrDefault(item) }.OfType<MarketBook>())
            {
                foreach (var listing in book.Listings.Where(listing => scope.RegionWorlds.Contains(listing.WorldId) || scope.DcWorlds.Contains(listing.WorldId)))
                    if (!listings.Any(known => known.WorldId == listing.WorldId && known.Unit == listing.Unit && known.Quantity == listing.Quantity && known.Retainer == listing.Retainer))
                        listings.Add(listing);
                foreach (var (world, at) in book.WorldUploads)
                    if (!uploads.TryGetValue(world, out var seen) || at > seen)
                        uploads[world] = at;
            }
            var (homeItem, homeHq) = (item, hq);
            Evaluation Evaluate(double itemBudget) => ArbitrageEngine.Evaluate(homeItem, homeHq, home, listings, uploads,
                new ArbitrageSettings(scope.HomeId, tax.Rate, minMargin, itemBudget, context.Now));
            var first = Evaluate(budget);
            if (first.Result is null)
            {
                var kind = RejectionKind(first.Rejection!);
                rejections[kind] = rejections.GetValueOrDefault(kind) + 1;
                continue;
            }
            verified.Add(new Verified(item, hq, first, Evaluate));
        }
        return new Scan(pool.Length, prices.Count, verified, rejections, market.FailedRequests > failedBefore);
    }

    private static double? Percent(string? text)
    {
        if (text is null || !double.TryParse(text.Replace("%", "").Replace(',', '.').Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value) || value <= 0)
            return null;
        return value / 100;
    }

    private static long? Amount(string text)
    {
        var clean = text.Replace(" ", "").Replace(" ", "").Replace(" ", "").ToLowerInvariant();
        var factor = 1L;
        if (clean.EndsWith('k')) { factor = 1_000; clean = clean[..^1]; }
        else if (clean.EndsWith('m')) { factor = 1_000_000; clean = clean[..^1]; }
        return double.TryParse(clean.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var value) && value > 0
            ? (long)(value * factor) : null;
    }

    private string[] DescribeOpportunity(ModuleContext context, WorldScope scope, Opportunity opportunity, int rank)
    {
        var name = context.Data.Sheet<Item>().GetRowOrDefault(opportunity.ItemId)?.Name.ExtractText() ?? $"#{opportunity.ItemId}";
        var same = scope.DcWorlds.Contains(opportunity.BuyWorldId);
        var now = context.Now;
        return
        [
            $"{rank}. {name} [#{opportunity.ItemId}] {Quality(opportunity.Hq)} — acheter ×{Gil.Number(opportunity.Units)} sur {opportunity.BuyWorld} ({(same ? "même centre" : "autre centre de la région")}) à ≈ {Gil.Format(opportunity.AverageBuyUnit)} l’unité tout compris · coût total {Gil.Format(opportunity.Cost)} (dont taxe d’achat ≈ {Gil.Format(opportunity.BuyTax)})",
            $"     revendre sur {scope.HomeName} vers {Gil.Format(opportunity.SellReference)} l’unité → net {Gil.Format(opportunity.Revenue)} après taxe · bénéfice net ≈ {Gil.Format(opportunity.Profit)} · marge {MarketAnalysis.Percent(opportunity.Margin)}",
            $"     ventes régulières : {MarketAnalysis.Rate(opportunity.UnitsPerDay)} unité(s)/jour ({opportunity.Stats.Sales} vente(s) en {MarketAnalysis.Days(opportunity.Stats.WindowDays)}, {opportunity.Stats.ActiveDays} jour(s) actifs, médiane {Gil.Format(opportunity.Stats.Median)}) · revente ≈ {MarketAnalysis.Days(opportunity.DaysToSell)} · risque {opportunity.Risk}"
                + (opportunity.RiskNotes.Count > 0 ? $" ({string.Join(" ; ", opportunity.RiskNotes)})" : "")
                + $" · relevés : {scope.HomeName} {MarketAnalysis.Ago(opportunity.HomeUpload, now)}, {opportunity.BuyWorld} {MarketAnalysis.Ago(opportunity.BuyUpload, now)}",
        ];
    }

    private static object OpportunityData(WorldScope scope, Opportunity opportunity, string name) => new
    {
        objet = opportunity.ItemId, nom = name, hq = opportunity.Hq, acheterSur = opportunity.BuyWorld, memeCentre = scope.DcWorlds.Contains(opportunity.BuyWorldId),
        unites = opportunity.Units, coutTotal = Math.Round(opportunity.Cost), taxeAchat = Math.Round(opportunity.BuyTax), prixRevente = Math.Round(opportunity.SellReference),
        revenuNet = Math.Round(opportunity.Revenue), benefice = Math.Round(opportunity.Profit), marge = Math.Round(opportunity.Margin, 3),
        unitesParJour = opportunity.UnitsPerDay, joursRevente = Math.Round(opportunity.DaysToSell, 1), risque = opportunity.Risk, notesRisque = opportunity.RiskNotes,
        releveVente = opportunity.HomeUpload, releveAchat = opportunity.BuyUpload, nature = "estimé",
    };

    private string MethodLine(Scan scan, WorldScope scope) =>
        $"Méthode : {scan.Pool} objets échangeables à forte rotation tirés des tables (ingrédients d’artisanat, matériaux de récolte, matéries, consommables fabriqués, les plus récents d’abord) → " +
        $"{scan.Screened} avec prix Universalis → {VerifiedCount} meilleurs écarts vérifiés un par un (annonces des autres mondes de {scope.WidestScope} et ventes réelles de {scope.HomeName}).";

    private IEnumerable<string> ScanFooter(Scan scan, WorldScope scope, (double Rate, string? City) tax)
    {
        if (scan.Rejections.Count > 0)
            yield return "Écartés après vérification : " + string.Join(" ; ", scan.Rejections.OrderByDescending(entry => entry.Value).Select(entry => $"{entry.Value} × {entry.Key}")) + ".";
        yield return $"Frais comptés : {TaxText(tax)} sur la revente ; {BuyTaxNote}";
        yield return "Rien n’est garanti : prix et ventes bougent, vérifie les annonces en jeu avant d’acheter. Tout ce qui précède est estimé.";
        if (scan.Partial)
            yield return "Certaines requêtes Universalis ont échoué : la liste peut être incomplète.";
    }

    // ── arbitrage ────────────────────────────────────────────────────────────

    private GuideReply Arbitrage(ModuleContext context, GuideRequest request)
    {
        var (market, scope, error) = Prepare(context);
        if (error is not null)
            return error;
        var margin = request.Option("marge") is { } rawMargin ? Percent(rawMargin) : DefaultMargin;
        if (margin is null)
            return GuideReply.Error("Marge illisible : indique un pourcentage, par exemple `--marge 20`.");
        long budget = 0;
        if (request.Option("budget") is { } rawBudget)
            budget = Amount(rawBudget) ?? -1;
        if (budget < 0)
            return GuideReply.Error("Budget illisible : indique un montant en gils, par exemple `--budget 500000` ou `--budget 2m`.");

        var tax = market!.TaxRate(scope!.HomeId);
        var scan = RunScan(context, market, scope, budget, margin.Value, tax);
        var found = scan.Items.Select(item => item.First.Result!).OrderByDescending(opportunity => opportunity.Profit).ToArray();
        var lines = new List<string>
        {
            found.Length == 0
                ? $"Arbitrage · {scope.HomeName} : aucune opportunité fiable (marge ≥ {MarketAnalysis.Percent(margin.Value)}{(budget > 0 ? $", budget {Gil.Format(budget)}" : "")}), estimé."
                : $"Arbitrage · {scope.HomeName} : {found.Length} opportunité(s) fiable(s) avec marge ≥ {MarketAnalysis.Percent(margin.Value)}{(budget > 0 ? $", budget {Gil.Format(budget)} par objet" : "")} — estimé, jamais fondé sur le seul prix affiché.",
            MethodLine(scan, scope),
        };
        for (var index = 0; index < Math.Min(found.Length, ListedOpportunities); index++)
            lines.AddRange(DescribeOpportunity(context, scope, found[index], index + 1));
        if (found.Length > ListedOpportunities)
            lines.Add($"… {found.Length - ListedOpportunities} autres opportunités (relance avec `--budget` ou `--marge` plus stricts pour resserrer).");
        if (budget > 0 && found.Length > 1)
            lines.Add("Le budget s’applique à chaque ligne séparément : pour répartir un budget entre plusieurs objets, utilise `investissement MONTANT`.");
        lines.AddRange(ScanFooter(scan, scope, tax));
        var items = context.Data.Sheet<Item>();
        return new GuideReply(true, lines)
        {
            Data = new
            {
                monde = scope.HomeName, margeMinimale = margin, budget, taxe = tax.Rate, candidats = scan.Pool, verifies = scan.Items.Count, rejets = scan.Rejections,
                opportunites = found.Select(opportunity => OpportunityData(scope, opportunity, items.GetRowOrDefault(opportunity.ItemId)?.Name.ExtractText() ?? "")),
            },
        };
    }

    // ── investissement ───────────────────────────────────────────────────────

    /// <summary>No single item may take more than this share of the budget (diversification).</summary>
    private const double MaxShare = 0.4;

    private GuideReply Investment(ModuleContext context, GuideRequest request)
    {
        var (market, scope, error) = Prepare(context);
        if (error is not null)
            return error;
        if (Amount(request.Query) is not { } budget || budget < 1000)
            return GuideReply.Error("Indique le budget en gils (au moins 1 000) : `ffxiv-guide investissement 500000` ou `investissement 2m`.");
        var tax = market!.TaxRate(scope!.HomeId);
        var scan = RunScan(context, market, scope, budget * MaxShare, DefaultMargin, tax);

        // Only reliable, not-too-risky items; best profit per gil first, each capped to 40 % of the budget.
        var ranked = scan.Items.Where(item => item.First.Result!.Risk != "élevé")
            .OrderByDescending(item => item.First.Result!.Profit / item.First.Result.Cost * (item.First.Result.Risk == "faible" ? 1 : 0.7)).ToArray();
        var plan = new List<Opportunity>();
        var remaining = (double)budget;
        foreach (var candidate in ranked)
        {
            if (remaining < 500)
                break;
            var evaluation = candidate.WithBudget(Math.Min(remaining, budget * MaxShare));
            if (evaluation.Result is { } opportunity && opportunity.Cost <= remaining)
            {
                plan.Add(opportunity);
                remaining -= opportunity.Cost;
            }
        }
        var items = context.Data.Sheet<Item>();
        var excluded = scan.Items.Count - ranked.Length;
        var lines = new List<string>();
        if (plan.Count == 0)
            lines.Add($"Investissement de {Gil.Format(budget)} · {scope.HomeName} : aucune opportunité à la fois régulière, rentable (marge ≥ {MarketAnalysis.Percent(DefaultMargin)}) et peu risquée pour l’instant. Mieux vaut ne rien acheter (estimé).");
        else
        {
            var cost = plan.Sum(opportunity => opportunity.Cost);
            var profit = plan.Sum(opportunity => opportunity.Profit);
            var days = plan.Max(opportunity => opportunity.DaysToSell);
            lines.Add($"Investissement de {Gil.Format(budget)} · {scope.HomeName} : {plan.Count} achat(s) pour {Gil.Format(cost)}, bénéfice net espéré ≈ {Gil.Format(profit)} ({MarketAnalysis.Percent(profit / cost)}), tout revendu en ≈ {MarketAnalysis.Days(days)} — estimé.");
            lines.Add($"Chaque objet est plafonné à {MarketAnalysis.Percent(MaxShare)} du budget et les objets à risque élevé sont écartés ({excluded} écarté(s) pour ce motif).");
            lines.Add(MethodLine(scan, scope));
            for (var index = 0; index < plan.Count; index++)
                lines.AddRange(DescribeOpportunity(context, scope, plan[index], index + 1));
            if (remaining > 0)
                lines.Add($"Non investi : {Gil.Format(remaining)} (aucune autre opportunité fiable).");
        }
        lines.Add("Limite : seuls les écarts entre mondes sont exploités ; les écarts dans le temps (acheter bas, revendre plus tard) ne sont pas utilisés faute d’historique de prix assez fiable.");
        lines.AddRange(ScanFooter(scan, scope, tax));
        return new GuideReply(true, lines)
        {
            Data = new
            {
                monde = scope.HomeName, budget, investi = Math.Round(plan.Sum(opportunity => opportunity.Cost)), beneficeEspere = Math.Round(plan.Sum(opportunity => opportunity.Profit)),
                taxe = tax.Rate, achats = plan.Select(opportunity => OpportunityData(scope, opportunity, items.GetRowOrDefault(opportunity.ItemId)?.Name.ExtractText() ?? "")),
            },
        };
    }
}
