// cache construire / statut / actualiser / reconstruire / annuler.

using System.Text.Json;
using GuideFFXIVTerminal;

internal static class CacheModuleTests
{
    internal static void Run(GameCatalog catalog)
    {
        var folder = Path.Combine(Path.GetTempPath(), "guide-cache-" + Guid.NewGuid().ToString("N"));
        var pause = StaticCache.StepPause;
        StaticCache.StepPause = TimeSpan.Zero;
        try
        {
            var player = new TestCharacter();
            GuideReply Cache(string action) => Expect.Run(catalog, player, "cache", action, storage: folder);
            void Wait()
            {
                var until = DateTime.UtcNow.AddMinutes(5);
                while (StaticCache.State.Running && DateTime.UtcNow < until)
                    Thread.Sleep(100);
                Expect.That(!StaticCache.State.Running, "le traitement du cache se termine");
            }

            Expect.That(Expect.Text(Cache("statut")).Contains("Cache sur disque : absent"), "sans cache, statut le dit");
            var started = Cache("construire");
            Expect.That(started.Ok && started.Lines[0].Contains("lancé en arrière-plan"), "construire répond tout de suite : " + Expect.Text(started));
            Expect.That(!Cache("construire").Ok || !StaticCache.State.Running, "un seul traitement à la fois");
            Wait();
            Expect.That(StaticCache.State.Error is null && !StaticCache.State.Cancelled, "construction sans erreur : " + StaticCache.State.Error);
            var statique = StaticCache.Folder(folder);
            foreach (var file in new[] { "zones.json", "noms.json", "manifest.json" })
                Expect.That(File.Exists(Path.Combine(statique, file)), $"{file} est écrit sur le disque");
            var warmSteps = StaticCache.WarmRequests().Count();
            Expect.That(StaticCache.State.Steps.Count == warmSteps + StaticCache.Parts.Length, $"toutes les étapes ont tourné ({StaticCache.State.Steps.Count})");

            using (var names = JsonDocument.Parse(File.ReadAllText(Path.Combine(statique, "noms.json"))))
            {
                var entries = names.RootElement.GetProperty("entries");
                var quest = entries.EnumerateArray().First(entry => entry[0].GetString() == "quete" && entry[1].GetUInt32() == 65575);
                Expect.That(quest[2].GetString() == "Bienvenue à Gridania" && quest[3].GetString()!.Length > 0 && quest[3].GetString() != quest[2].GetString(),
                    "l’index des noms garde le français et l’anglais : " + quest);
            }
            using (var zones = JsonDocument.Parse(File.ReadAllText(Path.Combine(statique, "zones.json"))))
            {
                var all = zones.RootElement.EnumerateArray().ToArray();
                var gridania = all.FirstOrDefault(zone => zone.GetProperty("name").GetString() == "Forêt centrale");
                Expect.That(all.Length > 100 && gridania.ValueKind == JsonValueKind.Object && gridania.GetProperty("quests").GetArrayLength() > 0
                    && gridania.GetProperty("aetherytes").GetArrayLength() > 0, $"l’atlas couvre toutes les zones ({all.Length}) avec quêtes et éthérites");
            }
            var status = Expect.Text(Cache("statut"));
            Expect.That(status.Contains("[à jour] Atlas des zones") && status.Contains("[à jour] Index des noms") && !status.Contains("à actualiser"),
                "après construction, tout est à jour : " + status);

            // A changed sheet invalidates only the parts that use it.
            var manifestPath = Path.Combine(statique, "manifest.json");
            var manifest = JsonSerializer.Deserialize<CacheManifest>(File.ReadAllText(manifestPath), new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
            manifest.Fingerprints["Atlas des zones"]["Adventure"] = "ancienne";
            File.WriteAllText(manifestPath, JsonSerializer.Serialize(manifest, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            status = Expect.Text(Cache("statut"));
            Expect.That(status.Contains("[à actualiser] Atlas des zones") && status.Contains("feuilles modifiées : Adventure") && status.Contains("[à jour] Index des noms"),
                "une feuille modifiée n’invalide que la partie concernée : " + status);
            var namesTime = File.GetLastWriteTimeUtc(Path.Combine(statique, "noms.json"));
            Cache("actualiser");
            Wait();
            Expect.That(StaticCache.State.Steps.Count == 1 && StaticCache.State.Steps[0].Step == "Atlas des zones", "actualiser ne refait que la partie périmée");
            Expect.That(File.GetLastWriteTimeUtc(Path.Combine(statique, "noms.json")) == namesTime, "les parties à jour ne sont pas réécrites");
            Expect.That(!Expect.Text(Cache("statut")).Contains("à actualiser"), "après actualiser, tout est à jour");

            // Cancel.
            Cache("reconstruire");
            Expect.That(Cache("annuler").Lines[0].Contains("arrêt demandé"), "annuler arrête le traitement");
            Wait();
            Expect.That(StaticCache.State.Cancelled, "le traitement est marqué annulé");
            Console.WriteLine("Cache statique : 17 vérifications OK.");
        }
        finally
        {
            StaticCache.StepPause = pause;
            if (Directory.Exists(folder))
                Directory.Delete(folder, true);
        }
    }
}
