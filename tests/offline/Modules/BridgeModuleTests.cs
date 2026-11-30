// TerminalBridge: a request is never replayed, even when its reply could not be written.

using System.Text.Json;
using GuideFFXIVTerminal;

internal static class BridgeModuleTests
{
    internal static void Run(GameCatalog catalog)
    {
        var folder = Path.Combine(Path.GetTempPath(), "guide-bridge-" + Guid.NewGuid().ToString("N"));
        try
        {
            using var bridge = new TerminalBridge(folder);
            var id = Guid.NewGuid().ToString("N");
            // A directory where the reply file should go: writing the reply fails.
            Directory.CreateDirectory(Path.Combine(folder, "replies", id + ".json"));
            var request = Path.Combine(folder, "requests", id + ".json");
            var body = JsonSerializer.Serialize(new { v = 1, mode = "perso", query = "" });
            File.WriteAllText(request, body);
            var runs = 0;
            var logged = 0;
            GuideReply Run(GuideRequest _)
            {
                runs++;
                return new GuideReply(true, ["ok"]);
            }
            bridge.Poll(Run, _ => logged++);
            File.WriteAllText(request, body);
            bridge.Poll(Run, _ => logged++);
            Expect.That(runs == 1, $"pont : une requête dont la réponse n'a pu être écrite n'est pas rejouée ({runs} exécutions)");
            Expect.That(logged >= 1, "pont : l'échec d'écriture est journalisé");
        }
        finally
        {
            try { Directory.Delete(folder, true); } catch (IOException) { }
        }
    }
}
