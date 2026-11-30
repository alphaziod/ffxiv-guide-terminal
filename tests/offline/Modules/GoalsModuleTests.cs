// suivi (persistent goals) and alertes.

using GuideFFXIVTerminal;

internal static class GoalsModuleTests
{
    internal static void Run(GameCatalog catalog)
    {
        var folder = Path.Combine(Path.GetTempPath(), "guide-suivi-" + Guid.NewGuid().ToString("N"));
        try
        {
            var snapshot = new ActivitySnapshot
            {
                Currencies = new Dictionary<uint, int> { [1] = 2_000_000, [29] = 50_000 },
                Collections = new Dictionary<string, (int, int)> { ["Montures"] = (13, 356) },
                Roulettes = new Dictionary<uint, bool> { [1] = false },
                Retainers = [new RetainerState(90, 1, new DateTimeOffset(2026, 11, 28, 10, 0, 0, TimeSpan.Zero), 0, null)],
            };
            var player = new TestCharacter { Key = "goal000000000001", Snapshot = snapshot, Levels = new() { [39] = 86 } };
            var now = new DateTimeOffset(2026, 11, 28, 14, 30, 0, TimeSpan.Zero);
            GuideReply Suivi(string query) => Expect.Run(catalog, player, "suivi", query, now: now, storage: folder);

            var unreadGoal = Expect.Run(catalog, new TestCharacter { Key = "" }, "suivi", "ajoute gils 5", now: now, storage: folder);
            Expect.That(!unreadGoal.Ok && Expect.Text(unreadGoal).Contains("Personnage non lu") && !File.Exists(Path.Combine(folder, "suivi", "inconnu.json")),
                "suivi : personnage non lu, rien n'est écrit sous « inconnu »");
            Expect.That(Suivi("").Lines[0].StartsWith("Aucun objectif"), "sans objectif, la réponse explique comment en ajouter");
            Expect.That(Suivi("ajoute gils 1000000").Ok, "objectif de gils ajouté");
            Expect.That(Suivi("ajoute niveau faucheur 100").Ok, "objectif de niveau ajouté (nom du job en français)");
            Expect.That(Suivi("ajoute collection montures 50").Ok, "objectif de collection ajouté");
            Expect.That(Suivi("ajoute note farmer la monture de Zadnor").Ok, "note libre ajoutée");
            Expect.That(!Suivi("ajoute niveau inconnu 100").Ok, "un job inconnu est refusé");
            var list = Suivi("");
            var text = Expect.Text(list);
            Expect.That(text.Contains("1/3 atteints") && text.Contains("[fait] Gils") && text.Contains("86/100") && text.Contains("13/50") && text.Contains("[note]"),
                "la liste montre la progression réelle : " + text);
            Expect.That(File.Exists(Path.Combine(folder, "suivi", player.Key + ".json")), "les objectifs sont enregistrés par personnage");
            Expect.That(Expect.Run(catalog, new TestCharacter { Key = "goal000000000002", Snapshot = snapshot }, "suivi", storage: folder).Lines[0].StartsWith("Aucun objectif"),
                "un autre personnage ne voit pas ces objectifs");

            var alerts = Expect.Run(catalog, player, "alertes", now: now, storage: folder);
            text = Expect.Text(alerts);
            Expect.That(text.Contains("[servant]") && text.Contains("[reset]") && text.Contains("[objectif] Objectif atteint — Gils"),
                "les alertes viennent des données lues (servant fini, reset proche, objectif atteint) : " + text);
            Expect.That(alerts.Data is List<Alert> found && found.Select(alert => alert.Id).Distinct().Count() == found.Count, "chaque alerte a un identifiant unique");

            Expect.That(Suivi("retire 1").Ok && !Expect.Text(Suivi("")).Contains("Gils"), "un objectif se retire par son numéro");
            Console.WriteLine("Objectifs et alertes : 13 vérifications OK.");
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, true);
        }
    }
}
