// Offline tests of the economy module (prix, liquidite, arbitrage, investissement, vendeur, farmgils, economie).
// A fake multi-world market replaces Universalis: no test touches the Internet.

using GuideFFXIVTerminal;
using Lumina.Excel.Sheets;

/// <summary>Scripted Universalis: books per (scope, item), aggregated prices, a switch to simulate an outage.</summary>
sealed class FakeMarketData : IMarketData
{
    internal Dictionary<(uint, bool), MarketPrice> Aggregated { get; } = [];
    internal Dictionary<(string, uint), MarketBook> Book { get; } = [];
    internal Dictionary<(string, uint), MarketBook> Sales { get; } = [];
    internal bool Down { get; set; }
    internal int Requests { get; private set; }
    internal (double, string?) Tax { get; set; } = (0.05, null);
    internal List<MarketDataCenter> Centers { get; } = [];

    public IReadOnlyList<MarketDataCenter> DataCenters() => Centers;

    public (double Rate, string? City) TaxRate(uint worldId) => Tax;

    public IReadOnlyDictionary<(uint Item, bool Hq), MarketPrice> Prices(IReadOnlyCollection<uint> itemIds, uint worldId)
    {
        Requests++;
        if (Down)
            throw new HttpRequestException("hors ligne");
        return Aggregated.Where(entry => itemIds.Contains(entry.Key.Item1)).ToDictionary(entry => entry.Key, entry => entry.Value);
    }

    public IReadOnlyDictionary<uint, MarketBook> Books(string scope, IReadOnlyCollection<uint> itemIds, int listings = 20, int entries = 20)
    {
        Requests++;
        if (Down)
            throw new HttpRequestException("hors ligne");
        return itemIds.Where(id => Book.ContainsKey((scope, id))).ToDictionary(id => id, id => Book[(scope, id)]);
    }

    public IReadOnlyDictionary<uint, MarketBook> History(string scope, IReadOnlyCollection<uint> itemIds, int entries = 200, TimeSpan? within = null)
    {
        Requests++;
        if (Down)
            throw new HttpRequestException("hors ligne");
        return itemIds.Where(id => Sales.ContainsKey((scope, id))).ToDictionary(id => id, id => Sales[(scope, id)]);
    }
}

internal static class EconomieModuleTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);

    /// <summary>Regular sales: <paramref name="perDay"/> sales every day for <paramref name="days"/> days, the latest one hour ago.</summary>
    private static List<MarketSale> RegularSales(string world, double price, int perDay, int days, bool hq = false)
    {
        var sales = new List<MarketSale>();
        for (var day = 0; day < days; day++)
            for (var index = 0; index < perDay; index++)
                sales.Add(new MarketSale(world, price, 1, hq, Now - TimeSpan.FromHours(1 + day * 24 + Math.Min(1.0, 22.0 / perDay) * index)));
        return sales;
    }

    private static MarketBook BookOf(uint item, string scope, IEnumerable<MarketListing> listings, IEnumerable<MarketSale> sales, Dictionary<uint, DateTimeOffset> uploads) =>
        new(item, scope, listings.OrderBy(listing => listing.Unit).ToArray(), sales.OrderByDescending(sale => sale.At).ToArray(), uploads, uploads.Values.DefaultIfEmpty(Now).Max(), 0, 0, 0, 0);

    private static MarketListing Listing(uint worldId, string world, double unit, int quantity, double? tax, bool hq = false) =>
        new(worldId, world, unit, quantity, hq, "Test", tax, Now);

    internal static void Run(GameCatalog catalog)
    {
        var worlds = catalog.Sheet<World>();
        var homeId = worlds.First(world => world.Name.ExtractText() == "Cerberus").RowId;
        uint Id(string name) => worlds.First(world => world.Name.ExtractText() == name).RowId;
        MarketDataCenter[] centers =
        [
            new("Chaos", "Europe", new[] { "Cerberus", "Louisoix", "Moogle", "Omega", "Phantom", "Ragnarok", "Spriggan" }.Select(Id).ToArray()),
            new("Light", "Europe", new[] { "Alpha", "Lich", "Odin", "Phoenix", "Raiden", "Shiva", "Twintania", "Zodiark" }.Select(Id).ToArray()),
            new("Elemental", "Japan", [Id("Aegis")]),
        ];
        var scope = WorldScope.Resolve(catalog, homeId, centers)!;
        var approximate = WorldScope.Resolve(catalog, Id("Odin"))!;
        Expect.That(approximate.Approximate && approximate.DcWorlds.Count > 8, "sans liste Universalis, le centre est approximatif et le dit");

        // ── worlds: same data center (visit) and region (travel), from the sheets ─────────────────────────
        Expect.That(scope.DcName == "Chaos" && scope.RegionName == "Europe", $"Cerberus : centre Chaos, région Europe ({scope.DcName}, {scope.RegionName})");
        Expect.That(scope.DcWorlds.Count == 7 && scope.DcWorlds.Contains(homeId) && scope.RegionWorlds.Count >= 15 && scope.RegionWorlds.IsSupersetOf(scope.DcWorlds),
            $"les mondes accessibles viennent des tables ({scope.DcWorlds.Count} / {scope.RegionWorlds.Count})");
        var dcWorld = scope.DcWorlds.First(world => world != homeId);
        var farWorld = scope.RegionWorlds.First(world => !scope.DcWorlds.Contains(world));

        // ── pure maths ────────────────────────────────────────────────────────────────────────────────────
        Expect.That(MarketAnalysis.Median([5, 1, 3]) == 3 && MarketAnalysis.Median([1, 2, 3, 4]) == 2.5, "médiane exacte");
        var steady = MarketAnalysis.Analyze(RegularSales("Cerberus", 1000, 3, 7), false, Now, TimeSpan.FromDays(7), 100);
        Expect.That(steady.Sales == 21 && Math.Abs(steady.UnitsPerDay - 3) < 1e-9 && steady.Median == 1000 && steady.Dispersion == 0 && steady.Stability == 0,
            $"statistiques de ventes : {steady}");
        Expect.That(MarketAnalysis.Irregular(steady, Now) is null, "des ventes régulières sont acceptées");
        Expect.That(MarketAnalysis.Irregular(MarketAnalysis.Analyze(RegularSales("Cerberus", 1000, 1, 2), false, Now, TimeSpan.FromDays(7), 100), Now) is { } rare && rare.Contains("rares"),
            "2 ventes en 7 jours : trop rare");
        var old = RegularSales("Cerberus", 1000, 2, 5).Select(sale => sale with { At = sale.At - TimeSpan.FromDays(4) }).ToList();
        Expect.That(MarketAnalysis.Irregular(MarketAnalysis.Analyze(old, false, Now, TimeSpan.FromDays(7), 100), Now) is { } silent && silent.Contains("depuis"),
            "aucune vente depuis plusieurs jours : écarté");
        Expect.That(MarketAnalysis.Irregular(MarketAnalysis.Analyze([], false, Now, TimeSpan.FromDays(7), 100), Now) == "aucune vente récente", "aucune vente = aucun prix fiable");
        // A full history answer only covers the days it reaches back: 100 sales in 1 day = 100 per day, not 100 / 7.
        var burst = Enumerable.Range(0, 100).Select(index => new MarketSale("Cerberus", 10, 1, false, Now - TimeSpan.FromMinutes(index * 14))).ToArray();
        Expect.That(MarketAnalysis.Analyze(burst, false, Now, TimeSpan.FromDays(7), 100).SalesPerDay > 90, "la fenêtre réelle est celle de l’historique renvoyé quand il est plein");
        var spread = MarketAnalysis.Analyze(new[] { 100.0, 100, 100, 100, 1000 }.Select((price, index) => new MarketSale("c", price, 1, false, Now - TimeSpan.FromHours(index * 30 + 1))), false, Now, TimeSpan.FromDays(7), 100);
        Expect.That(spread.Median == 100 && spread.Max == 1000, "la médiane ignore une vente aberrante");

        // ── arbitrage engine ──────────────────────────────────────────────────────────────────────────────
        var home = BookOf(100, "Cerberus", [Listing(homeId, "Cerberus", 1100, 10, 550)], RegularSales("Cerberus", 1000, 30, 7), new() { [homeId] = Now.AddHours(-1) });
        var settings = new ArbitrageSettings(homeId, 0.05, 0.15, 0, Now);
        var buyUploads = new Dictionary<uint, DateTimeOffset> { [dcWorld] = Now.AddHours(-2), [farWorld] = Now.AddHours(-3) };
        MarketListing[] offers = [Listing(dcWorld, "Louisoix", 600, 9, 270), Listing(farWorld, "Odin", 550, 9, null)];
        var good = ArbitrageEngine.Evaluate(100, false, home, offers, buyUploads, settings).Result;
        // 3 units/day × 3 days = 9 units. Odin: 550 + 5 % estimated tax = 577.5 per unit; resale min(median 1000, cheapest 1100) × 0.95 = 950.
        Expect.That(good is not null && good.BuyWorld == "Odin" && good.Units == 9 && Math.Abs(good.Cost - 9 * 577.5) < 1e-6 && Math.Abs(good.Revenue - 9 * 950) < 1e-6
            && Math.Abs(good.Profit - 9 * (950 - 577.5)) < 1e-6 && Math.Abs(good.Margin - (950 - 577.5) / 577.5) < 1e-9, $"bénéfice net d’un arbitrage : {good}");
        var louisoix = ArbitrageEngine.Evaluate(100, false, home, [offers[0]], buyUploads, settings).Result;
        // Louisoix: tax 270 on 9 units = 30 per unit (field of the listing) → 630 per unit.
        Expect.That(louisoix is not null && Math.Abs(louisoix.Cost - 9 * 630) < 1e-6 && Math.Abs(louisoix.BuyTax - 270) < 1e-6 && Math.Abs(louisoix.Profit - (9 * 950 - 9 * 630)) < 1e-6,
            $"la taxe d’achat de l’annonce est comptée : {louisoix}");
        Expect.That(ArbitrageEngine.Evaluate(100, false, home, [offers[0]], buyUploads, settings with { SellTax = 0.03 }).Result!.Revenue > louisoix!.Revenue, "une taxe de vente plus basse augmente le revenu");
        Expect.That(ArbitrageEngine.Evaluate(100, false, home, [Listing(dcWorld, "Louisoix", 600, 2, 60), Listing(dcWorld, "Louisoix", 600, 7, 210)], buyUploads, settings with { Budget = 1300 }).Result is { Units: 2 }, "le budget saute le lot qu’il ne couvre pas (1 300 → lot de 2 × 630, lot de 7 sauté)");
        // Whole listings only: 25 + 99 units with max 114 (127 per day × 30 % × 3 days) is never cut to 114.
        var busy = BookOf(100, "Cerberus", [Listing(homeId, "Cerberus", 1100, 10, 550)], RegularSales("Cerberus", 1000, 127, 7), new() { [homeId] = Now.AddHours(-1) });
        var lots = ArbitrageEngine.Evaluate(100, false, busy, [Listing(dcWorld, "Louisoix", 600, 25, 750), Listing(dcWorld, "Louisoix", 610, 99, 2970)], buyUploads, settings).Result;
        Expect.That(lots is { Units: 99 } && Math.Abs(lots.Cost - 99 * 640) < 1e-6, $"25 + 99 dépasse 114 : la meilleure combinaison de lots entiers est le lot de 99 seul, jamais 114 coupé : {lots}");
        // Best combination, not first fit: 10 + 30 + 60 all fit 114 units but not the 60 000 budget → 30 + 60 (90 units).
        var combo = ArbitrageEngine.Evaluate(100, false, busy, [Listing(dcWorld, "Louisoix", 600, 10, 300), Listing(dcWorld, "Louisoix", 601, 30, 901.5), Listing(dcWorld, "Louisoix", 602, 60, 1806)], buyUploads, settings with { Budget = 60000 }).Result;
        Expect.That(combo is { Units: 90 }, $"meilleure combinaison de lots entiers sous le budget (30 + 60) : {combo}");
        var whole = ArbitrageEngine.Evaluate(100, false, busy, [Listing(dcWorld, "Louisoix", 610, 99, 2970)], buyUploads, settings).Result;
        Expect.That(whole is { Units: 99 } && Math.Abs(whole.Cost - 99 * 640) < 1e-6, $"une annonce de 99 est achetée entière : {whole}");
        Expect.That(ArbitrageEngine.Evaluate(100, false, busy, [Listing(dcWorld, "Louisoix", 600, 25, 750), Listing(dcWorld, "Louisoix", 610, 99, 2970)], buyUploads, settings with { Budget = 20000 }).Result is { Units: 25 },
            "budget insuffisant pour le lot de 99 : lot sauté, lot de 25 gardé");
        Expect.That(ArbitrageEngine.Evaluate(100, false, home, [Listing(dcWorld, "Louisoix", 900, 50, null)], buyUploads, settings).Rejection!.Contains("marge"), "marge insuffisante : rejeté");
        Expect.That(ArbitrageEngine.Evaluate(100, false, home, [Listing(dcWorld, "Louisoix", 600, 50, 0, hq: true)], buyUploads, settings).Rejection is not null, "la qualité HQ n’est pas mélangée à la NQ");
        var noSales = BookOf(100, "Cerberus", [Listing(homeId, "Cerberus", 5_000_000, 1, null)], [], new() { [homeId] = Now });
        Expect.That(ArbitrageEngine.Evaluate(100, false, noSales, offers, buyUploads, settings).Rejection == "aucune vente récente", "un prix affiché sans aucune vente est rejeté");
        var fewSales = BookOf(100, "Cerberus", [], RegularSales("Cerberus", 1000, 1, 2), new() { [homeId] = Now });
        Expect.That(ArbitrageEngine.Evaluate(100, false, fewSales, offers, buyUploads, settings).Rejection!.Contains("rares"), "des ventes trop rares sont rejetées");
        var staleHome = BookOf(100, "Cerberus", [], RegularSales("Cerberus", 1000, 3, 7), new() { [homeId] = Now.AddHours(-30) });
        Expect.That(ArbitrageEngine.Evaluate(100, false, staleHome, offers, buyUploads, settings).Rejection!.Contains("anciennes"), "données du monde d’origine trop anciennes : rejeté");
        var staleBuy = new Dictionary<uint, DateTimeOffset> { [dcWorld] = Now.AddHours(-40), [farWorld] = Now.AddHours(-40) };
        Expect.That(ArbitrageEngine.Evaluate(100, false, home, offers, staleBuy, settings).Rejection!.Contains("anciennes"), "annonces d’achat trop anciennes : rejeté");
        var aging = ArbitrageEngine.Evaluate(100, false, home, offers, new Dictionary<uint, DateTimeOffset> { [dcWorld] = Now.AddHours(-10), [farWorld] = Now.AddHours(-10) }, settings).Result!;
        Expect.That(aging.RiskNotes.Any(note => note.Contains("anciennes")) && aging.RiskNotes.Count > good!.RiskNotes.Count, "des relevés de plus de 6 h augmentent le risque");
        var wide = BookOf(100, "Cerberus", [], RegularSales("Cerberus", 1000, 30, 7).Select((sale, index) => sale with { Unit = index % 2 == 0 ? 400 : 1600 }), new() { [homeId] = Now });
        Expect.That(ArbitrageEngine.Evaluate(100, false, wide, [Listing(dcWorld, "Louisoix", 100, 9, 0)], buyUploads, settings).Result!.RiskNotes.Any(note => note.Contains("dispers")), "la dispersion des prix est un risque");

        // ── commands over the fake market ─────────────────────────────────────────────────────────────────
        var pool = ArbitragePool.Ids(catalog);
        Expect.That(pool.Length > 100 && pool.Length <= ArbitragePool.Size && pool.Distinct().Count() == pool.Length, $"un ensemble de candidats plafonné et sans doublon ({pool.Length})");
        uint a = pool[0], b = pool[1], c = pool[2];
        string NameOf(uint id) => catalog.Sheet<Item>().GetRow(id).Name.ExtractText();
        var fake = new FakeMarketData();
        fake.Centers.AddRange(centers);
        MarketPrice Aggregate(uint id) => new(id, false, 1100, 1000, 1000, 3, 600, 900, 20, Now.AddHours(-1))
        { DcListingWorld = dcWorld, RegionListing = 550, RegionListingWorld = farWorld, RegionAverage = 800, RegionVelocity = 40 };
        foreach (var id in new[] { a, b, c })
            fake.Aggregated[(id, false)] = Aggregate(id);
        void Stock(uint id, IEnumerable<MarketSale> sales, DateTimeOffset buyUpload)
        {
            fake.Book[(scope.HomeName, id)] = BookOf(id, scope.HomeName, [Listing(homeId, scope.HomeName, 1100, 10, 550)], sales, new() { [homeId] = Now.AddHours(-1) });
            fake.Book[(scope.DcName, id)] = BookOf(id, scope.DcName, [Listing(dcWorld, scope.DisplayName(dcWorld), 600, 9, 270)], [], new() { [dcWorld] = buyUpload });
            fake.Book[(scope.RegionName!, id)] = BookOf(id, scope.RegionName!, [Listing(farWorld, scope.DisplayName(farWorld), 550, 9, null)], [], new() { [farWorld] = buyUpload });
            fake.Sales[(scope.HomeName, id)] = BookOf(id, scope.HomeName, [], sales, new() { [homeId] = Now.AddHours(-1) });
        }
        Stock(a, RegularSales(scope.HomeName, 1000, 30, 7), Now.AddHours(-2));      // reliable
        Stock(b, [], Now.AddHours(-2));                                             // cheap elsewhere, nobody buys it at home
        Stock(c, RegularSales(scope.HomeName, 1000, 30, 7), Now.AddHours(-40));     // reliable sales, stale purchase data
        var player = new TestCharacter { HomeWorld = homeId };
        IReadOnlyDictionary<string, string> Options(params (string, string)[] pairs) => pairs.ToDictionary(pair => pair.Item1, pair => pair.Item2);

        var arbitrage = Expect.Run(catalog, player, "arbitrage", "", market: fake, now: Now);
        var listed = arbitrage.Lines.Where(line => line.Length > 2 && char.IsDigit(line[0])).ToArray();
        Expect.That(arbitrage.Ok && listed.Length == 1 && listed[0].Contains(NameOf(a)) && !arbitrage.Lines.Any(line => line.Contains(NameOf(b)) && char.IsDigit(line[0])),
            "arbitrage ne garde que l’objet aux ventes régulières : " + Expect.Text(arbitrage));
        Expect.That(arbitrage.Lines.Any(line => line.StartsWith("Méthode :")) && arbitrage.Lines.Any(line => line.Contains("1 × ventes irrégulières ou absentes")) && arbitrage.Lines.Any(line => line.Contains("1 × données trop anciennes")),
            "arbitrage explique sa méthode et les rejets : " + Expect.Text(arbitrage));
        Expect.That(arbitrage.Lines.Any(line => line.Contains("estimé")) && arbitrage.Lines.Any(line => line.StartsWith("Frais comptés")) && arbitrage.Data is not null, "arbitrage dit estimé, détaille les taxes et fournit Data");
        Expect.That(listed[0].Contains(scope.DisplayName(farWorld)) && arbitrage.Lines.Any(line => line.Contains("ventes régulières") && line.Contains("risque") && line.Contains("relevés")), "arbitrage nomme le monde d’achat et le risque : " + listed[0]);
        var limited = Expect.Run(catalog, player, "arbitrage", "", Options(("budget", "1300"), ("marge", "20")), fake, now: Now);
        Expect.That(limited.Ok && limited.Lines[0].Contains("20 %") && limited.Lines[0].Contains("budget"), "arbitrage lit --budget et --marge : " + Expect.Text(limited));
        Expect.That(!Expect.Run(catalog, player, "arbitrage", "", Options(("marge", "abc")), fake, now: Now).Ok, "une marge illisible est refusée");
        Expect.That(!Expect.Run(catalog, player, "arbitrage", "", Options(("budget", "beaucoup")), fake, now: Now).Ok, "un budget illisible est refusé");

        var invest = Expect.Run(catalog, player, "investissement", "100000", market: fake, now: Now);
        Expect.That(invest.Ok && invest.Lines[0].StartsWith("Investissement de") && invest.Lines.Any(line => line.Contains(NameOf(a)) && char.IsDigit(line.TrimStart()[0])) && invest.Lines.Any(line => line.Contains("écarts dans le temps")),
            "investissement propose l’objet fiable et dit ses limites : " + Expect.Text(invest));
        var spent = invest.Data!.GetType().GetProperty("investi")!.GetValue(invest.Data) as double?;
        Expect.That(spent is > 0 and <= 100000, $"investissement respecte le budget ({spent})");
        Expect.That(!Expect.Run(catalog, player, "investissement", "12", market: fake, now: Now).Ok && !Expect.Run(catalog, player, "investissement", "", market: fake, now: Now).Ok, "un budget absent ou trop petit est refusé");
        Expect.That(Expect.Run(catalog, player, "investissement", "2m", market: fake, now: Now).Ok, "2m = 2 000 000 gils");
        // Capped at 40 % of the budget per item: with 5 000 gils, nothing above 2 000 on one object.
        var small = Expect.Run(catalog, player, "investissement", "5000", market: fake, now: Now);
        Expect.That(small.Data!.GetType().GetProperty("investi")!.GetValue(small.Data) is double investedSmall && investedSmall <= 5000, "petit budget respecté");

        // prix
        var price = Expect.Run(catalog, player, "prix", $"#{a}", market: fake, now: Now);
        Expect.That(price.Ok && price.Lines.Any(line => line.Contains(Gil.Format(1100))) && price.Lines.Any(line => line.Contains(scope.DisplayName(dcWorld)) && line.Contains(Gil.Format(600)))
            && price.Lines.Any(line => line.Contains(scope.DisplayName(farWorld))) && price.Lines.Any(line => line.Contains("taxe de vente 5 %")) && price.Lines.Any(line => line.Contains("lots")),
            "prix montre le monde, les autres mondes, les lots et la taxe : " + Expect.Text(price));
        Expect.That(price.Lines.Any(line => line.Contains("ventes (7 j)")) && price.Lines.Any(line => line.Contains("relevé il y a 1 h")), "prix montre ventes récentes et ancienneté : " + Expect.Text(price));
        Expect.That(price.Lines.Any(line => line.StartsWith("Achat :") && line.Contains("tax")), "prix explique la taxe d’achat");
        var noSalesPrice = Expect.Run(catalog, player, "prix", $"#{b}", market: fake, now: Now);
        Expect.That(noSalesPrice.Lines.Any(line => line.Contains("aucune vente") && line.Contains("pas fiable")), "un prix sans vente est signalé non fiable : " + Expect.Text(noSalesPrice));
        Expect.That(!Expect.Run(catalog, player, "prix", $"#{a}", Options(("hq", "true")), fake, now: Now).Ok == !catalog.Sheet<Item>().GetRow(a).CanBeHq, "--hq exige un objet qui peut être HQ");
        Expect.That(!Expect.Run(catalog, player, "prix", "zzzqqqxx", market: fake, now: Now).Ok && !Expect.Run(catalog, player, "prix", "", market: fake, now: Now).Ok, "objet inconnu ou absent : erreur");
        fake.Down = true;
        var down = Expect.Run(catalog, player, "prix", $"#{a}", market: fake, now: Now);
        Expect.That(!down.Ok && down.Lines.Any(line => line.Contains("injoignable")), "Universalis indisponible : message clair, sans plantage : " + Expect.Text(down));
        Expect.That(!Expect.Run(catalog, player, "arbitrage", "", market: fake, now: Now).Ok && !Expect.Run(catalog, player, "liquidite", $"#{a}", market: fake, now: Now).Ok, "arbitrage et liquidité gèrent aussi la panne");
        fake.Down = false;
        Expect.That(!Expect.Run(catalog, player, "prix", $"#{a}", market: new FixedMarket([])).Ok, "sans client multi-mondes, `prix` le dit");
        Expect.That(!Expect.Run(catalog, new TestCharacter(), "prix", $"#{a}", market: fake).Ok, "sans monde d’origine, `prix` le dit");

        // liquidite
        var liquidity = Expect.Run(catalog, player, "liquidite", $"#{a}", market: fake, now: Now);
        Expect.That(liquidity.Ok && liquidity.Lines.Any(line => line.StartsWith("Verdict (estimé, prudent)") && line.Contains("liquide")) && liquidity.Lines.Any(line => line.StartsWith("Prix pratiqués"))
            && liquidity.Lines.Any(line => line.StartsWith("Stabilité")) && liquidity.Lines.Any(line => line.Contains("15 unité(s)/jour")), "liquidite : fréquence, prix, stabilité, verdict : " + Expect.Text(liquidity));
        var illiquid = Expect.Run(catalog, player, "liquidite", $"#{b}", market: fake, now: Now);
        Expect.That(illiquid.Ok && illiquid.Lines.Any(line => line.Contains("illiquide")), "liquidite : aucune vente = illiquide : " + Expect.Text(illiquid));

        // vendeur
        var shopItem = catalog.Sources.ShopItems.Select(group => catalog.Sheet<Item>().GetRowOrDefault(group.Key)).OfType<Item>()
            .First(item => item.PriceMid >= 50 && TradeGuide.IsTradable(item) && catalog.Sources.ShopItems[item.RowId].Any(row => catalog.Sources.NpcsByShop[row.RowId].Any(npc => catalog.Sources.NpcLevels[npc].Any())));
        MarketPrice Listed(double listing) => new(shopItem.RowId, false, listing, listing, listing, 2, null, null, 0, Now);
        var cheaper = Expect.Run(catalog, player, "vendeur", $"#{shopItem.RowId}", market: new FixedMarket(new() { [(shopItem.RowId, false)] = Listed(shopItem.PriceMid * 3.0) }), now: Now);
        Expect.That(cheaper.Ok && cheaper.Lines[0].Contains("moins cher chez le PNJ") && cheaper.Lines.Any(line => line == "Vendeurs (PNJ) :") && cheaper.Lines.Any(line => line.Contains("éthérite") || line.Contains("X ")),
            "vendeur : moins cher chez le PNJ, avec le lieu et l’éthérite : " + Expect.Text(cheaper));
        var dearer = Expect.Run(catalog, player, "vendeur", $"#{shopItem.RowId}", market: new FixedMarket(new() { [(shopItem.RowId, false)] = Listed(Math.Max(1, shopItem.PriceMid / 2.0)) }), now: Now);
        Expect.That(dearer.Ok && dearer.Lines[0].Contains("pas plus cher au marché"), "vendeur : le marché peut être moins cher : " + Expect.Text(dearer));
        Expect.That(Expect.Run(catalog, player, "vendeur", $"#{a}", market: fake, now: Now) is { Ok: true } unsold && (unsold.Lines[0].Contains("aucun PNJ") || unsold.Lines.Any(line => line == "Vendeurs (PNJ) :")), "vendeur : un objet sans PNJ le dit");

        // farmgils
        var everything = catalog.Graph.Quests.Keys.ToHashSet();
        var farmer = new TestCharacter { Levels = new() { [24] = 100, [16] = 100, [8] = 100 }, Expansion = 5, Company = 2, HomeWorld = homeId, CompletedQuests = everything, Snapshot = new ActivitySnapshot() };
        string[] Labels = ["La plus rentable :", "La plus simple :", "Entre les deux :"];
        string[] Methods(GuideReply reply) => reply.Lines.Where(line => Labels.Append("La plus rentable et la plus simple :").Any(label => line.StartsWith("  " + label, StringComparison.Ordinal))).ToArray();
        var all = Expect.Run(catalog, farmer, "farmgils", "", market: fake, now: Now);
        Expect.That(all.Ok && Methods(all).Length >= 2 && all.Lines.Contains("== Sans métier ==") && all.Lines.Contains("== Avec métier ==") && all.Data is not null,
            "farmgils : sections sans métier et avec métier : " + Expect.Text(all));
        var firstSection = all.Lines.SkipWhile(line => line != "== Sans métier ==").Skip(1).TakeWhile(line => !line.StartsWith("==", StringComparison.Ordinal)).ToArray();
        var firstMethods = firstSection.Where(line => Labels.Any(label => line.StartsWith("  " + label, StringComparison.Ordinal)) || line.StartsWith("  La plus rentable et la plus simple :", StringComparison.Ordinal)).ToArray();
        Expect.That(firstMethods.Length is >= 1 and <= 3 && firstMethods.Select(line => line.Split(" : ")[1].Split(" · ")[0]).Distinct().Count() == firstMethods.Length, "sans métier : au plus 3 lignes, jamais deux fois la même méthode : " + Expect.Text(all));
        Expect.That(Methods(all).All(line => line.Contains("effort")) && all.Lines.Count(line => line.StartsWith("      Activer : ffxiv-guide farm ")) == all.Lines.Count(line => line == "      Pour aller vite :"),
            "chaque méthode donne l’effort, les étapes et la commande d’activation");
        var stepsPerMethod = all.Lines.SkipWhile(line => line != "      Pour aller vite :").Skip(1).TakeWhile(line => line.StartsWith("        ", StringComparison.Ordinal)).Count();
        Expect.That(stepsPerMethod is >= 3 and <= 5, "3 à 5 étapes : " + stepsPerMethod);
        var noCraft = Expect.Run(catalog, farmer, "farmgils", "", Options(("sans-craft", "true")), fake, now: Now);
        Expect.That(noCraft.Ok && !noCraft.Lines.Any(line => line.StartsWith("-- " + catalog.Sheet<ClassJob>().GetRow(8).Name.ExtractText(), StringComparison.Ordinal)) && all.Lines.Any(line => line.StartsWith("-- " + catalog.Sheet<ClassJob>().GetRow(8).Name.ExtractText(), StringComparison.Ordinal)), "--sans-craft retire les artisans");
        var noLuck = Expect.Run(catalog, farmer, "farmgils", "", Options(("sans-luck", "true")), fake, now: Now);
        Expect.That(noLuck.Ok && Methods(noLuck).Length > 0 && Methods(noLuck).All(line => !line.Contains("[") || !line.Contains("· hasard ·")) && !noLuck.Lines.Any(line => line.Contains("· hasard ·")), "--sans-luck retire le hasard");
        var soloOnly = Expect.Run(catalog, farmer, "farmgils", "", Options(("solo", "true")), fake, now: Now);
        Expect.That(soloOnly.Ok && !soloOnly.Lines.Any(line => line.Contains("Cartes au trésor et donjons")), "--solo retire ce qui demande un groupe");
        var desync = Expect.Run(catalog, farmer, "farmgils", "", Options(("desync", "true")), fake, now: Now);
        Expect.That(desync.Ok && Methods(desync).Length == 0 && desync.Lines.Count(line => line.StartsWith("    - ", StringComparison.Ordinal) && line.Contains("désynchronisé")) == 2 && desync.Lines.Any(line => line.Contains("Pistes non vérifiées")) && !desync.Lines.Contains("== Avec métier =="), "--desync : pistes non chiffrées listées à part, jamais classées ; ne garde que le désynchronisé : " + Expect.Text(desync));

        // 3 labels: deterministic rule
        FarmChoice Choice(string name, double perHour, int effort) => new(name, perHour, effort, 1, "", "", "", FarmGilsPlans.For("x-" + name, name));
        var picked = FarmGilsRules.Pick([Choice("a", 1000, 8), Choice("b", 100, 1), Choice("c", 500, 2), Choice("d", 400, 4)])!;
        Expect.That(picked.Best.Name == "a" && picked.Simplest.Name == "b" && picked.Middle.Name == "c", "règle des étiquettes : rentable=a, simple=b, entre les deux=c (500/2 > 400/4)");
        Expect.That(FarmGilsRules.Pick([Choice("b", 200, 2), Choice("a", 200, 2)]) is { Best.Name: "a", Simplest: null, Middle.Name: "b", BestIsSimplest: true }, "2 choix : deux étiquettes distinctes, jamais la même méthode deux fois");
        Expect.That(FarmGilsRules.Pick([Choice("a", 200, 2)]) is { Best.Name: "a", Simplest: null, Middle: null }, "1 choix : une seule étiquette");
        var threeAll = FarmGilsRules.Pick([Choice("a", 300, 1), Choice("b", 200, 2), Choice("c", 100, 3)])!;
        Expect.That(new[] { threeAll.Best, threeAll.Simplest, threeAll.Middle }.OfType<FarmChoice>().Select(choice => choice.Name).Distinct().Count() == (threeAll.Simplest is null ? 2 : 3), "jamais deux fois la même méthode sur 3 choix");
        Expect.That(FarmGilsRules.Pick([]) is null, "aucune méthode : pas d’étiquette");

        // avec métier: a crafter above the threshold is priced, one below is ignored
        var jobMarket = new FakeMarketData();
        var jobRecipes = catalog.Sheet<Recipe>().Where(recipe => recipe.CraftType.RowId == 0 && recipe.ItemResult.RowId > 0 && recipe.SecretRecipeBook.RowId == 0 && !recipe.IsExpert
            && recipe.RecipeLevelTable.ValueNullable is { ClassJobLevel: > 75 and <= 90 } && TradeGuide.IsTradable(catalog.Sheet<Item>().GetRow(recipe.ItemResult.RowId))).GroupBy(recipe => recipe.ItemResult.RowId).Select(group => group.First()).Take(6).ToArray();
        for (var index = 0; index < jobRecipes.Length; index++)
        {
            var recipe = jobRecipes[index];
            jobMarket.Aggregated[(recipe.ItemResult.RowId, false)] = new(recipe.ItemResult.RowId, false, 9000 + index * 1000, 9000 + index * 1000, 9000, 4 + index, null, null, 0, Now);
            foreach (var ingredient in recipe.Ingredient.Where(entry => entry.RowId is > 0 and < uint.MaxValue))
                jobMarket.Aggregated[(ingredient.RowId, false)] = new(ingredient.RowId, false, 50, 50, 50, 20, 50, 50, 20, Now);
        }
        var crafter = new TestCharacter { Levels = new() { [8] = 90, [9] = 30 }, Expansion = 5, Company = 2, HomeWorld = homeId, CompletedQuests = everything, Snapshot = new ActivitySnapshot() };
        var withJob = Expect.Run(catalog, crafter, "farmgils", "", market: jobMarket, now: Now);
        var jobSection = withJob.Lines.SkipWhile(line => line != "== Avec métier ==").ToArray();
        Expect.That(jobRecipes.Length >= 3 && withJob.Ok && jobSection.Any(line => line.StartsWith("-- ", StringComparison.Ordinal) && line.Contains("niv. 90")), "artisan niv. 90 : sous-section : " + Expect.Text(withJob));
        var craftLines = jobSection.TakeWhile(line => !line.StartsWith("Métiers ignorés", StringComparison.Ordinal)).ToArray();
        Expect.That(Labels.All(label => craftLines.Count(line => line.StartsWith("  " + label, StringComparison.Ordinal)) == 1) && craftLines.Any(line => line.Contains("(estimé)")) && craftLines.Any(line => line.Contains("Activer : ffxiv-guide farm craft-")),
            "artisan : 3 étiquettes, « estimé », id craft-… : " + string.Join("\n", craftLines));
        Expect.That(jobSection.Any(line => line.StartsWith("Métiers ignorés (niveau sous 50)", StringComparison.Ordinal) && line.Contains("niv. 30")) && jobSection.Count(line => line.StartsWith("-- ", StringComparison.Ordinal)) == 1,
            "artisan niv. 30 ignoré et signalé : " + string.Join("\n", jobSection));
        Expect.That(jobMarket.Requests <= 6, "appels Universalis bornés : " + jobMarket.Requests);

        Expect.That(!Expect.Run(catalog, new TestCharacter { HomeWorld = homeId }, "farmgils", "", market: fake).Ok, "farmgils exige la lecture des activités");

        // economie: unlock conditions and real quantities
        var exchanges = EconomyGuide.Exchanges(catalog).ByCurrency.SelectMany(group => group)
            .Where(exchange => exchange.UnlockQuest > 0 && !exchange.Seasonal && exchange.Currency is < 19 or > 22 && !exchange.Vendor.Contains("grade") && exchange.Cost is > 0 and < 100_000
                && TradeGuide.IsTradable(catalog.Sheet<Item>().GetRow(exchange.ItemId)) && catalog.Sheet<Item>().GetRowOrDefault(exchange.Currency) is { } currency && currency.ItemUICategory.RowId is 63 or 100)
            .FirstOrDefault();
        if (exchanges is not null)
        {
            var wallet = new ActivitySnapshot { Currencies = new Dictionary<uint, int> { [1] = 5000, [exchanges.Currency] = exchanges.Cost * 3 } };
            var marketOne = new FixedMarket(new() { [(exchanges.ItemId, false)] = new(exchanges.ItemId, false, 5000, 4800, 4900, 12, null, null, 30, Now.AddHours(-2)) });
            var locked = Expect.Run(catalog, new TestCharacter { HomeWorld = homeId, Snapshot = wallet, Company = 2 }, "economie", "", market: marketOne, now: Now);
            Expect.That(locked.Ok && locked.Lines.Any(line => line.Contains("boutique non débloquée")) && !locked.Lines.Any(line => line.Contains("→ " + catalog.Sheet<Item>().GetRow(exchanges.ItemId).Name.ExtractText())),
                "economie ignore une boutique dont la quête n’est pas terminée : " + Expect.Text(locked));
            var open = Expect.Run(catalog, new TestCharacter { HomeWorld = homeId, Snapshot = wallet, Company = 2, CompletedQuests = new HashSet<uint> { exchanges.UnlockQuest } }, "economie", "", market: marketOne, now: Now);
            Expect.That(open.Ok && open.Lines.Any(line => line.Contains("→ " + catalog.Sheet<Item>().GetRow(exchanges.ItemId).Name.ExtractText())),
                "economie propose l’échange une fois la quête terminée : " + Expect.Text(open));
        }
        Console.WriteLine("Économie : prix multi-mondes, liquidité, arbitrage, investissement, vendeur et pistes de gils vérifiés.");
    }
}
