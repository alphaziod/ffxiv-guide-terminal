// Tests of the `compagnie` command: rank, promotion conditions, seals, squadron, best purchases.

using GuideFFXIVTerminal;

internal static class CompagnieModuleTests
{
    internal static void Run(GameCatalog catalog)
    {
        var now = new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);
        var activities = new ActivitySnapshot { Currencies = new Dictionary<uint, int> { [20] = 12_345 }, GrandCompanySealCap = 45_000, SquadronMembers = 4 };
        var squadron = new CompagnieSnapshot(now.AddHours(2), null, 1, 0);
        // Maelstrom, rank 7: the next promotion (rank 8) has a quest and seal requirement in the sheet.
        var character = new TestCharacter
        {
            Company = 1, CompanyRank = 7, Snapshot = activities, ModuleData = squadron, HomeWorld = 33,
            Levels = new() { [8] = 50, [16] = 70 },
        };
        var reply = Expect.Show(Expect.Run(catalog, character, "compagnie", now: now), "compagnie");
        Expect.That(reply.Ok && reply.Lines[0].StartsWith("Le Maelstrom — grade 7") && reply.Lines[0].Contains("détecté"), "compagnie : grade actuel : " + Expect.Text(reply));
        Expect.That(reply.Lines.Any(line => line.StartsWith($"Sceaux : {Gil.Number(12_345)} / {Gil.Number(45_000)} (plafond détecté)")), "compagnie : sceaux et plafond du grade 7 (détecté) : " + Expect.Text(reply));
        Expect.That(reply.Lines.Any(line => line.StartsWith("Prochaine promotion") && line.Contains("grade 8")), "compagnie : prochaine promotion");
        Expect.That(reply.Lines.Any(line => line.Contains($"Sceaux : {Gil.Number(9_000)} requis") && line.Contains("suffisant")), "compagnie : sceaux requis comparés (9 000 ≤ 12 345)");
        Expect.That(reply.Lines.Any(line => line.Contains("Opération Dzemael (Maelstrom)") && line.Contains("à faire")), "compagnie : quête de promotion de la compagnie choisie");
        Expect.That(reply.Lines.Any(line => line.Contains("Escadron (4 membres)")) && reply.Lines.Any(line => line.Contains("Mission « Patrouille urbaine » : en cours")), "compagnie : escadron : " + Expect.Text(reply));
        Expect.That(reply.Lines.Any(line => line.StartsWith("Approvisionnement (niveau 70")), "compagnie : récompenses d’approvisionnement au meilleur niveau");
        Expect.That(reply.Lines.Any(line => line.Contains("prix du marché indisponibles")), "compagnie : sans marché, le dit");
        Expect.That(reply.Data is not null, "compagnie : Data");

        // Quest done, seals missing, squadron mission finished.
        var poor = new TestCharacter
        {
            Company = 2, CompanyRank = 8, CompletedQuests = new HashSet<uint> { 66665, 66668 },
            Snapshot = new ActivitySnapshot { Currencies = new Dictionary<uint, int> { [21] = 1_000 } },
            ModuleData = new CompagnieSnapshot(now.AddHours(-1), now.AddHours(1), 1, 2),
        };
        var second = Expect.Show(Expect.Run(catalog, poor, "compagnie", now: now), "compagnie (grade 8, Deux Vipères)");
        Expect.That(second.Lines.Any(line => line.Contains($"Sceaux : {Gil.Number(10_000)} requis") && line.Contains($"il manque {Gil.Number(9_000)}")), "compagnie : sceaux manquants : " + Expect.Text(second));
        Expect.That(second.Lines.Any(line => line.Contains("Opération Val d'Aurum (Deux Vipères)") && line.Contains("terminée")), "compagnie : quête terminée");
        Expect.That(second.Lines.Any(line => line.Contains("Journal de chasse : rang 2") && line.Contains("non lu")), "compagnie : journal de chasse non lu");
        Expect.That(second.Lines.Any(line => line.Contains("Mission « Patrouille urbaine » : terminée")) && second.Lines.Any(line => line.Contains("Entraînement") && line.Contains("en cours")), "compagnie : minuteries de l’escadron");

        // Market prices for seal purchases: priced and ranked by gil per seal.
        var items = catalog.Sheet<Lumina.Excel.Sheets.Item>();
        var offers = EconomyGuide.Exchanges(catalog).ByCurrency[20].Where(offer => TradeGuide.IsTradable(items.GetRow(offer.ItemId))).Take(30).ToArray();
        var prices = offers.ToDictionary(offer => (offer.ItemId, false),
            offer => new MarketPrice(offer.ItemId, false, 1000 + offer.ItemId % 7 * 100, 1000, 1000, 5, null, null, 5, now));
        var priced = Expect.Show(Expect.Run(catalog, character, "compagnie", market: new FixedMarket(prices), now: now), "compagnie (marché)");
        Expect.That(priced.Lines.Any(line => line.StartsWith("Meilleurs achats de sceaux")) && priced.Lines.Any(line => line.Contains("par sceau")), "compagnie : meilleurs achats chiffrés : " + Expect.Text(priced));

        var none = Expect.Run(catalog, new TestCharacter { Company = 0 }, "compagnie");
        Expect.That(!none.Ok && none.Lines[0].Contains("aucune Grande Compagnie"), "compagnie : sans compagnie");
        var unknown = Expect.Run(catalog, new TestCharacter(), "compagnie");
        Expect.That(!unknown.Ok && unknown.Lines[0].Contains("non lue"), "compagnie : compagnie non lue");
        var unreadSquadron = Expect.Run(catalog, new TestCharacter { Company = 3, CompanyRank = 1 }, "compagnie");
        Expect.That(unreadSquadron.Lines.Any(line => line.Contains("Escadron") && line.Contains("non lus")) && unreadSquadron.Lines.Any(line => line.StartsWith("Sceaux (")), "compagnie : escadron et sceaux non lus");
        Console.WriteLine("Module compagnie : vérifications réussies.");
    }
}
