// `cache construire | statut | actualiser | reconstruire | annuler`.
// The job runs in the background (see StaticCache): commands answer at once; the terminal polls
// `cache statut` to show the progress.

using System.Diagnostics;
using System.Globalization;

namespace GuideFFXIVTerminal;

internal sealed class CacheModule : IGuideModule
{
    /// <summary>Number format of the answer language (fr, en, de, ja are all valid culture names).</summary>
    private static CultureInfo Culture => CultureInfo.GetCultureInfo(Loc.Lang);

    public IReadOnlyCollection<string> Modes => ["cache"];

    public GuideReply Run(ModuleContext context, GuideRequest request)
    {
        if (context.StorageDirectory is not { } storage)
            return GuideReply.Error(Loc.T("Cache : dossier du plugin inconnu."));
        var action = QuestGraph.Normalize(request.Query.Split(' ', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault() ?? "statut");
        switch (action)
        {
            case "construire" or "actualiser" or "reconstruire":
                if (StaticCache.Start(action, context.Data, storage, []) is { } busy)
                    return GuideReply.Error(busy);
                return Status(context, storage, Loc.F("Cache : « {0} » lancé en arrière-plan (priorité basse). `cache statut` pour suivre, `cache annuler` pour arrêter.", action));
            case "annuler" or "stop" or "arreter":
                return StaticCache.CancelRunning()
                    ? GuideReply.Output(Loc.T("Cache : arrêt demandé ; l’étape en cours se termine puis le traitement s’arrête. Ce qui est déjà écrit reste valable."))
                    : GuideReply.Output(Loc.T("Cache : aucun traitement en cours."));
            case "statut" or "etat" or "":
                return Status(context, storage, null);
            default:
                return GuideReply.Error(Loc.F("Action inconnue « {0} » : construire, statut, actualiser, reconstruire ou annuler.", action));
        }
    }

    private static string Size(long bytes) => bytes >= 1 << 20
        ? Loc.F("{0} Mio", (bytes / (double)(1 << 20)).ToString("0.0", Culture))
        : Loc.F("{0} Kio", Math.Max(1, bytes / 1024));

    /// <summary>Result of a step as stored (French data), shown in the answer language.</summary>
    private static string StepResult(string result)
    {
        var match = System.Text.RegularExpressions.Regex.Match(result, @"^(\d+) entrées, (\d+) Kio$");
        return match.Success ? Loc.F("{0} entrées, {1} Kio", match.Groups[1].Value, match.Groups[2].Value) : Loc.T(result);
    }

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
                lines.Add(Loc.F("En cours : {0} — {1}/{2} étape(s) · {3} · depuis {4:0} s", state.Mode, state.Done, state.Total, Loc.T(state.Current), elapsed));
            else if (state.Finished is { } end)
            {
                var outcome = state.Error is { } error ? Loc.F("échec : {0}", error) : state.Cancelled ? Loc.T("annulé") : Loc.T("terminé");
                var cpu = state.Steps.Where(step => step.CpuMilliseconds >= 0).Sum(step => step.CpuMilliseconds);
                lines.Add(Loc.F("Dernier traitement : {0} {1} le {2} — {3} étape(s) en {4:0.0} s{5}, {6} écrits, mémoire du jeu {7} → {8}.",
                    state.Mode, outcome, context.Local(end), state.Done, elapsed,
                    cpu > 0 ? Loc.F(", {0:0.0} s de CPU (un seul cœur, priorité basse)", cpu / 1000.0) : "",
                    Size(state.BytesWritten), Size(state.MemoryBefore), Size(state.MemoryAfter)));
                foreach (var step in state.Steps.OrderByDescending(step => step.Milliseconds).Take(6))
                    lines.Add(Loc.F("  {0} : {1} ms · {2}", Loc.T(step.Step), step.Milliseconds, StepResult(step.Result)));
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
            lines.Add(Loc.T("Cache sur disque : absent. `cache construire` crée l’atlas des zones et l’index des noms (quelques Mio)."));
        else
        {
            lines.Add(Loc.F("Cache sur disque : construit le {0} pour la version du jeu {1}{2}", context.Local(manifest.Built), manifest.GameVersion,
                manifest.GameVersion == version ? Loc.T(" (version actuelle).") : Loc.F(" — le jeu est maintenant en {0} : `cache actualiser`.", version)));
            foreach (var part in StaticCache.Parts)
            {
                var stale = StaticCache.Stale(manifest, part, current, folder);
                var changed = manifest.Fingerprints.TryGetValue(part.Name, out var saved)
                    ? part.Sheets.Where(sheet => saved.GetValueOrDefault(sheet) != current.GetValueOrDefault(sheet)).ToArray() : part.Sheets;
                var exists = File.Exists(Path.Combine(folder, part.File));
                lines.Add(Loc.F("  [{0}] {1} — {2}{3}{4}", stale ? Loc.T("à actualiser") : Loc.T("à jour"), Loc.T(part.Name),
                    exists ? Loc.F("{0} entrées, {1}", manifest.PartEntries.GetValueOrDefault(part.Name).ToString("N0").Replace(' ', ' '), Size(manifest.PartBytes.GetValueOrDefault(part.Name))) : Loc.T("fichier absent"),
                    manifest.PartBuilt.TryGetValue(part.Name, out var built) ? Loc.F(", relevé le {0}", context.Local(built)) : "",
                    stale && exists && changed.Length > 0 ? Loc.F(" · feuilles modifiées : {0}", string.Join(", ", changed)) : ""));
                parts.Add(new { nom = part.Name, aJour = !stale, entrees = manifest.PartEntries.GetValueOrDefault(part.Name), octets = manifest.PartBytes.GetValueOrDefault(part.Name), feuillesModifiees = stale ? changed : [] });
            }
            if (manifest.WarmMilliseconds.Count > 0)
                lines.Add(Loc.F("Index en mémoire : {0} étapes, {1} s au total la dernière fois (reconstruits à chaque lancement du jeu, en arrière-plan avec `cache construire`).",
                    manifest.WarmMilliseconds.Count, (manifest.WarmMilliseconds.Values.Sum() / 1000.0).ToString("0.0", Culture)));
        }
        var mapped = context.Data.Sheet<Lumina.Excel.Sheets.TerritoryType>().Count(row => context.Data.IsMappedZone(row.RowId));
        lines.Add(Loc.F("Couverture : {0} zones avec carte dans les données du jeu ; données des personnages séparées (dossiers par personnage, jamais effacées par le cache).", mapped));
        lines.Add(Loc.F("Mémoire actuelle du jeu : {0}.", Size(Process.GetCurrentProcess().WorkingSet64)));
        return new GuideReply(true, lines) { Data = new { job, disque = new { version, construit = manifest?.Built, versionCache = manifest?.GameVersion, parties = parts } } };
    }
}
