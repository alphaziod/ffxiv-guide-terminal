// `perf`: measured cost of the guide inside the game, never estimated.
//
// - Frame times come from IFramework.Update, subscribed only while a measurement runs (`perf --debut`),
//   and unsubscribed after `perf` (or after two minutes): no per-frame cost the rest of the time.
// - Every request records how long it held the game thread (the snapshot) and its total time.
// - Memory: the managed heap is shared by Dalamud and all plugins; the process figure is the whole game.

using System.Diagnostics;
using Dalamud.Plugin.Services;

namespace GuideFFXIVTerminal;

internal sealed class Perf(IFramework framework)
{
    private sealed record Sample(DateTime At, string Mode, double GameThreadMs, double TotalMs, double LongestMs);

    private static readonly TimeSpan MaxWindow = TimeSpan.FromMinutes(2);
    private readonly object gate = new();
    private readonly List<double> frames = [];
    private readonly List<Sample> requests = [];
    private DateTime? started;
    private bool subscribed;
    private static long heldTicks;
    private static long longestTicks;

    /// <summary>Longest single game-thread hold since the last call, then reset (one per request).</summary>
    internal static TimeSpan TakeLongest() => TimeSpan.FromTicks(Interlocked.Exchange(ref longestTicks, 0));

    /// <summary>Total time the guide has held the game thread since the plugin started (every RunOnFrameworkThread body).</summary>
    internal static TimeSpan Held => TimeSpan.FromTicks(Interlocked.Read(ref heldTicks));

    /// <summary>Runs <paramref name="body"/> (already on the game thread) and adds its duration to <see cref="Held"/>.</summary>
    internal static T OnGameThread<T>(Func<T> body)
    {
        var watch = Stopwatch.StartNew();
        try
        {
            return body();
        }
        finally
        {
            var ticks = watch.Elapsed.Ticks;
            Interlocked.Add(ref heldTicks, ticks);
            long known;
            while (ticks > (known = Interlocked.Read(ref longestTicks)) && Interlocked.CompareExchange(ref longestTicks, ticks, known) != known)
            {
            }
        }
    }

    internal void Record(string mode, double gameThreadMs, double totalMs)
    {
        var longest = TakeLongest().TotalMilliseconds;
        lock (gate)
        {
            requests.Add(new Sample(DateTime.UtcNow, mode, gameThreadMs, totalMs, longest));
            if (requests.Count > 200)
                requests.RemoveRange(0, requests.Count - 200);
        }
    }

    private void OnUpdate(IFramework source)
    {
        lock (gate)
        {
            if (started is { } at && DateTime.UtcNow - at > MaxWindow)
            {
                Stop();
                return;
            }
            if (frames.Count < 100_000)
                frames.Add(source.UpdateDelta.TotalMilliseconds);
        }
    }

    private void Stop()
    {
        if (subscribed)
            framework.Update -= OnUpdate;
        subscribed = false;
    }

    internal void Dispose()
    {
        lock (gate)
            Stop();
    }

    internal GuideReply Run(GuideRequest request)
    {
        lock (gate)
        {
            if (request.Flag("debut"))
            {
                frames.Clear();
                started = DateTime.UtcNow;
                if (!subscribed)
                    framework.Update += OnUpdate;
                subscribed = true;
                return new GuideReply(true, [Loc.T("Mesure démarrée : temps de chaque image du jeu pendant au plus 2 minutes. `perf` pour le résultat.")]);
            }
            Stop();
            var lines = new List<string>();
            object? fps = null;
            var window = started is { } at ? DateTime.UtcNow - at : TimeSpan.Zero;
            var measured = frames.Skip(1).Where(value => value > 0).ToArray();
            if (measured.Length >= 10)
            {
                var sorted = measured.Order().ToArray();
                var average = measured.Average();
                var worst1 = sorted.Skip((int)(sorted.Length * 0.99)).Average();
                fps = new { images = measured.Length, secondes = Math.Round(measured.Sum() / 1000, 1), fpsMoyen = Math.Round(1000 / average, 1),
                    fps1PourCentBas = Math.Round(1000 / worst1, 1), imageMaxMs = Math.Round(sorted[^1], 1), imageMoyenneMs = Math.Round(average, 2) };
                lines.Add(Loc.F("Images mesurées : {0} sur {1:0.0} s — {2:0.0} FPS en moyenne, ", measured.Length, measured.Sum() / 1000, 1000 / average) +
                          Loc.F("1 % les plus lentes {0:0.0} FPS, image la plus longue {1:0.0} ms · détecté.", 1000 / worst1, sorted[^1]));
            }
            else
                lines.Add(Loc.T("Images : pas de mesure en cours (lance `perf --debut`, joue ou lance des commandes, puis `perf`)."));
            var since = started ?? DateTime.MinValue;
            var recent = requests.Where(sample => sample.At >= since).ToArray();
            if (recent.Length > 0)
            {
                var worst = recent.MaxBy(sample => sample.LongestMs)!;
                lines.Add(Loc.F("Commandes du guide pendant la mesure : {0} · plus longue pause du jeu d’un seul coup {1:0.0} ms ({2}), ", recent.Length, worst.LongestMs, worst.Mode) +
                          Loc.F("{0:0.0} ms de fil du jeu au total · détecté.", recent.Sum(sample => sample.GameThreadMs)));
                foreach (var group in recent.GroupBy(sample => sample.Mode).OrderByDescending(group => group.Max(sample => sample.LongestMs)).Take(12))
                    lines.Add(Loc.F("  {0} ×{1} — pause max {2:0.0} ms (fil du jeu {3:0.0} ms au total), calcul {4:0} ms max (hors du fil du jeu)", group.Key, group.Count(), group.Max(sample => sample.LongestMs), group.Max(sample => sample.GameThreadMs), group.Max(sample => sample.TotalMs)));
            }
            using var process = Process.GetCurrentProcess();
            var heap = GC.GetTotalMemory(false);
            lines.Add(Loc.F("Mémoire : processus du jeu {0} Mo (jeu + Dalamud + tous les plugins), tas .NET partagé {1} Mo · détecté.", process.WorkingSet64 / 1048576, heap / 1048576));
            lines.Add(Loc.T("Le guide n’a pas de fenêtre ni de travail par image : hors commande, son fil dort (réveil toutes les 350 ms pour lire le dossier)."));
            started = null;
            return new GuideReply(true, lines)
            {
                Data = new
                {
                    images = fps,
                    fenetreSecondes = Math.Round(window.TotalSeconds, 1),
                    commandes = recent.Select(sample => new { mode = sample.Mode, filDuJeuMs = Math.Round(sample.GameThreadMs, 2), pauseMaxMs = Math.Round(sample.LongestMs, 2), totalMs = Math.Round(sample.TotalMs, 1) }).ToArray(),
                    memoire = new { processusMo = process.WorkingSet64 / 1048576, tasNetMo = heap / 1048576 },
                },
            };
        }
    }
}
