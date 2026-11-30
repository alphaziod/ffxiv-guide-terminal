// Static cache: builds every index from the game files in the background, and writes a static
// atlas of all zones and a multilingual name index to disk, so they survive restarts and can be
// read with the game closed.
//
// Static data (game files) and dynamic character data are kept apart:
//   <plugin folder>/cache/statique/      zone atlas, names, manifest (same for every character)
//   <plugin folder>/<module>/<key>…      character data (unchanged, never touched here)
//
// Each disk part lists the sheets it is built from, with a fingerprint of their files. After a game
// update, only the parts whose sheets changed are rebuilt (`cache actualiser`).
//
// The builder never touches the game thread: Lumina reads the game files from disk. It runs on one
// low-priority thread (plus one helper for the zone atlas), takes the guide lock one step at a time
// so terminal commands wait at most one step, and pauses between steps to keep the game smooth.

using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Lumina.Data.Files.Excel;

namespace GuideFFXIVTerminal;

/// <summary>A part written to disk and the sheets it depends on.</summary>
internal sealed record CachePart(string Name, string File, string[] Sheets, Func<GameCatalog, CancellationToken, object> Build);

/// <summary>What is saved next to the parts.</summary>
internal sealed record CacheManifest
{
    public int Format { get; init; } = 1;
    public string GameVersion { get; init; } = "";
    public DateTimeOffset Built { get; init; }
    /// <summary>Part → sheet → fingerprint at build time.</summary>
    public Dictionary<string, Dictionary<string, string>> Fingerprints { get; init; } = [];
    public Dictionary<string, DateTimeOffset> PartBuilt { get; init; } = [];
    public Dictionary<string, long> PartBytes { get; init; } = [];
    public Dictionary<string, int> PartEntries { get; init; } = [];
    /// <summary>Warm-up step → milliseconds the last time it ran cold.</summary>
    public Dictionary<string, long> WarmMilliseconds { get; init; } = [];
}

/// <summary>Live state of the builder, shared between the job thread and `cache statut`.</summary>
internal sealed class CacheJobState
{
    internal readonly object Gate = new();
    internal string Mode = "";
    internal bool Running;
    internal DateTimeOffset? Started, Finished;
    internal int Done, Total;
    internal string Current = "";
    internal string? Error;
    internal bool Cancelled;
    internal readonly List<(string Step, long Milliseconds, long CpuMilliseconds, string Result)> Steps = [];
    internal long MemoryBefore, MemoryAfter, BytesWritten;
    internal CancellationTokenSource? Cancel;
}

internal static class StaticCache
{
    internal static readonly CacheJobState State = new();
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = false };

    /// <summary>Pause after each step: the builder gives the CPU back to the game between steps.</summary>
    internal static TimeSpan StepPause = TimeSpan.FromMilliseconds(150);

    internal static string Folder(string storage) => Path.Combine(storage, "cache", "statique");

    /// <summary>Commands run on a neutral character to build every in-memory index (game data only, no network, no map).</summary>
    internal static IEnumerable<(string Step, Func<GameCatalog, GuideRequest> Request)> WarmRequests() =>
    [
        ("Graphe des quêtes", _ => new(1, "zone", "toutes")),
        ("Zones et éthérites", data => new(1, "zone", data.Zone(data.Sheet<Lumina.Excel.Sheets.TerritoryType>().First(row => data.IsMappedZone(row.RowId)).RowId) ?? "")),
        ("Vents éthérés", _ => new(1, "vol", "")),
        ("Quêtes et prérequis", data => new(1, "quete", data.QuestIds.FirstOrDefault().ToString())),
        ("Séries de quêtes", _ => new(1, "suite", "a")),
        ("Sources des objets", _ => new(1, "objet", "5106")),
        ("Butin des missions", _ => new(1, "butin", "a")),
        ("Recettes", _ => new(1, "transfo", "5106")),
        ("Activités", _ => new(1, "contenus", "")),
        ("Collections", _ => new(1, "collection", "")),
        ("Origines des collections", _ => new(1, "collection", "montures", Options: new Dictionary<string, string> { ["manquants"] = "true" })),
        ("Hauts faits", _ => new(1, "hauts-faits", "")),
        ("Carnet d’exploration", _ => new(1, "exploration", "")),
        ("Pêche", _ => new(1, "peche", "")),
        ("Mage bleu", _ => new(1, "mage-bleu", "")),
        ("Triple Triade", _ => new(1, "triple-triade", "")),
        ("Peuples alliés", _ => new(1, "allies", "")),
        ("Reliques", _ => new(1, "reliques", "")),
        ("Mirages", _ => new(1, "mirage", "a")),
        ("Vendeurs", _ => new(1, "vendeur", "5106")),
        ("Contenus spéciaux", _ => new(1, "eureka", "")),
    ];

    internal static readonly CachePart[] Parts =
    [
        new("Atlas des zones", "zones.json",
            ["TerritoryType", "PlaceName", "Map", "ExVersion", "Aetheryte", "Level", "Quest", "Adventure", "FishingSpot", "AetherCurrentCompFlgSet"],
            (data, stop) => StaticAtlas.Zones(data, stop)),
        new("Index des noms (fr, en, de, ja)", "noms.json",
            ["Quest", "Item", "ContentFinderCondition", "Mount", "Companion", "Orchestrion", "Achievement", "Emote", "PlaceName",
             "BNpcName", "ENpcResident", "TripleTriadCard", "Title", "Ornament"],
            (data, stop) => StaticAtlas.Names(data, stop)),
    ];

    /// <summary>Starts a job. Returns an error sentence when one is already running.</summary>
    internal static string? Start(string mode, GameCatalog data, string storage, IGuideModule[] modules)
    {
        lock (State.Gate)
        {
            if (State.Running)
                return Loc.F("Un traitement du cache est déjà en cours ({0}, {1}/{2}). `cache annuler` pour l’arrêter.", State.Mode, State.Done, State.Total);
            State.Mode = mode;
            State.Running = true;
            State.Started = DateTimeOffset.UtcNow;
            State.Finished = null;
            State.Done = 0;
            State.Total = 0;
            State.Current = "préparation";
            State.Error = null;
            State.Cancelled = false;
            State.Steps.Clear();
            State.BytesWritten = 0;
            State.MemoryBefore = WorkingSet();
            State.Cancel = new CancellationTokenSource();
        }
        var stop = State.Cancel.Token;
        var thread = new Thread(() => Run(mode, data, storage, stop))
        {
            IsBackground = true,
            Priority = ThreadPriority.Lowest,
            Name = "GuideFFXIVTerminal cache",
        };
        thread.Start();
        return null;
    }

    internal static long WorkingSet()
    {
        using var process = Process.GetCurrentProcess();
        return process.WorkingSet64;
    }

    /// <summary>Waits (briefly) until no job is running; true when the job has stopped.</summary>
    internal static bool WaitStopped(TimeSpan timeout)
    {
        var end = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < end)
        {
            lock (State.Gate)
                if (!State.Running)
                    return true;
            Thread.Sleep(20);
        }
        lock (State.Gate)
            return !State.Running;
    }

    internal static bool CancelRunning()
    {
        lock (State.Gate)
        {
            if (!State.Running)
                return false;
            State.Cancel?.Cancel();
            return true;
        }
    }

    /// <summary>The job itself: warm-up steps, then the disk parts that are missing or out of date.</summary>
    internal static void Run(string mode, GameCatalog data, string storage, CancellationToken stop)
    {
        var folder = Folder(storage);
        try
        {
            if (mode == "reconstruire" && Directory.Exists(folder))
                Directory.Delete(folder, true);
            var manifest = LoadManifest(storage) ?? new CacheManifest();
            var current = Fingerprints(data);
            // reconstruire: every part; construire and actualiser: only missing or out-of-date parts.
            var partsToBuild = mode == "reconstruire" ? Parts : Parts.Where(part => Stale(manifest, part, current, folder)).ToArray();
            var warm = mode == "actualiser" ? [] : WarmRequests().ToArray();
            lock (State.Gate)
                State.Total = warm.Length + partsToBuild.Length;

            var character = new StaticCharacter();
            var warmTimes = new Dictionary<string, long>(manifest.WarmMilliseconds);
            foreach (var (step, request) in warm)
            {
                stop.ThrowIfCancellationRequested();
                var (ms, cpu, result) = Measure(step, () =>
                {
                    lock (GuideModules.RunLock)
                    {
                        var reply = new Guide(data, character).Run(request(data) with { Fuseau = "UTC" });
                        return reply.Ok ? "ok" : "index construit (réponse vide sur un personnage neutre)";
                    }
                });
                warmTimes[step] = ms;
                Report(step, ms, cpu, result);
                Thread.Sleep(StepPause);
            }

            Directory.CreateDirectory(folder);
            var fingerprints = new Dictionary<string, Dictionary<string, string>>(manifest.Fingerprints);
            var built = new Dictionary<string, DateTimeOffset>(manifest.PartBuilt);
            var bytes = new Dictionary<string, long>(manifest.PartBytes);
            var entries = new Dictionary<string, int>(manifest.PartEntries);
            foreach (var part in partsToBuild)
            {
                stop.ThrowIfCancellationRequested();
                var (ms, cpu, result) = Measure(part.Name, () =>
                {
                    object content;
                    lock (GuideModules.RunLock)
                        content = part.Build(data, stop);
                    var path = Path.Combine(folder, part.File);
                    WriteAtomic(path, JsonSerializer.Serialize(content, Json));
                    var size = new FileInfo(path).Length;
                    lock (State.Gate)
                        State.BytesWritten += size;
                    bytes[part.Name] = size;
                    entries[part.Name] = content is System.Collections.ICollection collection ? collection.Count
                        : content is StaticNames names ? names.Entries.Count : 0;
                    return $"{entries[part.Name]} entrées, {size / 1024} Kio";
                });
                fingerprints[part.Name] = part.Sheets.ToDictionary(sheet => sheet, sheet => current.GetValueOrDefault(sheet, ""));
                built[part.Name] = DateTimeOffset.UtcNow;
                Report(part.Name, ms, cpu, result);
                Thread.Sleep(StepPause);
            }

            WriteAtomic(Path.Combine(folder, "manifest.json"), JsonSerializer.Serialize(new CacheManifest
            {
                GameVersion = GameVersion(data),
                Built = DateTimeOffset.UtcNow,
                Fingerprints = fingerprints,
                PartBuilt = built,
                PartBytes = bytes,
                PartEntries = entries,
                WarmMilliseconds = warmTimes,
            }, Json));
        }
        catch (OperationCanceledException)
        {
            lock (State.Gate)
                State.Cancelled = true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or ArgumentException)
        {
            lock (State.Gate)
                State.Error = error.Message;
        }
        finally
        {
            lock (State.Gate)
            {
                State.Running = false;
                State.Finished = DateTimeOffset.UtcNow;
                State.Current = "";
                State.MemoryAfter = WorkingSet();
            }
        }
    }

    private static (long Milliseconds, long Cpu, string Result) Measure(string step, Func<string> action)
    {
        lock (State.Gate)
            State.Current = step;
        var cpuBefore = ThreadCpu();
        var watch = Stopwatch.StartNew();
        var result = action();
        var cpuAfter = ThreadCpu();
        return (watch.ElapsedMilliseconds, cpuBefore < 0 || cpuAfter < 0 ? -1 : (cpuAfter - cpuBefore) / 10_000, result);
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentThread();

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool GetThreadTimes(IntPtr thread, out long creation, out long exit, out long kernel, out long user);

    /// <summary>CPU time of the calling thread in 100 ns units (Windows and Wine), or -1 elsewhere.</summary>
    private static long ThreadCpu()
    {
        try
        {
            return OperatingSystem.IsWindows() && GetThreadTimes(GetCurrentThread(), out _, out _, out var kernel, out var user) ? kernel + user : -1;
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException)
        {
            return -1;
        }
    }

    private static void Report(string step, long milliseconds, long cpu, string result)
    {
        lock (State.Gate)
        {
            State.Steps.Add((step, milliseconds, cpu, result));
            State.Done++;
        }
    }

    internal static CacheManifest? LoadManifest(string storage)
    {
        try
        {
            var path = Path.Combine(Folder(storage), "manifest.json");
            return File.Exists(path) ? JsonSerializer.Deserialize<CacheManifest>(File.ReadAllText(path), Json) : null;
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>A part is stale when its file is missing or one of its sheets changed since it was built.</summary>
    internal static bool Stale(CacheManifest manifest, CachePart part, IReadOnlyDictionary<string, string> current, string folder) =>
        !File.Exists(Path.Combine(folder, part.File))
        || !manifest.Fingerprints.TryGetValue(part.Name, out var saved)
        || part.Sheets.Any(sheet => saved.GetValueOrDefault(sheet) != current.GetValueOrDefault(sheet));

    internal static string GameVersion(GameCatalog data) =>
        data.Game.Repositories.TryGetValue("ffxiv", out var repository) ? repository.Version ?? "" : "";

    /// <summary>Fingerprint of every sheet used by a part: hash of its header and of its French and English pages.</summary>
    internal static Dictionary<string, string> Fingerprints(GameCatalog data)
    {
        // Hashing every sheet is heavy and the files cannot change while the game runs: keep it per game version.
        var version = GameVersion(data);
        lock (FingerprintGate)
        {
            if (fingerprintVersion == version && fingerprintCache is not null)
                return new Dictionary<string, string>(fingerprintCache);
        }
        var computed = ComputeFingerprints(data);
        lock (FingerprintGate)
        {
            fingerprintVersion = version;
            fingerprintCache = computed;
        }
        return new Dictionary<string, string>(computed);
    }

    private static readonly object FingerprintGate = new();
    private static string? fingerprintVersion;
    private static Dictionary<string, string>? fingerprintCache;

    private static Dictionary<string, string> ComputeFingerprints(GameCatalog data)
    {
        var result = new Dictionary<string, string>();
        foreach (var sheet in Parts.SelectMany(part => part.Sheets).Distinct())
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            if (data.Game.GetFile<ExcelHeaderFile>($"exd/{sheet}.exh") is not { } header)
            {
                result[sheet] = "absente";
                continue;
            }
            hash.AppendData(header.Data);
            var languages = header.Languages.Length == 0 ? [""] : new[] { "_fr", "_en" };
            foreach (var page in header.DataPages)
                foreach (var language in languages)
                    if (data.Game.GetFile($"exd/{sheet}_{page.StartId}{language}.exd") is { } file)
                        hash.AppendData(file.Data);
            result[sheet] = Convert.ToHexString(hash.GetHashAndReset())[..16];
        }
        return result;
    }

    internal static void WriteAtomic(string path, string content)
    {
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, content);
        File.Move(temporary, path, overwrite: true);
    }
}
