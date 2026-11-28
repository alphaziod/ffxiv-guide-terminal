// Tests of `mission` and `autour` on the real game sheets.

using System.Text.Json;
using GuideFFXIVTerminal;
using Lumina.Excel.Sheets;

internal static class ContenusModuleTests
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    internal static void Run(GameCatalog catalog)
    {
        MissionTests(catalog);
        AutourTests(catalog);
        Console.WriteLine("Contenus (mission, autour) : vérifications OK.");
    }

    private static JsonElement Json(GuideReply reply) => JsonSerializer.SerializeToElement(new { ok = reply.Ok, lines = reply.Lines, data = reply.Data }, Web).GetProperty("data");

    private static void MissionTests(GameCatalog catalog)
    {
        var duties = new Dictionary<uint, DutyState> { [4] = new(4, true, true) };
        var character = new TestCharacter { Snapshot = new ActivitySnapshot { Duties = duties } };
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var sastasha = Expect.Show(Expect.Run(catalog, character, "mission", "Sastasha"), "mission Sastasha");
        Console.WriteLine($"mission : premier appel {sw.ElapsedMilliseconds} ms");
        Expect.That(sastasha.Ok && sastasha.Data is MissionCard, "Sastasha : fiche unique : " + Expect.Text(sastasha));
    }

    private static void AutourTests(GameCatalog catalog)
    {
        var reply = Expect.Show(Expect.Run(catalog, new TestCharacter(), "autour", "Forêt centrale"), "autour Forêt centrale");
        Expect.That(reply.Ok, Expect.Text(reply));
    }
}
