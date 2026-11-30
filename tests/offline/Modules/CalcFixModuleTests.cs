// Calculation fixes of the second audit: `vente` never offers gear, seal alerts follow the rank cap and re-arm,
// the arbitrage plans a realistic share of the sales and a long queue lowers the resale price, the investment
// plan re-checks the risk after the budget re-pricing.

using GuideFFXIVTerminal;
using Lumina.Excel.Sheets;

internal static class CalcFixModuleTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);

    internal static void Run(GameCatalog catalog)
    {
        var items = catalog.Sheet<Item>();

        // ── point 3: `vente` leaves equipment to `nettoyage` ─────────────────────────────────────────────
        var gear = items.First(row => !row.Name.IsEmpty && TradeGuide.IsTradable(row) && row.EquipSlotCategory.RowId > 0 && row.PriceLow > 0);
        var plain = items.First(row => !row.Name.IsEmpty && TradeGuide.IsTradable(row) && row.EquipSlotCategory.RowId == 0 && row.PriceLow > 0 && row.RowId != gear.RowId);
        MarketPrice Rich(Item row) => new(row.RowId, false, 500_000, 500_000, 500_000, 10, null, null, 0, DateTimeOffset.UtcNow);
        var trader = new TestCharacter { HomeWorld = 33, Holdings = [new InventoryStack(gear.RowId, 1, false, "arsenal"), new InventoryStack(plain.RowId, 1, false, "sacs")] };
        var sale = Expect.Run(catalog, trader, "vente", "", new Dictionary<string, string>(), new FixedMarket(new() { [(gear.RowId, false)] = Rich(gear), [(plain.RowId, false)] = Rich(plain) }), now: Now);
        Expect.That(sale.Ok && !sale.Lines.Any(line => line.Contains($"[#{gear.RowId}]")) && sale.Lines.Any(line => line.Contains($"[#{plain.RowId}]"))
            && sale.Lines.Any(line => line.Contains("nettoyage")), "vente : l’équipement n’est jamais proposé (renvoi à nettoyage) : " + Expect.Text(sale));

        // ── point 6: seal alert = rank cap, then re-armed ────────────────────────────────────────────────
        List<Alert> Alerts(int company, int held, int cap)
        {
            var player = new TestCharacter { Key = "calc000000000001", Company = (uint)company, CompanyRank = 7, Levels = new() { [24] = 100 },
                Snapshot = new ActivitySnapshot { Currencies = new Dictionary<uint, int> { [20] = held }, GrandCompanySealCap = cap } };
            return (Expect.Run(catalog, player, "alertes", now: Now).Data as List<Alert>) ?? [];
        }
        var near = Alerts(1, 41_000, 45_000).Where(alert => alert.Kind == "plafond").ToArray();
        Expect.That(near.Length == 1 && near[0].Text.Contains("presque") && near[0].Text.Contains(Gil.Number(45_000)), "sceaux : alerte « presque au plafond » sur le plafond du grade, pas sur la taille de pile");
        var first = Alerts(1, 45_000, 45_000).Single(alert => alert.Kind == "plafond");
        Expect.That(first.Text.Contains("au plafond"), "sceaux : alerte « plein »");
        Expect.That(Alerts(1, 45_000, 45_000).Single(alert => alert.Kind == "plafond").Id == first.Id, "alerte inchangée tant que le plafond reste atteint (jamais répétée)");
        Expect.That(!Alerts(1, 1_000, 45_000).Any(alert => alert.Kind == "plafond"), "sous le seuil : plus d’alerte");
        Expect.That(Alerts(1, 45_000, 45_000).Single(alert => alert.Kind == "plafond").Id != first.Id, "sous le seuil puis de nouveau plein : nouvelle alerte (réarmée)");
        Expect.That(!Alerts(2, 45_000, 45_000).Any(alert => alert.Kind == "plafond"), "sceaux d’une autre compagnie : pas d’alerte");

        // ── point 7: realistic share of the sales, queue ahead lowers the resale price ───────────────────
        var worlds = catalog.Sheet<World>();
        var homeId = worlds.First(world => world.Name.ExtractText() == "Cerberus").RowId;
        var buyId = worlds.First(world => world.Name.ExtractText() == "Louisoix").RowId;
        MarketListing Listing(uint world, string name, double unit, int quantity, double? tax = 0) => new(world, name, unit, quantity, false, "Test", tax, Now);
        var sales = Enumerable.Range(0, 70).Select(index => new MarketSale("Cerberus", 1000, 1, false, Now - TimeSpan.FromHours(1 + index * 2.4))).ToList();   // 10 per day
        MarketBook Book(IEnumerable<MarketListing> listings) => new(100, "Cerberus", listings.OrderBy(listing => listing.Unit).ToArray(), sales.OrderByDescending(entry => entry.At).ToArray(),
            new Dictionary<uint, DateTimeOffset> { [homeId] = Now.AddHours(-1) }, Now, 0, 0, 0, 0);
        var settings = new ArbitrageSettings(homeId, 0.05, 0.15, 0, Now);
        var uploads = new Dictionary<uint, DateTimeOffset> { [buyId] = Now.AddHours(-1) };
        var capped = ArbitrageEngine.Evaluate(100, false, Book([Listing(homeId, "Cerberus", 1100, 5)]), [Listing(buyId, "Louisoix", 600, 9), Listing(buyId, "Louisoix", 600, 20)], uploads, settings).Result;
        Expect.That(capped is { Units: 9 }, $"10 ventes/jour × 30 % × 3 jours = 9 unités au plus (le lot de 20 est refusé) : {capped}");
        var clear = ArbitrageEngine.Evaluate(100, false, Book([Listing(homeId, "Cerberus", 1100, 5)]), [Listing(buyId, "Louisoix", 600, 9)], uploads, settings).Result!;
        var queued = ArbitrageEngine.Evaluate(100, false, Book([Listing(homeId, "Cerberus", 900, 300)]), [Listing(buyId, "Louisoix", 400, 9)], uploads, settings).Result!;
        Expect.That(Math.Abs(clear.SellReference - 1000) < 1e-6 && Math.Abs(queued.SellReference - 900 * 0.75) < 1e-6,
            $"une longue file devant soi décote le prix de revente (1000 → {clear.SellReference} ; file de 300 à 900 → {queued.SellReference})");

        // ── point 9: the plan re-checks the risk after the budget re-pricing ─────────────────────────────
        Expect.That(EconomieModule.KeepAfterBudget(clear with { Risk = "faible" }) && EconomieModule.KeepAfterBudget(clear with { Risk = "moyen" })
            && !EconomieModule.KeepAfterBudget(clear with { Risk = "élevé" }) && !EconomieModule.KeepAfterBudget(clear with { Units = 0 }), "investissement : risque élevé ou 0 unité écartés après le re-chiffrage");

        Console.WriteLine("Corrections de calcul : vérifications OK.");
    }
}
