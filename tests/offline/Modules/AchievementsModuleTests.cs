// Tests of `hauts-faits` with simulated snapshots.

using GuideFFXIVTerminal;

internal static class AchievementsModuleTests
{
    internal static void Run(GameCatalog catalog)
    {
        var all = AchievementCatalog.For(catalog).Obtainable.ToArray();
        Expect.That(all.Length > 1000 && all.All(info => info.Name.Length > 0 && info.CategoryName.Length > 0), "hauts faits obtenables nommés : " + all.Length);

        // Not loaded: say how to make it readable, never a number.
        var unloaded = new TestCharacter { ModuleData = new AchievementSnapshot(false, null, false, null, null) };
        var unread = Expect.Run(catalog, unloaded, "hauts-faits");
        Expect.That(unread.Ok && unread.Lines[0].Contains("non lu") && unread.Lines[0].Contains("ouvre la fenêtre des hauts faits"), "liste non chargée : " + Expect.Text(unread));
        Expect.That(Expect.Run(catalog, new TestCharacter(), "hauts-faits").Lines[0].Contains("non lu"), "pas de lecture : non lu");

        // 100 first achievements done, a composite one with 1 of its parts done.
        var composite = all.First(info => info.Type == 2 && info.Data.Count(id => id > 0) >= 2);
        var parts = composite.Data.Where(id => id > 0).ToArray();
        var complete = all.Take(100).Select(info => info.Id).Where(id => id != composite.Id && !parts.Skip(1).Contains(id)).ToHashSet();
        complete.Add(parts[0]);
        var minionKind = CollectionCatalog.For(catalog).Kinds.Single(kind => kind.Key == "mini-familiers");
        var snapshot = new AchievementSnapshot(true, complete, true, new HashSet<uint>(),
            new CollectionSnapshot(new Dictionary<string, IReadOnlySet<uint>> { ["mini-familiers"] = minionKind.Entries.Take(48).Select(entry => entry.Id).ToHashSet() }));
        var character = new TestCharacter { ModuleData = snapshot };
        var done = all.Count(info => complete.Contains(info.Id));
        var summary = Expect.Run(catalog, character, "hauts-faits");
        Expect.That(summary.Lines[0].Contains($"{CollectionsText.Count(done)}/{CollectionsText.Count(all.Length)}") && summary.Lines[0].Contains(CollectionsText.Percent(done, all.Length)) && summary.Lines[0].Contains("détecté"),
            "progression globale : " + Expect.Text(summary));
        Expect.That(summary.Data is not null && summary.Lines.Count > 3, "JSON et catégories");

        var category = all[0].CategoryName;
        var scoped = Expect.Run(catalog, character, "hauts-faits", category);
        Expect.That(scoped.Ok && scoped.Lines.Any(line => line.StartsWith("À faire") || line.Contains("100 %")) && scoped.Lines[0].Contains(category), "catégorie : " + Expect.Text(scoped));
        Expect.That(!Expect.Run(catalog, character, "hauts-faits", "zzzqqq").Ok, "catégorie inconnue = erreur");

        var near = Expect.Run(catalog, character, "hauts-faits", "proches");
        Expect.That(near.Lines.Any(line => line.Contains("Collectionneur de mascottes I") && line.Contains("48/50") && line.Contains("reste 2")), "proche : mascottes 48/50 : " + Expect.Text(near));
        var nearComposite = Expect.Run(catalog, character, "hauts-faits", composite.CategoryName + " proches");
        Expect.That(nearComposite.Lines.Any(line => line.Contains(composite.Name) && line.Contains($"1/{parts.Length} hauts faits")), "proche : haut fait composé : " + Expect.Text(nearComposite));
        var nearOption = Expect.Run(catalog, character, "hauts-faits", "", TestOptions("proches"));
        Expect.That(nearOption.Lines.Any(line => line.Contains("Collectionneur de mascottes I")), "--proches en option");
        var noCounters = Expect.Run(catalog, new TestCharacter { ModuleData = new AchievementSnapshot(true, new HashSet<uint>(), false, null, null) }, "hauts-faits", "proches");
        Expect.That(!noCounters.Lines.Any(line => line.Contains("mascottes")), "sans collections lues, pas de proximité inventée : " + Expect.Text(noCounters));

        var rewards = Expect.Run(catalog, character, "hauts-faits", "recompenses");
        Expect.That(rewards.Lines.Any(line => line.Contains("titre «")) && rewards.Lines.Any(line => line.Contains("objet «")), "récompenses titre et objet : " + Expect.Text(rewards));
        Expect.That(rewards.Lines.Any(line => line.Contains("titre non obtenu, détecté")), "titres lus");
        var rewardsNoTitles = Expect.Run(catalog, new TestCharacter { ModuleData = new AchievementSnapshot(true, complete, false, null, null) }, "hauts-faits", "recompenses");
        Expect.That(rewardsNoTitles.Lines.Any(line => line.Contains("ouvre la fenêtre des titres")), "liste des titres non chargée : " + Expect.Text(rewardsNoTitles));

        if (Environment.GetEnvironmentVariable("SHOW_COLLECTIONS") is not null)
            foreach (var reply in new[] { summary, scoped, near, rewards })
                Console.WriteLine(Expect.Text(reply).Replace(" | ", Environment.NewLine));
        Console.WriteLine("Hauts faits : vérifications OK.");
    }

    private static Dictionary<string, string> TestOptions(params string[] flags) => flags.ToDictionary(flag => flag, _ => "true");
}
