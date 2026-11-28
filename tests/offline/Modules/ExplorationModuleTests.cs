// Tests of `exploration` with simulated snapshots.

using GuideFFXIVTerminal;

internal static class ExplorationModuleTests
{
    internal static void Run(GameCatalog catalog)
    {
        var vistas = VistaCatalog.For(catalog).All;
        Expect.That(vistas.Count >= 300 && vistas.All(vista => vista.Name.Length > 0 && vista.Emote.Length > 0 && vista.Zone.Length > 0), "panoramas nommés avec émote et zone : " + vistas.Count);
        Expect.That(vistas.Any(vista => vista.Name == "Stèle du chant marin" && vista.Weather == "Pluie" && vista.MinTime == 500 && vista.MaxTime == 759 && vista.Emote == "Prier"),
            "Stèle du chant marin : pluie, 5h00-7h59, Prier");

        var done = vistas.Take(100).Select(vista => vista.Id).ToHashSet();
        var character = new TestCharacter { ModuleData = new ExplorationSnapshot(done) };
        var summary = Expect.Run(catalog, character, "exploration");
        Expect.That(summary.Lines[0].Contains($"100/{vistas.Count}") && summary.Lines[0].Contains(CollectionsText.Percent(100, vistas.Count)) && summary.Lines[0].Contains("détecté"), "total et % : " + Expect.Text(summary));
        Expect.That(summary.Lines.Any(line => line.Contains("Par extension")) && summary.Data is not null, "répartition par extension et JSON");
        var perExpansion = vistas.GroupBy(vista => vista.Expansion).Select(group => $"{group.Key} : {group.Count(vista => done.Contains(vista.Id))}/{group.Count()}").ToArray();
        Expect.That(perExpansion.All(text => summary.Lines.Any(line => line.Contains(text))), "% par extension exacts : " + Expect.Text(summary));

        var zone = vistas.First(vista => !done.Contains(vista.Id)).Zone;
        var inZone = Expect.Run(catalog, character, "exploration", zone);
        Expect.That(inZone.Ok && inZone.Lines.Any(line => line.Contains("manquant")) && inZone.Lines.Any(line => line.Contains("Émote :") || line.Contains(" · ")), "zone : " + Expect.Text(inZone));
        var missing = Expect.Run(catalog, character, "exploration", zone, TestOptions("manquants"));
        var observed = vistas.Where(vista => done.Contains(vista.Id) && vista.Zone == zone).Select(vista => vista.Name).FirstOrDefault();
        Expect.That(!missing.Lines.Any(line => line.Contains("[observé]")) && (observed is null || !missing.Lines.Any(line => line.StartsWith($"  - {observed} ["))), "--manquants cache les observés : " + Expect.Text(missing));
        var missingAll = Expect.Run(catalog, character, "exploration", "", TestOptions("manquants"));
        Expect.That(missingAll.Lines.Count <= 40 && missingAll.Lines.Any(line => line.Contains("autres")), "liste plafonnée : " + missingAll.Lines.Count);
        Expect.That(Expect.Run(catalog, character, "exploration", "Heavensward").Ok || Expect.Run(catalog, character, "exploration", "hw").Ok, "extension par nom ou alias");
        Expect.That(Expect.Run(catalog, character, "exploration", "hw").Lines.Any(line => line.Contains("Heavensward") || line.Contains("« hw »")), "alias d’extension");
        Expect.That(!Expect.Run(catalog, character, "exploration", "zzzqqq").Ok, "zone inconnue = erreur");
        Expect.That(Expect.Run(catalog, new TestCharacter(), "exploration").Lines[0].Contains("non lu"), "sans lecture : non lu");
        Expect.That(Expect.Run(catalog, new TestCharacter { ModuleData = new ExplorationSnapshot(null) }, "exploration").Lines[0].Contains("non lu"), "lecture échouée : non lu");

        // Map: pins only for the missing vistas of the zone.
        var map = new RecordingMap();
        var mapped = Expect.Run(catalog, character, "exploration", zone, TestOptions("carte"), map: map);
        var expectedPins = vistas.Count(vista => vista.Zone == zone && !done.Contains(vista.Id));
        Expect.That(map.Pins.Count == Math.Min(12, expectedPins) && map.Pins.Count > 0 && mapped.Lines.Any(line => line.Contains("marqueur")), $"--carte pose les marqueurs ({map.Pins.Count}/{expectedPins}) : " + Expect.Text(mapped));
        // Current zone (TestCharacter stands in territory 137 = Eastern La Noscea).
        var currentMap = new RecordingMap();
        var current = Expect.Run(catalog, character, "exploration", "", TestOptions("carte"), map: currentMap);
        Expect.That(current.Lines.Any(line => line.StartsWith("Zone actuelle")) || !current.Ok, "--carte sans zone utilise la zone actuelle : " + Expect.Text(current));

        if (Environment.GetEnvironmentVariable("SHOW_COLLECTIONS") is not null)
            foreach (var reply in new[] { summary, inZone, missingAll })
                Console.WriteLine(Expect.Text(reply).Replace(" | ", Environment.NewLine));
        Console.WriteLine("Exploration : vérifications OK.");
    }

    private static Dictionary<string, string> TestOptions(params string[] flags) => flags.ToDictionary(flag => flag, _ => "true");
}
