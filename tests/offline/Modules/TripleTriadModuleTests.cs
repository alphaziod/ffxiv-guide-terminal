// Tests of `triple-triade` with simulated snapshots.

using GuideFFXIVTerminal;

internal static class TripleTriadModuleTests
{
    internal static void Run(GameCatalog catalog)
    {
        var index = TripleTriadIndex.For(catalog);
        var cards = CollectionCatalog.For(catalog).Kinds.Single(kind => kind.Key == "cartes");
        Expect.That(index.Opponents.Count >= 100 && index.Opponents.All(opponent => opponent.Name.Length > 0), "adversaires répertoriés : " + index.Opponents.Count);
        var roger = index.Opponents.Single(opponent => opponent.Name == "Roger" && opponent.Rewards.Length > 0);
        Expect.That(roger.Rewards.Select(index.CardName).Contains("morbol") && roger.Rewards.Select(index.CardName).Contains("pudding"), "récompenses de Roger : morbol, pudding");

        var owned = cards.Entries.Take(200).Select(entry => entry.Id).ToHashSet();
        var character = new TestCharacter { ModuleData = new CollectionSnapshot(new Dictionary<string, IReadOnlySet<uint>> { ["cartes"] = owned }) };
        var summary = Expect.Run(catalog, character, "triple-triade");
        Expect.That(summary.Lines[0].Contains($"200/{cards.Entries.Count}") && summary.Lines[0].Contains(CollectionsText.Percent(200, cards.Entries.Count)) && summary.Lines[0].Contains("détecté") && summary.Data is not null,
            "total et % : " + Expect.Text(summary));

        var npc = Expect.Run(catalog, character, "triple-triade", "Roger");
        Expect.That(npc.Lines.Any(line => line.StartsWith("Roger — ")) && npc.Lines.Any(line => line.Contains("Mise :") && line.Contains("règles")) && npc.Lines.Any(line => line.Contains("Récompenses possibles") && line.Contains("morbol")),
            "fiche d’un adversaire : " + Expect.Text(npc));

        var cardName = cards.Entries[250].Name;
        var card = Expect.Run(catalog, character, "triple-triade", cardName);
        Expect.That(card.Lines.Any(line => line.StartsWith(cardName) && line.Contains("manquante (détecté)")) && card.Lines.Any(line => line.Contains("garanti") || line.Contains("dépend") || line.Contains("inconnue") || line.Contains("récompense")),
            "fiche d’une carte manquante : " + Expect.Text(card));

        var missing = Expect.Run(catalog, character, "triple-triade", "", new Dictionary<string, string> { ["manquants"] = "true" });
        Expect.That(missing.Lines.Any(line => line.StartsWith($"Cartes manquantes : {cards.Entries.Count - 200}")) && missing.Lines.Count <= 32 && !missing.Lines.Any(line => line.StartsWith($"  - {cards.Entries[0].Name} —")), "--manquants : " + Expect.Text(missing));
        Expect.That(!Expect.Run(catalog, character, "triple-triade", "zzzqqq").Ok, "inconnu = erreur");
        Expect.That(Expect.Run(catalog, new TestCharacter(), "triple-triade").Lines[0].Contains("non lu"), "sans lecture : non lu");
        if (Environment.GetEnvironmentVariable("SHOW_COLLECTIONS") is not null)
            foreach (var reply in new[] { summary, npc, card, missing })
                Console.WriteLine(Expect.Text(reply).Replace(" | ", Environment.NewLine));
        Console.WriteLine("Triple Triade : vérifications OK.");
    }
}
