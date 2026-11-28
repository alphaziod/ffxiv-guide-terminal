// `cache construire | statut | actualiser | reconstruire | annuler`.
// The job runs in the background (see StaticCache): commands answer at once; the terminal polls
// `cache statut` to show the progress.

using System.Diagnostics;
using System.Globalization;

namespace GuideFFXIVTerminal;

internal sealed class CacheModule : IGuideModule
{
    private static readonly CultureInfo French = CultureInfo.GetCultureInfo("fr-FR");

    public IReadOnlyCollection<string> Modes => ["cache"];

    public GuideReply Run(ModuleContext context, GuideRequest request)
    {
        if (context.StorageDirectory is not { } storage)
            return GuideReply.Error("Cache : dossier du plugin inconnu.");
        var action = QuestGraph.Normalize(request.Query.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "statut");
        switch (action)
        {
            case "construire" or "actualiser" or "reconstruire":
                if (StaticCache.Start(action, context.Data, storage, []) is { } busy)
                    return GuideReply.Error(busy);
                return Status(context, storage, $"Cache : « {action} » lancé en arrière-plan (priorité basse). `cache statut` pour suivre, `cache annuler` pour arrêter.");
            case "annuler" or "stop" or "arreter":
                return StaticCache.CancelRunning()
                    ? GuideReply.Output("Cache : arrêt demandé ; l’étape en cours se termine puis le traitement s’arrête. Ce qui est déjà écrit reste valable.")
                    : GuideReply.Output("Cache : aucun traitement en cours.");
            case "statut" or "etat" or "":
                return Status(context, storage, null);
            default:
                return GuideReply.Error($"Action inconnue « {action} » : construire, statut, actualiser, reconstruire ou annuler.");
        }
    }

    private static string Size(long bytes) => bytes >= 1 << 20 ? $"{(bytes / (double)(1 << 20)).ToString("0.0", French)} Mio" : $"{Math.Max(1, bytes / 1024)} Kio";

    private static GuideReply Status(ModuleContext context, string storage, string? headline)
    {
        var state = StaticCache.State;
        var lines = new List<string>();
        if (headline is not null)
            lines.Add(headline);
        object job;
        lock (state.Gate)
        {
            var elapsed = state.Started is { } start ? ((state.Finished ?? DateTimeOffset.UtcNow) - start).TotalSeconds : 0;
            if (state.Running)
                lines.Add($"En cours : {state.Mode} — {state.Done}/{state.Total} étape(s) · {state.Current} · depuis {elapsed:0} s");
            else if (state.Finished is { } end)
            {
                var outcome = state.Error is { } error ? $"échec : {error}" : state.Cancelled ? "annulé" : "terminé";
                var cpu = state.Steps.Where(step => step.CpuMilliseconds >= 0).Sum(step => step.CpuMilliseconds);
                lines.Add($"Dernier traitement : {state.Mode} {outcome} le {context.Local(end)} — {state.Done} étape(s) en {elapsed:0.0} s"
                    + (cpu > 0 ? $", {cpu / 1000.0:0.0} s de CPU (un seul cœur, priorité basse)" : "")
                    + $", {Size(state.BytesWritten)} écrits, mémoire du jeu {Size(state.MemoryBefore)} → {Size(state.MemoryAfter)}.");
                foreach (var step in state.Steps.OrderByDescending(step => step.Milliseconds).Take(6))
                    lines.Add($"  {step.Step} : {step.Milliseconds} ms · {step.Result}");
            }
            job = new
            {
                enCours = state.Running, mode = state.Mode, fait = state.Done, total = state.Total, etape = state.Current,
                annule = state.Cancelled, erreur = state.Error, debut = state.Started, fin = state.Finished,
                etapes = state.Steps.Select(step => new { step.Step, ms = step.Milliseconds, cpu = step.CpuMilliseconds, step.Result }).ToArray(),
                octets = state.BytesWritten, memoireAvant = state.MemoryBefore, memoireApres = state.MemoryAfter,
            };
        }

        var folder = StaticCache.Folder(storage);
        var manifest = StaticCache.LoadManifest(storage);
        var current = StaticCache.Fingerprints(context.Data);
        var version = StaticCache.GameVersion(context.Data);
        var parts = new List<object>();
        if (manifest is null)
            lines.Add("Cache sur disque : absent. `cache construire` crée l’atlas des zones et l’index des noms (quelques Mio).");
        else
        {
            lines.Add($"Cache sur disque : construit le {context.Local(manifest.Built)} pour la version du jeu {manifest.GameVersion}"
                + (manifest.GameVersion == version ? " (version actuelle)." : $" — le jeu est maintenant en {version} : `cache actualiser`."));
            foreach (var part in StaticCache.Parts)
            {
                var stale = StaticCache.Stale(manifest, part, current, folder);
                var changed = manifest.Fingerprints.TryGetValue(part.Name, out var saved)
                    ? part.Sheets.Where(sheet => saved.GetValueOrDefault(sheet) != current.GetValueOrDefault(sheet)).ToArray() : part.Sheets;
                var exists = File.Exists(Path.Combine(folder, part.File));
                lines.Add($"  {(stale ? "[à actualiser]" : "[à jour]")} {part.Name} — "
                    + (exists ? $"{manifest.PartEntries.GetValueOrDefault(part.Name):N0} entrées, {Size(manifest.PartBytes.GetValueOrDefault(part.Name))}".Replace(' ', ' ') : "fichier absent")
                    + (manifest.PartBuilt.TryGetValue(part.Name, out var built) ? $", relevé le {context.Local(built)}" : "")
                    + (stale && exists && changed.Length > 0 ? $" · feuilles modifiées : {string.Join(", ", changed)}" : ""));
                parts.Add(new { nom = part.Name, aJour = !stale, entrees = manifest.PartEntries.GetValueOrDefault(part.Name), octets = manifest.PartBytes.GetValueOrDefault(part.Name), feuillesModifiees = stale ? changed : [] });
            }
            if (manifest.WarmMilliseconds.Count > 0)
                lines.Add($"Index en mémoire : {manifest.WarmMilliseconds.Count} étapes, {(manifest.WarmMilliseconds.Values.Sum() / 1000.0).ToString("0.0", French)} s au total la dernière fois (reconstruits à chaque lancement du jeu, en arrière-plan avec `cache construire`).");
        }
        var mapped = context.Data.Sheet<Lumina.Excel.Sheets.TerritoryType>().Count(row => context.Data.IsMappedZone(row.RowId));
        lines.Add($"Couverture : {mapped} zones avec carte dans les données du jeu ; données des personnages séparées (dossiers par personnage, jamais effacées par le cache).");
        lines.Add($"Mémoire actuelle du jeu : {Size(Process.GetCurrentProcess().WorkingSet64)}.");
        return new GuideReply(true, lines) { Data = new { job, disque = new { version, construit = manifest?.Built, versionCache = manifest?.GameVersion, parties = parts } } };
    }
}
