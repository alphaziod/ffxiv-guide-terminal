// Tests of `chocobo` with a simulated companion.

using GuideFFXIVTerminal;

internal static class ChocoboModuleTests
{
    internal static void Run(GameCatalog catalog)
    {
        var state = new ChocoboSnapshot(5, 100_000, 2, 3, 1_830, 4, new HashSet<uint> { 0, 1, 13 }, new HashSet<uint> { 3, 6 });
        var reply = Expect.Show(Expect.Run(catalog, new TestCharacter { ModuleData = state }, "chocobo"), "chocobo");
        Expect.That(reply.Ok && reply.Lines[0].Contains("rang 5/20") && reply.Lines[0].Contains("3 point(s) de compétence"), "chocobo : rang et points : " + Expect.Text(reply));
        Expect.That(reply.Lines.Any(line => line.Contains($"{Gil.Number(100_000)} / {Gil.Number(294_000)}") && line.Contains("34 %") && line.Contains($"il manque {Gil.Number(194_000)}")), "chocobo : expérience du rang 5 (294 000) : " + Expect.Text(reply));
        Expect.That(reply.Lines.Any(line => line.Contains("30 min 30 s")), "chocobo : temps restant");
        Expect.That(reply.Lines.Any(line => line.StartsWith("Nourriture préférée : Artichaut de Sylkis")), "chocobo : nourriture préférée (index 4) : " + Expect.Text(reply));
        Expect.That(reply.Lines.Any(line => line.StartsWith("Bardes : 2/")) && reply.Lines.Any(line => line.Contains("Harnachement du Maelstrom")), "chocobo : bardes débloquées");
        Expect.That(reply.Lines.Any(line => line.StartsWith("Ordres : Suivre, Attaquer")), "chocobo : ordres débloqués");
        Expect.That(reply.Lines.Any(line => line.StartsWith("Compétences apprises : non lisibles")), "chocobo : compétences non lisibles");
        Expect.That(reply.Data is not null, "chocobo : Data");

        var max = Expect.Run(catalog, new TestCharacter { ModuleData = new ChocoboSnapshot(20, 0, 0, 0, 0, 1, null, null) }, "chocobo");
        Expect.That(max.Lines.Any(line => line.Contains("rang maximum atteint")) && max.Lines.Any(line => line.StartsWith("Bardes : état non lisible")), "chocobo : rang maximum, bardes non lisibles");
        Expect.That(!Expect.Run(catalog, new TestCharacter(), "chocobo").Ok, "chocobo : non lu");
        Expect.That(!Expect.Run(catalog, new TestCharacter { ModuleData = new ChocoboSnapshot(0, 0, 0, 0, 0, 0, null, null) }, "chocobo").Ok, "chocobo : rang 0");
        Console.WriteLine("Module chocobo : vérifications réussies.");
    }
}
