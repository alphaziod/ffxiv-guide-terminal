// historique / progression: records, comparisons, periods, one store per character.

using GuideFFXIVTerminal;

internal static class HistoryModuleTests
{
    internal static void Run(GameCatalog catalog)
    {
        var folder = Path.Combine(Path.GetTempPath(), "guide-historique-" + Guid.NewGuid().ToString("N"));
        try
        {
            var start = new DateTimeOffset(2026, 11, 20, 10, 0, 0, TimeSpan.Zero);
            var unread = Expect.Run(catalog, new TestCharacter { Key = "" }, "progression", now: start, storage: folder);
            Expect.That(!unread.Ok && Expect.Text(unread).Contains("Personnage non lu") && !Directory.Exists(Path.Combine(folder, "historique", "inconnu")),
                "historique : personnage non lu, rien n'est écrit sous « inconnu »");
            var first = new TestCharacter
            {
                Key = "aaaa000000000001",
                CompletedQuests = new HashSet<uint> { 65575 },
                Levels = new() { [19] = 50, [24] = 30 },
                Reputations = new() { [1] = (1, 10) },
            };
            var reply = Expect.Run(catalog, first, "progression", now: start, storage: folder);
            Expect.That(reply.Ok && reply.Lines[0].StartsWith("Premier relevé"), "le premier relevé ne compare rien : " + Expect.Text(reply));

            var later = new TestCharacter
            {
                Key = first.Key,
                CompletedQuests = new HashSet<uint> { 65575, 65621 },
                Levels = new() { [19] = 52, [24] = 30 },
                Reputations = new() { [1] = (2, 0) },
            };
            reply = Expect.Run(catalog, later, "progression", now: start.AddHours(3), storage: folder);
            var text = Expect.Text(reply);
            Expect.That(reply.Lines[0].Contains("depuis le dernier relevé"), "progression compare au dernier relevé : " + text);
            Expect.That(text.Contains("Quêtes : +1 terminée") && text.Contains("Une visite s'impose"), "la quête terminée est nommée en français : " + text);
            Expect.That(text.Contains("50 → 52 (+2)"), "la montée de niveau est calculée : " + text);
            Expect.That(text.Contains("rang 1 → 2"), "le changement de rang est montré : " + text);
            Expect.That(text.Contains("Non comparé : collections"), "ce qui n’a pas été lu est signalé : " + text);

            // Another character never sees the first one's records.
            var other = new TestCharacter { Key = "bbbb000000000002", CompletedQuests = new HashSet<uint> { 65575 } };
            reply = Expect.Run(catalog, other, "progression", now: start.AddHours(4), storage: folder);
            Expect.That(reply.Lines[0].StartsWith("Premier relevé"), "chaque personnage a son propre historique : " + Expect.Text(reply));

            // A quick second run replaces the latest record but keeps the first one of the day.
            Expect.Run(catalog, later, "historique", now: start.AddHours(3).AddMinutes(10), storage: folder);
            var files = Directory.GetFiles(Path.Combine(folder, "historique", first.Key), "*.json");
            Expect.That(files.Length == 2, $"un relevé rapproché remplace le précédent sans perdre le premier du jour ({files.Length} fichiers)");

            // Periods: "aujourd'hui" uses the last record before local midnight.
            reply = Expect.Run(catalog, later, "progression", "aujourd'hui", now: start.AddDays(1).AddHours(2), storage: folder);
            Expect.That(reply.Lines[0].Contains("aujourd’hui") && reply.Lines[0].Contains("rien n’a changé"), "aujourd’hui part de la veille au soir : " + Expect.Text(reply));
            reply = Expect.Run(catalog, later, "progression", "semaine", now: start.AddDays(2), storage: folder);
            Expect.That(Expect.Text(reply).Contains("Quêtes : +1") && Expect.Text(reply).Contains("plus ancien relevé"), "semaine remonte au plus ancien relevé et le dit : " + Expect.Text(reply));
            reply = Expect.Run(catalog, later, "historique", now: start.AddDays(2), storage: folder);
            Expect.That(reply.Ok && reply.Lines[0].Contains("relevé(s)") && reply.Data is not null, "historique liste les relevés avec un JSON");
            Console.WriteLine("Historique de progression : 11 vérifications OK.");
        }
        finally
        {
            if (Directory.Exists(folder))
                Directory.Delete(folder, true);
        }
    }
}
