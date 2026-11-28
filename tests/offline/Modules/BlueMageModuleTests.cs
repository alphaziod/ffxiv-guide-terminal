// Tests of `mage-bleu` with simulated snapshots.

using GuideFFXIVTerminal;

internal static class BlueMageModuleTests
{
    internal static void Run(GameCatalog catalog)
    {
        var spells = BlueSpellCatalog.For(catalog).All;
        Expect.That(spells.Count == 124 && spells.All(spell => spell.Name.Length > 0 && spell.Rank is >= 1 and <= 5), "124 sorts nommés : " + spells.Count);
        var typhon = spells.Single(spell => spell.Name == "Souffle nasal");
        Expect.That(typhon.Duty == "le Col du dragon" && typhon.Number == 25, "Souffle nasal : mission le Col du dragon");
        Expect.That(spells.Single(spell => spell.Name == "Mauvaise haleine").Zone == "Forêt centrale", "Mauvaise haleine : zone Forêt centrale");

        var learned = spells.Take(30).Select(spell => spell.Id).ToHashSet();
        var character = new TestCharacter { ModuleData = new BlueMageSnapshot(learned) };
        var summary = Expect.Run(catalog, character, "mage-bleu");
        Expect.That(summary.Lines[0].Contains($"30/{spells.Count}") && summary.Lines[0].Contains(CollectionsText.Percent(30, spells.Count)) && summary.Lines[0].Contains("détecté") && summary.Data is not null,
            "total et % : " + Expect.Text(summary));
        var missing = Expect.Run(catalog, character, "mage-bleu", "", new Dictionary<string, string> { ["manquants"] = "true" });
        Expect.That(!missing.Lines.Any(line => line.Contains(spells[0].Name + " [")) && missing.Lines.Any(line => line.Contains("[manquant]")) && missing.Lines.Count <= 30, "--manquants : " + Expect.Text(missing));
        var one = Expect.Run(catalog, character, "mage-bleu", "souffle nasal");
        Expect.That(one.Lines.Any(line => line.Contains("Où : mission « le Col du dragon »")) && one.Lines.Any(line => line.Contains("Source : Technique secrète de maître Typhon")), "détail d’un sort : " + Expect.Text(one));
        Expect.That(Expect.Run(catalog, character, "mage-bleu", "Col du dragon").Lines.Count(line => line.Contains("n°")) >= 3, "recherche par mission");
        Expect.That(!Expect.Run(catalog, character, "mage-bleu", "zzzqqq").Ok, "sort inconnu = erreur");
        var unread = Expect.Run(catalog, new TestCharacter(), "mage-bleu");
        Expect.That(unread.Lines[0].Contains("non lu"), "sans lecture : non lu");
        Expect.That(Expect.Run(catalog, new TestCharacter(), "mage-bleu", "", new Dictionary<string, string> { ["manquants"] = "true" }).Lines.Any(line => line.Contains("Impossible de dire")), "manquants sans lecture");
        if (Environment.GetEnvironmentVariable("SHOW_COLLECTIONS") is not null)
            foreach (var reply in new[] { summary, missing, one })
                Console.WriteLine(Expect.Text(reply).Replace(" | ", Environment.NewLine));
        Console.WriteLine("Mage bleu : vérifications OK.");
    }
}
