// Market commands over several worlds: prix, liquidite, arbitrage, investissement, vendeur, farmgils.
// Prices come from Universalis through IMarketData (Market.cs); the pure maths is in MarketAnalysis.cs.
// Everything derived from prices is shown as "estimé": the market moves, and Universalis only knows
// what players uploaded.

using System.Text.Json;
using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

internal sealed partial class EconomieModule : IGuideModule
{
    public IReadOnlyCollection<string> Modes => ["prix", "liquidite", "arbitrage", "investissement", "vendeur", "farmgils"];

    public ModuleNeeds Needs(GuideRequest request) => request.Mode == "farmgils" ? ModuleNeeds.Activities : ModuleNeeds.None;

    public GuideReply Run(ModuleContext context, GuideRequest request)
    {
        try
        {
            return request.Mode switch
            {
                "prix" => Price(context, request),
                "liquidite" => Liquidity(context, request),
                "arbitrage" => Arbitrage(context, request),
                "investissement" => Investment(context, request),
                "vendeur" => Vendor(context, request),
                "farmgils" => FarmGils(context, request),
                _ => GuideReply.Error("Commande inconnue."),
            };
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or JsonException or OperationCanceledException)
        {
            return GuideReply.Error("Universalis est injoignable ou trop lent pour le moment (le plugin n’attend jamais longtemps). Réessaie dans quelques minutes.");
        }
    }

    // ── shared helpers ───────────────────────────────────────────────────────

    /// <summary>Runs requests side by side and rethrows the first failure itself (not wrapped in an AggregateException).</summary>
    private static void InParallel(params System.Action[] actions)
    {
        try
        {
            Parallel.Invoke(actions);
        }
        catch (AggregateException error)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error.Flatten().InnerExceptions[0]).Throw();
        }
    }

    /// <summary>The multi-world market and the character's worlds, or an error reply.</summary>
    private static (IMarketData? Market, WorldScope? Scope, GuideReply? Error) Prepare(ModuleContext context)
    {
        if (context.Market is not IMarketData market)
            return (null, null, GuideReply.Error("Les prix multi-mondes sont indisponibles dans cette session (client Universalis absent)."));
        if (context.Character.HomeWorldId == 0)
            return (null, null, GuideReply.Error("Monde d’origine inconnu. Connecte ton personnage puis relance la commande."));
        if (WorldScope.Resolve(context.Data, context.Character.HomeWorldId, market.DataCenters()) is not { } scope)
            return (null, null, GuideReply.Error("Monde d’origine introuvable dans les tables du jeu."));
        return (market, scope, null);
    }

    /// <summary>One tradable item by name or #id, or an error reply asking for a more precise name.</summary>
    private static (Item? Item, GuideReply? Error) FindItem(GameCatalog data, string query, string usage)
    {
        if (string.IsNullOrWhiteSpace(query))
            return (null, GuideReply.Error(usage));
        var sheet = data.Sheet<Item>();
        var matches = uint.TryParse(query.Trim().TrimStart('#'), out var id)
            ? sheet.Where(item => item.RowId == id && id > 0).ToArray()
            : Guide.Matches(sheet.Where(item => item.RowId > 0 && !item.Name.IsEmpty), item => item.Name.ExtractText(), query).Take(12).ToArray();
        if (matches.Length == 1)
            return (matches[0], null);
        return (null, matches.Length == 0
            ? GuideReply.Error($"Aucun objet trouvé pour « {query} ».")
            : GuideReply.Error(["Plusieurs objets correspondent. Choisis un ID :", .. matches.Select(item => $"  - {item.Name.ExtractText()} [#{item.RowId}]")]));
    }

    /// <summary>Lowest-tax rate of the week for the home world, with the city when known.</summary>
    private static string TaxText((double Rate, string? City) tax) =>
        $"taxe de vente {Gil.Rate(tax.Rate * 100)} %{(tax.City is { } city ? $" (ville la moins taxée cette semaine : {city})" : "")}";

    private const string BuyTaxNote = "taxe d’achat : champ « tax » de chaque annonce Universalis, séparé du prix unitaire et du total (vérifié dans les réponses) ; " +
        "comptée en plus du prix affiché, par prudence (la documentation ne dit pas qui la paie).";

    private static string Quality(bool hq) => hq ? "HQ" : "NQ";

    // ── prix ─────────────────────────────────────────────────────────────────

    private GuideReply Price(ModuleContext context, GuideRequest request)
    {
        var (market, scope, error) = Prepare(context);
        if (error is not null)
            return error;
        var (item, problem) = FindItem(context.Data, request.Query, "Indique un objet : `ffxiv-guide prix NOM [--hq]`.");
        if (problem is not null)
            return problem;
        var row = item!.Value;
        var name = row.Name.ExtractText();
        if (!TradeGuide.IsTradable(row))
            return GuideReply.Error($"{name} [#{row.RowId}] n’est pas échangeable au tableau des ventes.");
        var hq = request.Flag("hq");
        if (hq && !row.CanBeHq)
            return GuideReply.Error($"{name} n’existe pas en qualité supérieure (HQ).");

        IReadOnlyDictionary<uint, MarketBook> homeBooks = new Dictionary<uint, MarketBook>(), dcBooks = homeBooks, regionBooks = homeBooks;
        InParallel(
            () => homeBooks = market!.Books(scope!.HomeName, [row.RowId], 40, ArbitrageEngine.HomeEntries),
            () => dcBooks = market!.Books(scope!.DcName, [row.RowId], 100, 1),
            () => regionBooks = scope!.RegionName is { } region ? market!.Books(region, [row.RowId], 100, 1) : new Dictionary<uint, MarketBook>());
        var tax = market!.TaxRate(scope!.HomeId);
        var now = context.Now;
        homeBooks.TryGetValue(row.RowId, out var home);
        dcBooks.TryGetValue(row.RowId, out var dc);
        regionBooks.TryGetValue(row.RowId, out var regional);
        if (home is null && dc is null && regional is null)
            return new GuideReply(true, [$"Aucune donnée Universalis pour {name} [#{row.RowId}] : jamais mis en vente ou jamais relevé."]) { Data = new { objet = row.RowId, nom = name, donnees = false } };

        var lines = new List<string>
        {
            $"Prix de {name} [#{row.RowId}] ({Quality(hq)}) · {scope.HomeName} ({scope.DcName}{(scope.RegionName is { } r ? $", {r}" : "")}) · source Universalis, {TaxText(tax)}.",
        };
        if (scope.Approximate)
            lines.Add("Note : la liste exacte des centres de données est indisponible ; les mondes voisins viennent des tables du jeu (Chaos et Light confondus).");
        var data = new Dictionary<string, object?> { ["objet"] = row.RowId, ["nom"] = name, ["hq"] = hq, ["taxe"] = tax.Rate };

        // Home world.
        if (home is not null)
        {
            var listings = home.Listings.Where(listing => listing.Hq == hq).ToArray();
            var stats = MarketAnalysis.Analyze(home.Sales, hq, now, TimeSpan.FromDays(7), ArbitrageEngine.HomeEntries);
            var upload = MarketAnalysis.Upload(home, scope.HomeId);
            lines.Add($"{scope.HomeName} · relevé {MarketAnalysis.Ago(upload, now)} :");
            if (listings.Length > 0)
            {
                var median = MarketAnalysis.Median(listings.Select(listing => listing.Unit));
                var sizes = listings.Select(listing => (double)listing.Quantity).OrderBy(size => size).ToArray();
                lines.Add($"  annonces : {listings.Length} ({Gil.Number(listings.Sum(listing => listing.Quantity))} unités) · minimum {Gil.Format(listings.Min(listing => listing.Unit))} · médiane {Gil.Format(median)} (calculé sur les {listings.Length} moins chères)");
                lines.Add($"  lots : de {Gil.Number(sizes[0])} à {Gil.Number(sizes[^1])} unités (médiane {Gil.Number(MarketAnalysis.Percentile(sizes, 0.5))}) · net après taxe au prix minimum ≈ {Gil.Format(listings.Min(listing => listing.Unit) * (1 - tax.Rate))}");
                data["monde"] = new { minimum = listings.Min(listing => listing.Unit), mediane = median, annonces = listings.Length, unites = listings.Sum(listing => listing.Quantity) };
            }
            else
                lines.Add($"  aucune annonce {Quality(hq)} sur {scope.HomeName}.");
            if (stats.Sales > 0)
            {
                lines.Add($"  ventes ({MarketAnalysis.Days(stats.WindowDays)}) : {stats.Sales} vente(s), {MarketAnalysis.Rate(stats.UnitsPerDay)} unité(s)/jour · prix médian {Gil.Format(stats.Median)} (de {Gil.Format(stats.Min)} à {Gil.Format(stats.Max)}) · dernière {MarketAnalysis.Ago(stats.Last, now)}");
                lines.AddRange(home.Sales.Where(sale => sale.Hq == hq).Take(3).Select(sale =>
                    $"    {sale.Quantity} × {Gil.Format(sale.Unit)} {MarketAnalysis.Ago(sale.At, now)}"));
                if (MarketAnalysis.Irregular(stats, now) is { } irregular)
                    lines.Add($"  attention : ventes irrégulières ({irregular}) — un prix affiché ne prouve pas qu’il se vend.");
            }
            else
                lines.Add($"  aucune vente {Quality(hq)} récente relevée : un prix affiché ici n’est pas fiable.");
            data["ventes"] = new { nombre = stats.Sales, parJour = stats.UnitsPerDay, mediane = stats.Median, derniere = stats.Last, releve = upload };
            if (!hq && row.CanBeHq && home.Listings.Where(listing => listing.Hq).Select(listing => (double?)listing.Unit).Min() is { } hqMin)
                lines.Add($"  (HQ : à partir de {Gil.Format(hqMin)}, `prix {name} --hq` pour le détail)");
        }
        else
            lines.Add($"{scope.HomeName} : aucune donnée.");

        // Other worlds: the data center, then the rest of the region.
        var others = new List<(uint World, string Name, double Min, int Units, DateTimeOffset? Upload)>();
        foreach (var book in new[] { dc, regional }.OfType<MarketBook>())
            foreach (var world in book.Listings.Where(listing => listing.Hq == hq && listing.WorldId != scope.HomeId && scope.RegionWorlds.Contains(listing.WorldId)).GroupBy(listing => listing.WorldId))
                if (others.All(other => other.World != world.Key))
                    others.Add((world.Key, scope.DisplayName(world.Key), world.Min(listing => listing.Unit), world.Sum(listing => listing.Quantity), MarketAnalysis.Upload(book, world.Key)));
        var ownMin = home?.Listings.Where(listing => listing.Hq == hq).Select(listing => (double?)listing.Unit).Min();
        void Section(string title, IEnumerable<(uint World, string Name, double Min, int Units, DateTimeOffset? Upload)> worlds, int cap)
        {
            var list = worlds.OrderBy(world => world.Min).ToArray();
            if (list.Length == 0)
                return;
            lines.Add(title);
            foreach (var world in list.Take(cap))
                lines.Add($"  {world.Name} : dès {Gil.Format(world.Min)}{(ownMin is { } own && own > 0 ? $" ({(world.Min - own) / own * 100:+0;-0} % vs {scope.HomeName})" : "")} · {Gil.Number(world.Units)} unité(s) dans les annonces vues · relevé {MarketAnalysis.Ago(world.Upload, now)}");
            if (list.Length > cap)
                lines.Add($"  … {list.Length - cap} autres mondes.");
        }
        Section($"Autres mondes de {scope.DcName} (voyage) :", others.Where(other => scope.DcWorlds.Contains(other.World)), 8);
        Section("Autres centres de données de la région (voyage entre centres) :", others.Where(other => !scope.DcWorlds.Contains(other.World)), 10);
        if (others.Count == 0)
            lines.Add("Aucune annonce ailleurs dans les annonces vues (les 100 moins chères du centre et de la région).");
        else
            lines.Add("Les mondes absents n’ont pas d’annonce parmi les 100 moins chères vues : ils sont plus chers ou vides.");
        data["autres"] = others.OrderBy(other => other.Min).Take(25).Select(other => new { monde = other.Name, minimum = other.Min, unites = other.Units, releve = other.Upload });
        lines.Add($"Achat : {BuyTaxNote}");
        return new GuideReply(true, lines) { Data = data };
    }

    // ── liquidite ────────────────────────────────────────────────────────────

    private static readonly TimeSpan LiquidityWindow = TimeSpan.FromDays(14);
    private const int LiquidityEntries = 500;

    private GuideReply Liquidity(ModuleContext context, GuideRequest request)
    {
        var (market, scope, error) = Prepare(context);
        if (error is not null)
            return error;
        var (item, problem) = FindItem(context.Data, request.Query, "Indique un objet : `ffxiv-guide liquidite NOM [--hq]`.");
        if (problem is not null)
            return problem;
        var row = item!.Value;
        var name = row.Name.ExtractText();
        if (!TradeGuide.IsTradable(row))
            return GuideReply.Error($"{name} [#{row.RowId}] n’est pas échangeable au tableau des ventes.");
        var hq = request.Flag("hq");
        if (hq && !row.CanBeHq)
            return GuideReply.Error($"{name} n’existe pas en qualité supérieure (HQ).");

        var history = market!.History(scope!.HomeName, [row.RowId], LiquidityEntries, LiquidityWindow);
        var books = market.Books(scope.HomeName, [row.RowId], 40, 1);
        if (!history.TryGetValue(row.RowId, out var sales))
            return new GuideReply(true, [$"Aucune donnée Universalis de ventes pour {name} [#{row.RowId}] sur {scope.HomeName}."]) { Data = new { objet = row.RowId, nom = name, donnees = false } };
        books.TryGetValue(row.RowId, out var current);
        var now = context.Now;
        var stats = MarketAnalysis.Analyze(sales.Sales, hq, now, LiquidityWindow, LiquidityEntries);
        var weekly = MarketAnalysis.Analyze(sales.Sales, hq, now, TimeSpan.FromDays(7), LiquidityEntries);
        var listings = current?.Listings.Where(listing => listing.Hq == hq).ToArray() ?? [];
        var queueUnits = listings.Sum(listing => listing.Quantity);

        var lines = new List<string> { $"Liquidité de {name} [#{row.RowId}] ({Quality(hq)}) · {scope.HomeName} · ventes réelles Universalis sur {MarketAnalysis.Days(stats.WindowDays)}, verdict estimé." };
        string verdict;
        if (stats.Sales == 0)
        {
            verdict = "illiquide : aucune vente relevée";
            lines.Add($"Aucune vente {Quality(hq)} relevée sur {scope.HomeName} dans la période : un prix affiché ne prouve rien.");
        }
        else
        {
            var irregular = MarketAnalysis.Irregular(weekly, now);
            var steady = stats.Stability is null or <= 0.15 && stats.Dispersion <= 0.35 ? "prix stable"
                : stats.Stability is null or <= 0.3 && stats.Dispersion <= 0.7 ? "prix plutôt stable" : "prix volatil";
            var rhythm = stats.UnitsPerDay >= 5 ? "très liquide" : stats.UnitsPerDay >= 1 ? "liquide" : stats.UnitsPerDay >= 0.3 ? "lent" : "très lent";
            verdict = irregular is null ? $"{rhythm}, {steady}" : $"{rhythm} mais irrégulier ({irregular}), {steady}";
            lines.Add($"Ventes : {stats.Sales} vente(s), {Gil.Number(stats.Units)} unités · {MarketAnalysis.Rate(stats.SalesPerDay)} vente(s)/jour, {MarketAnalysis.Rate(stats.UnitsPerDay)} unité(s)/jour · {stats.ActiveDays} jour(s) avec au moins une vente · dernière {MarketAnalysis.Ago(stats.Last, now)}");
            lines.Add($"Prix pratiqués : de {Gil.Format(stats.Min)} à {Gil.Format(stats.Max)} · médiane {Gil.Format(stats.Median)} · moitié centrale entre {Gil.Format(stats.P25)} et {Gil.Format(stats.P75)} (dispersion {MarketAnalysis.Percent(stats.Dispersion)})");
            lines.Add(stats.RecentMedian is { } recent
                ? $"Stabilité : médiane des 48 dernières heures {Gil.Format(recent)}, soit {MarketAnalysis.Percent(stats.Stability ?? 0)} d’écart avec la médiane de la période"
                : "Stabilité : trop peu de ventes dans les 48 dernières heures pour comparer.");
            if (queueUnits > 0 && stats.UnitsPerDay > 0)
                lines.Add($"File d’attente : {Gil.Number(queueUnits)} unité(s) en vente (annonces vues), soit ≈ {MarketAnalysis.Days(queueUnits / stats.UnitsPerDay)} de ventes au rythme actuel.");
        }
        lines.Add($"Verdict (estimé, prudent) : {verdict}.");
        return new GuideReply(true, lines)
        {
            Data = new
            {
                objet = row.RowId, nom = name, hq, ventes = stats.Sales, unites = stats.Units, ventesParJour = stats.SalesPerDay, unitesParJour = stats.UnitsPerDay,
                joursActifs = stats.ActiveDays, minimum = stats.Min, mediane = stats.Median, maximum = stats.Max, dispersion = stats.Dispersion, stabilite = stats.Stability,
                derniereVente = stats.Last, verdict, nature = "estimé",
            },
        };
    }
}
