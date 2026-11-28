// Tests of `peche` with simulated snapshots.

using GuideFFXIVTerminal;

internal static class FishingModuleTests
{
    internal static void Run(GameCatalog catalog)
    {
        var all = FishCatalog.For(catalog).All;
        var line = all.Where(info => !info.Spear).ToArray();
        var spear = all.Where(info => info.Spear).ToArray();
        Expect.That(line.Length > 1000 && spear.Length > 250 && all.All(info => info.Name.Length > 0), $"poissons : {line.Length} ligne, {spear.Length} foëne");
        Expect.That(line.Any(info => info.Name == "Écrevisse" && info.Spots.Any(spot => spot.Name == "Veine" && spot.Coordinates is not null)), "Écrevisse : point Veine avec coordonnées");
        Expect.That(spear.Any(info => info.Name == "Mollusque de rubis" && info.Spots.Any(spot => spot.Zone.Length > 0)), "Mollusque de rubis localisé");

        var caught = line.Take(300).Select(info => info.LogId).ToHashSet();
        var speared = spear.Take(10).Select(info => info.LogId).ToHashSet();
        var character = new TestCharacter { ModuleData = new FishingSnapshot(caught, speared) };
        var summary = Expect.Run(catalog, character, "peche");
        Expect.That(summary.Lines[0].Contains($"300/{line.Length}") && summary.Lines[0].Contains($"10/{spear.Length}") && summary.Lines[0].Contains(CollectionsText.Percent(300, line.Length)) && summary.Lines[0].Contains("détecté")
            && summary.Lines.Any(line => line.Contains("non disponible dans les données du jeu")) && summary.Data is not null, "totaux et % : " + Expect.Text(summary));

        var wanted = line.First(info => !caught.Contains(info.LogId) && info.Spots.Count > 0 && info.Spots[0].Zone.Length > 0);
        var byFish = Expect.Run(catalog, character, "peche", wanted.Name);
        Expect.That(byFish.Lines.Any(row => row.Contains(wanted.Name) && row.Contains("manquant")) && byFish.Lines.Any(row => row.Contains("Conditions horaires et météo : non disponible")), "poisson : " + Expect.Text(byFish));
        var zone = wanted.Spots[0].Zone;
        var byZone = Expect.Run(catalog, character, "peche", zone, new Dictionary<string, string> { ["manquants"] = "true" });
        Expect.That(byZone.Ok && !byZone.Lines.Any(row => row.Contains("[pêché]")) && byZone.Lines.Any(row => row.Contains(wanted.Name)), "zone --manquants : " + Expect.Text(byZone));
        Expect.That(Expect.Run(catalog, character, "peche", "", new Dictionary<string, string> { ["manquants"] = "true" }).Lines.Count <= 40, "liste plafonnée");

        var map = new RecordingMap();
        var mapped = Expect.Run(catalog, character, "peche", zone, new Dictionary<string, string> { ["carte"] = "true", ["manquants"] = "true" }, map: map);
        Expect.That(map.Pins.Count > 0 && map.Pins.Count <= 12 && mapped.Lines.Any(row => row.StartsWith("Carte :")), "--carte pose des marqueurs : " + Expect.Text(mapped));
        Expect.That(!Expect.Run(catalog, character, "peche", "zzzqqq").Ok, "inconnu = erreur");
        var unread = Expect.Run(catalog, new TestCharacter(), "peche");
        Expect.That(unread.Lines[0].Contains("non lu"), "sans lecture : non lu : " + Expect.Text(unread));
        Expect.That(Expect.Run(catalog, new TestCharacter { ModuleData = new FishingSnapshot(null, null) }, "peche").Lines[0].Contains("non lu"), "lecture échouée : non lu");

        if (Environment.GetEnvironmentVariable("SHOW_COLLECTIONS") is not null)
            foreach (var reply in new[] { summary, byFish, byZone })
                Console.WriteLine(Expect.Text(reply).Replace(" | ", Environment.NewLine));
        Console.WriteLine("Pêche : vérifications OK.");
    }
}
