// Tests of `compagnons`: levels unread, live and cached; unlocked Trust duties.

using GuideFFXIVTerminal;

internal static class CompagnonsModuleTests
{
    internal static void Run(GameCatalog catalog)
    {
        LocalCache<CompagnonsCacheFile>.ClearMemory();
        var now = new DateTimeOffset(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);
        var unread = Expect.Show(Expect.Run(catalog, new TestCharacter { Key = "trust-none-00000", ModuleData = new CompagnonsSnapshot(null) }, "compagnons"), "compagnons (non lu)");
        Expect.That(unread.Ok && unread.Lines[0].StartsWith("Compagnons de mission — ") && unread.Lines.Any(line => line.Contains("non lu : ouvre la fenêtre")), "compagnons : niveaux non lus : " + Expect.Text(unread));
        Expect.That(unread.Lines.Any(line => line.Contains("A Realm Reborn :")) && unread.Lines.Any(line => line.Contains("Heavensward :")), "compagnons : décompte par extension");

        var members = new List<TrustMember> { new(1, "Alisaie", 80, 1_000, 5_000, 25), new(2, "Thancred", 90, 0, 0, 20) };
        var live = new TestCharacter { Key = "trust-live-0000", ModuleData = new CompagnonsSnapshot(members) };
        var shown = Expect.Show(Expect.Run(catalog, live, "compagnons", now: now), "compagnons");
        Expect.That(shown.Lines.Any(line => line.Contains("Compagnons (2) · niveaux · détecté")) && shown.Lines.Any(line => line.Contains("Alisaie — niveau 80") && line.Contains($"{Gil.Number(1_000)}/{Gil.Number(5_000)} px"))
            && shown.Lines.Any(line => line.Contains("Thancred — niveau 90") && line.Contains("niveau maximal")), "compagnons : niveaux lus : " + Expect.Text(shown));
        // Cached later, the duty list of an expansion.
        var later = Expect.Show(Expect.Run(catalog, new TestCharacter { Key = "trust-live-0000", ModuleData = new CompagnonsSnapshot(null) }, "compagnons", "Heavensward", now: now.AddDays(1)), "compagnons Heavensward");
        Expect.That(later.Lines.Any(line => line.Contains("niveaux · en cache (relevé il y a 1 j)")) && later.Lines.Count > 5 && later.Lines.Any(line => line.Contains("débloquée")), "compagnons : cache et liste d’extension : " + Expect.Text(later));
        Expect.That(shown.Data is not null, "compagnons : Data");
        Expect.That(Expect.Run(catalog, live, "compagnons", "zzzqq", now: now).Lines.Any(line => line.StartsWith("Aucune mission")), "compagnons : requête sans résultat");
        LocalCache<CompagnonsCacheFile>.ClearMemory();
        Console.WriteLine("Module compagnons : vérifications réussies.");
    }
}
