// Tests of the `allies` command with simulated reputations and wallet.

using GuideFFXIVTerminal;

internal static class AlliesModuleTests
{
    internal static void Run(GameCatalog catalog)
    {
        // Sylphes (2): rank 2/4 with 100 points; Ixali (5): max rank would be 7, here rank 3.
        var character = new TestCharacter
        {
            Reputations = new() { [2] = (2, 100), [5] = (3, 40), [1] = (4, 0), [6] = (0, 0) },
            Snapshot = new ActivitySnapshot { TribeAllowances = 9, Currencies = new Dictionary<uint, int> { [21075] = 450 } },
        };
        var table = Expect.Show(Expect.Run(catalog, character, "allies"), "allies");
        Expect.That(table.Ok && table.Lines[0].StartsWith("Peuples alliés — 3 débloqués sur 20, 1 au rang maximum"), "allies : résumé du tableau : " + Expect.Text(table));
        Expect.That(table.Lines.Any(line => line.Contains("Sylphes") && line.Contains("rang 2/4") && line.Contains("100/360 pts") && line.Contains("450")), "allies : ligne Sylphes avec points et solde");
        Expect.That(table.Lines.Any(line => line.Contains("Amalj'aa") && line.Contains("rang maximum")), "allies : Amalj'aa au rang maximum");
        Expect.That(table.Lines.Any(line => line.Contains("Vanu Vanu") && line.Contains("pas encore débloqué")), "allies : peuple non débloqué");
        Expect.That(table.Data is not null && table.Lines.Count >= 22, "allies : une ligne par peuple et Data renseigné");

        var detail = Expect.Show(Expect.Run(catalog, character, "allies", "sylphes"), "allies sylphes");
        Expect.That(detail.Ok && detail.Lines[0].Contains("rang 2/4") && detail.Lines[0].Contains("100/360"), "allies sylphes : rang et points : " + Expect.Text(detail));
        Expect.That(detail.Lines.Any(line => line.Contains("il manque 260")), "allies sylphes : points manquants cohérents (360 - 100)");
        Expect.That(detail.Lines.Any(line => line.Contains("jour(s) avant le rang suivant") && line.Contains("estimé") && line.Contains("Hypothèse")), "allies sylphes : estimation marquée estimé avec hypothèse");
        Expect.That(detail.Lines.Any(line => line.StartsWith("Monnaie : Feuille dorée de Sylphe") && line.Contains("450")), "allies sylphes : solde de la monnaie");
        Expect.That(detail.Lines.Any(line => line.StartsWith("Vendeur ") && line.Contains("Feuilles dorées")), "allies sylphes : vendeur trouvé");
        Expect.That(detail.Lines.Any(line => line.StartsWith("Allocation du jour : 9")), "allies sylphes : allocation du jour");
        Expect.That(detail.Data is not null, "allies sylphes : Data");

        // Estimation arithmetic: 260 missing points, rank-2 quests give 14 points, 10 quests a day.
        Expect.That(detail.Lines.Any(line => line.Contains("≈ 2 jour(s)") && line.Contains("10 quêtes par jour") && line.Contains("14 points par quête")), "allies sylphes : ceil(260 / (14 × 10)) = 2 jours");

        // Wallet not read: says so instead of inventing a balance.
        var noWallet = Expect.Run(catalog, new TestCharacter { Reputations = new() { [2] = (2, 100) } }, "allies", "sylphes");
        Expect.That(noWallet.Lines.Any(line => line.Contains("solde non lu")), "allies sylphes : solde non lu sans portefeuille");

        var unknown = Expect.Run(catalog, character, "allies", "zzzz");
        Expect.That(!unknown.Ok, "allies : peuple inconnu refusé");
        var unread = Expect.Run(catalog, new TestCharacter(), "allies", "sylphes");
        Expect.That(unread.Lines[0].Contains("réputation non lue"), "allies : réputation non lue");
        var notUnlocked = Expect.Run(catalog, character, "allies", "vanu");
        Expect.That(notUnlocked.Lines[0].Contains("pas encore débloqué") && notUnlocked.Lines[0].Contains("[#67700]"), "allies vanu vanu : introduction indiquée : " + Expect.Text(notUnlocked));
        Console.WriteLine("Module allies : vérifications réussies.");
    }
}
