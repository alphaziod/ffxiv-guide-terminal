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
    private sealed record Sample(DateTime At, string Mode, double GameThreadMs, double TotalMs);

    private static readonly TimeSpan MaxWindow = TimeSpan.FromMinutes(2);
    private readonly object gate = new();
    private readonly List<double> frames = [];
    private readonly List<Sample> requests = [];
    private DateTime? started;
    private bool subscribed;
    private static long heldTicks;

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
            Interlocked.Add(ref heldTicks, watch.Elapsed.Ticks);
        }
    }

    internal void Record(string mode, double gameThreadMs, double totalMs)
    {
        lock (gate)
        {
            requests.Add(new Sample(DateTime.UtcNow, mode, gameThreadMs, totalMs));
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
                return new GuideReply(true, ["Mesure démarrée : temps de chaque image du jeu pendant au plus 2 minutes. `perf` pour le résultat."]);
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
                lines.Add($"Images mesurées : {measured.Length} sur {measured.Sum() / 1000:0.0} s — {1000 / average:0.0} FPS en moyenne, " +
                          $"1 % les plus lentes {1000 / worst1:0.0} FPS, image la plus longue {sorted[^1]:0.0} ms · détecté.");
            }
            else
                lines.Add("Images : pas de mesure en cours (lance `perf --debut`, joue ou lance des commandes, puis `perf`).");
            var since = started ?? DateTime.MinValue;
            var recent = requests.Where(sample => sample.At >= since).ToArray();
            if (recent.Length > 0)
            {
                var worst = recent.MaxBy(sample => sample.GameThreadMs)!;
                lines.Add($"Commandes du guide pendant la mesure : {recent.Length} · fil du jeu occupé au plus {worst.GameThreadMs:0.0} ms ({worst.Mode}), " +
                          $"{recent.Sum(sample => sample.GameThreadMs):0.0} ms au total · détecté.");
                foreach (var group in recent.GroupBy(sample => sample.Mode).OrderByDescending(group => group.Max(sample => sample.GameThreadMs)).Take(12))
                    lines.Add($"  {group.Key} ×{group.Count()} — fil du jeu {group.Max(sample => sample.GameThreadMs):0.0} ms max, calcul {group.Max(sample => sample.TotalMs):0} ms max (hors du fil du jeu)");
            }
            using var process = Process.GetCurrentProcess();
            var heap = GC.GetTotalMemory(false);
            lines.Add($"Mémoire : processus du jeu {process.WorkingSet64 / 1048576} Mo (jeu + Dalamud + tous les plugins), tas .NET partagé {heap / 1048576} Mo · détecté.");
            lines.Add("Le guide n’a pas de fenêtre ni de travail par image : hors commande, son fil dort (réveil toutes les 350 ms pour lire le dossier).");
            started = null;
            return new GuideReply(true, lines)
            {
                Data = new
                {
                    images = fps,
                    fenetreSecondes = Math.Round(window.TotalSeconds, 1),
                    commandes = recent.Select(sample => new { mode = sample.Mode, filDuJeuMs = Math.Round(sample.GameThreadMs, 2), totalMs = Math.Round(sample.TotalMs, 1) }).ToArray(),
                    memoire = new { processusMo = process.WorkingSet64 / 1048576, tasNetMo = heap / 1048576 },
                },
            };
        }
    }
}
