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
                _ => GuideReply.Error(Loc.T("Commande inconnue.")),
            };
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or JsonException or OperationCanceledException)
        {
            return GuideReply.Error(Loc.T("Universalis est injoignable ou trop lent pour le moment (le plugin n’attend jamais longtemps). Réessaie dans quelques minutes."));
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
            return (null, null, GuideReply.Error(Loc.T("Les prix multi-mondes sont indisponibles dans cette session (client Universalis absent).")));
        if (context.Character.HomeWorldId == 0)
            return (null, null, GuideReply.Error(Loc.T("Monde d’origine inconnu. Connecte ton personnage puis relance la commande.")));
        if (WorldScope.Resolve(context.Data, context.Character.HomeWorldId, market.DataCenters()) is not { } scope)
            return (null, null, GuideReply.Error(Loc.T("Monde d’origine introuvable dans les tables du jeu.")));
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
            ? GuideReply.Error(Loc.F("Aucun objet trouvé pour « {0} ».", query))
            : GuideReply.Error([Loc.T("Plusieurs objets correspondent. Choisis un ID :"), .. matches.Select(item => $"  - {item.Name.ExtractText()} [#{item.RowId}]")]));
    }

    /// <summary>Lowest-tax rate of the week for the home world, with the city when known.</summary>
    private static string TaxText((double Rate, string? City) tax) =>
        Loc.F("taxe de vente {0} %{1}", Gil.Rate(tax.Rate * 100), tax.City is { } city ? Loc.F(" (ville la moins taxée cette semaine : {0})", city) : "");

    private static string BuyTaxNote => Loc.T("taxe d’achat : champ « tax » de chaque annonce Universalis, séparé du prix unitaire et du total (vérifié dans les réponses) ; comptée en plus du prix affiché, par prudence (la documentation ne dit pas qui la paie).");

    private static string Quality(bool hq) => hq ? "HQ" : "NQ";

    // ── prix ─────────────────────────────────────────────────────────────────

    private GuideReply Price(ModuleContext context, GuideRequest request)
    {
        var (market, scope, error) = Prepare(context);
        if (error is not null)
            return error;
        var (item, problem) = FindItem(context.Data, request.Query, Loc.T("Indique un objet : `ffxiv-guide prix NOM [--hq]`."));
        if (problem is not null)
            return problem;
        var row = item!.Value;
        var name = row.Name.ExtractText();
        if (!TradeGuide.IsTradable(row))
            return GuideReply.Error(Loc.F("{0} [#{1}] n’est pas échangeable au tableau des ventes.", name, row.RowId));
        var hq = request.Flag("hq");
        if (hq && !row.CanBeHq)
            return GuideReply.Error(Loc.F("{0} n’existe pas en qualité supérieure (HQ).", name));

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
            return new GuideReply(true, [Loc.F("Aucune donnée Universalis pour {0} [#{1}] : jamais mis en vente ou jamais relevé.", name, row.RowId)]) { Data = new { objet = row.RowId, nom = name, donnees = false } };

        var lines = new List<string>
        {
            Loc.F("Prix de {0} [#{1}] ({2}) · {3} ({4}{5}) · source Universalis, {6}.", name, row.RowId, Quality(hq), scope.HomeName, scope.DcName, scope.RegionName is { } r ? ", " + r : "", TaxText(tax)),
        };
        if (scope.Approximate)
            lines.Add(Loc.T("Note : la liste exacte des centres de données est indisponible ; les mondes voisins viennent des tables du jeu (Chaos et Light confondus)."));
        var data = new Dictionary<string, object?> { ["objet"] = row.RowId, ["nom"] = name, ["hq"] = hq, ["taxe"] = tax.Rate };

        // Home world.
        if (home is not null)
        {
            var listings = home.Listings.Where(listing => listing.Hq == hq).ToArray();
            var stats = MarketAnalysis.Analyze(home.Sales, hq, now, TimeSpan.FromDays(7), ArbitrageEngine.HomeEntries);
            var upload = MarketAnalysis.Upload(home, scope.HomeId);
            lines.Add(Loc.F("{0} · relevé {1} :", scope.HomeName, MarketAnalysis.Ago(upload, now)));
            if (listings.Length > 0)
            {
                var median = MarketAnalysis.Median(listings.Select(listing => listing.Unit));
                var sizes = listings.Select(listing => (double)listing.Quantity).OrderBy(size => size).ToArray();
                lines.Add(Loc.F("  annonces : {0} ({1} unités) · minimum {2} · médiane {3} (calculé sur les {0} moins chères)", listings.Length, Gil.Number(listings.Sum(listing => listing.Quantity)), Gil.Format(listings.Min(listing => listing.Unit)), Gil.Format(median)));
                lines.Add(Loc.F("  lots : de {0} à {1} unités (médiane {2}) · net après taxe au prix minimum ≈ {3}", Gil.Number(sizes[0]), Gil.Number(sizes[^1]), Gil.Number(MarketAnalysis.Percentile(sizes, 0.5)), Gil.Format(listings.Min(listing => listing.Unit) * (1 - tax.Rate))));
                data["monde"] = new { minimum = listings.Min(listing => listing.Unit), mediane = median, annonces = listings.Length, unites = listings.Sum(listing => listing.Quantity) };
            }
            else
                lines.Add(Loc.F("  aucune annonce {0} sur {1}.", Quality(hq), scope.HomeName));
            if (stats.Sales > 0)
            {
                lines.Add(Loc.F("  ventes ({0}) : {1} vente(s), {2} unité(s)/jour · prix médian {3} (de {4} à {5}) · dernière {6}", MarketAnalysis.Days(stats.WindowDays), stats.Sales, MarketAnalysis.Rate(stats.UnitsPerDay), Gil.Format(stats.Median), Gil.Format(stats.Min), Gil.Format(stats.Max), MarketAnalysis.Ago(stats.Last, now)));
                lines.AddRange(home.Sales.Where(sale => sale.Hq == hq).Take(3).Select(sale =>
                    $"    {sale.Quantity} × {Gil.Format(sale.Unit)} {MarketAnalysis.Ago(sale.At, now)}"));
                if (MarketAnalysis.Irregular(stats, now) is { } irregular)
                    lines.Add(Loc.F("  attention : ventes irrégulières ({0}) — un prix affiché ne prouve pas qu’il se vend.", irregular));
            }
            else
                lines.Add(Loc.F("  aucune vente {0} récente relevée : un prix affiché ici n’est pas fiable.", Quality(hq)));
            data["ventes"] = new { nombre = stats.Sales, parJour = stats.UnitsPerDay, mediane = stats.Median, derniere = stats.Last, releve = upload };
            if (!hq && row.CanBeHq && home.Listings.Where(listing => listing.Hq).Select(listing => (double?)listing.Unit).Min() is { } hqMin)
                lines.Add(Loc.F("  (HQ : à partir de {0}, `prix {1} --hq` pour le détail)", Gil.Format(hqMin), name));
        }
        else
            lines.Add(Loc.F("{0} : aucune donnée.", scope.HomeName));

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
                lines.Add(Loc.F("  {0} : dès {1}{2} · {3} unité(s) dans les annonces vues · relevé {4}", world.Name, Gil.Format(world.Min),
                    ownMin is { } own && own > 0 ? Loc.F(" ({0:+0;-0} % vs {1})", (world.Min - own) / own * 100, scope.HomeName) : "", Gil.Number(world.Units), MarketAnalysis.Ago(world.Upload, now)));
            if (list.Length > cap)
                lines.Add(Loc.F("  … {0} autres mondes.", list.Length - cap));
        }
        Section(Loc.F("Autres mondes de {0} (voyage) :", scope.DcName), others.Where(other => scope.DcWorlds.Contains(other.World)), 8);
        Section(Loc.T("Autres centres de données de la région (voyage entre centres) :"), others.Where(other => !scope.DcWorlds.Contains(other.World)), 10);
        if (others.Count == 0)
            lines.Add(Loc.T("Aucune annonce ailleurs dans les annonces vues (les 100 moins chères du centre et de la région)."));
        else
            lines.Add(Loc.T("Les mondes absents n’ont pas d’annonce parmi les 100 moins chères vues : ils sont plus chers ou vides."));
        data["autres"] = others.OrderBy(other => other.Min).Take(25).Select(other => new { monde = other.Name, minimum = other.Min, unites = other.Units, releve = other.Upload });
        lines.Add(Loc.F("Achat : {0}", BuyTaxNote));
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
        var (item, problem) = FindItem(context.Data, request.Query, Loc.T("Indique un objet : `ffxiv-guide liquidite NOM [--hq]`."));
        if (problem is not null)
            return problem;
        var row = item!.Value;
        var name = row.Name.ExtractText();
        if (!TradeGuide.IsTradable(row))
            return GuideReply.Error(Loc.F("{0} [#{1}] n’est pas échangeable au tableau des ventes.", name, row.RowId));
        var hq = request.Flag("hq");
        if (hq && !row.CanBeHq)
            return GuideReply.Error(Loc.F("{0} n’existe pas en qualité supérieure (HQ).", name));

        var history = market!.History(scope!.HomeName, [row.RowId], LiquidityEntries, LiquidityWindow);
        var books = market.Books(scope.HomeName, [row.RowId], 40, 1);
        if (!history.TryGetValue(row.RowId, out var sales))
            return new GuideReply(true, [Loc.F("Aucune donnée Universalis de ventes pour {0} [#{1}] sur {2}.", name, row.RowId, scope.HomeName)]) { Data = new { objet = row.RowId, nom = name, donnees = false } };
        books.TryGetValue(row.RowId, out var current);
        var now = context.Now;
        var stats = MarketAnalysis.Analyze(sales.Sales, hq, now, LiquidityWindow, LiquidityEntries);
        var weekly = MarketAnalysis.Analyze(sales.Sales, hq, now, TimeSpan.FromDays(7), LiquidityEntries);
        var listings = current?.Listings.Where(listing => listing.Hq == hq).ToArray() ?? [];
        var queueUnits = listings.Sum(listing => listing.Quantity);

        var lines = new List<string> { Loc.F("Liquidité de {0} [#{1}] ({2}) · {3} · ventes réelles Universalis sur {4}, verdict estimé.", name, row.RowId, Quality(hq), scope.HomeName, MarketAnalysis.Days(stats.WindowDays)) };
        string verdict;
        if (stats.Sales == 0)
        {
            verdict = Loc.T("illiquide : aucune vente relevée");
            lines.Add(Loc.F("Aucune vente {0} relevée sur {1} dans la période : un prix affiché ne prouve rien.", Quality(hq), scope.HomeName));
        }
        else
        {
            var irregular = MarketAnalysis.Irregular(weekly, now);
            var steady = stats.Stability is null or <= 0.15 && stats.Dispersion <= 0.35 ? Loc.T("prix stable")
                : stats.Stability is null or <= 0.3 && stats.Dispersion <= 0.7 ? Loc.T("prix plutôt stable") : Loc.T("prix volatil");
            var rhythm = stats.UnitsPerDay >= 5 ? Loc.T("très liquide") : stats.UnitsPerDay >= 1 ? Loc.T("liquide") : stats.UnitsPerDay >= 0.3 ? Loc.T("lent") : Loc.T("très lent");
            verdict = irregular is null ? Loc.F("{0}, {1}", rhythm, steady) : Loc.F("{0} mais irrégulier ({1}), {2}", rhythm, irregular, steady);
            lines.Add(Loc.F("Ventes : {0} vente(s), {1} unités · {2} vente(s)/jour, {3} unité(s)/jour · {4} jour(s) avec au moins une vente · dernière {5}", stats.Sales, Gil.Number(stats.Units), MarketAnalysis.Rate(stats.SalesPerDay), MarketAnalysis.Rate(stats.UnitsPerDay), stats.ActiveDays, MarketAnalysis.Ago(stats.Last, now)));
            lines.Add(Loc.F("Prix pratiqués : de {0} à {1} · médiane {2} · moitié centrale entre {3} et {4} (dispersion {5})", Gil.Format(stats.Min), Gil.Format(stats.Max), Gil.Format(stats.Median), Gil.Format(stats.P25), Gil.Format(stats.P75), MarketAnalysis.Percent(stats.Dispersion)));
            lines.Add(stats.RecentMedian is { } recent
                ? Loc.F("Stabilité : médiane des 48 dernières heures {0}, soit {1} d’écart avec la médiane de la période", Gil.Format(recent), MarketAnalysis.Percent(stats.Stability ?? 0))
                : Loc.T("Stabilité : trop peu de ventes dans les 48 dernières heures pour comparer."));
            if (queueUnits > 0 && stats.UnitsPerDay > 0)
                lines.Add(Loc.F("File d’attente : {0} unité(s) en vente (annonces vues), soit ≈ {1} de ventes au rythme actuel.", Gil.Number(queueUnits), MarketAnalysis.Days(queueUnits / stats.UnitsPerDay)));
        }
        lines.Add(Loc.F("Verdict (estimé, prudent) : {0}.", verdict));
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
