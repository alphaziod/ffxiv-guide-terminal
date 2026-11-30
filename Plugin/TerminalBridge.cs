// File-based dialogue with the terminal: requests/<id>.json in, replies/<id>.json out.

using System.Text.Json;

namespace GuideFFXIVTerminal;

internal sealed class TerminalBridge : IDisposable
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly string requests;
    private readonly string replies;
    private readonly string ready;
    private DateTime nextCleanup;
    // A request already answered is never computed again, even if its file could not be deleted.
    private readonly Dictionary<string, DateTime> answered = new(StringComparer.Ordinal);

    /// <param name="identity">JSON written to the "ready" file: plugin version, DLL path and DLL time, so the
    /// terminal can tell when a newer DLL is installed than the one the game has loaded.</param>
    internal TerminalBridge(string directory, string identity = "1")
    {
        requests = Directory.CreateDirectory(Path.Combine(directory, "requests")).FullName;
        replies = Directory.CreateDirectory(Path.Combine(directory, "replies")).FullName;
        ready = Path.Combine(directory, "ready");
        File.WriteAllText(ready, identity);
    }

    internal void Poll(Func<GuideRequest, GuideReply> run, Action<Exception> log, CancellationToken stop = default)
    {
        stop.ThrowIfCancellationRequested();
        var now = DateTime.UtcNow;
        if (now >= nextCleanup)
        {
            nextCleanup = now.AddMinutes(1);
            foreach (var old in answered.Where(entry => now - entry.Value > TimeSpan.FromMinutes(5)).Select(entry => entry.Key).ToArray())
                answered.Remove(old);
            foreach (var file in Directory.EnumerateFiles(replies))
                if (Guid.TryParseExact(Path.GetFileName(file).Split('.')[0], "N", out _) &&
                    now - File.GetLastWriteTimeUtc(file) > TimeSpan.FromMinutes(2))
                    File.Delete(file);
        }

        foreach (var request in Directory.EnumerateFiles(requests, "*.json"))
        {
            var name = Path.GetFileNameWithoutExtension(request);
            if (!Guid.TryParseExact(name, "N", out _))
            {
                // Not a terminal request: leave it for a minute, then remove it.
                if (now - File.GetLastWriteTimeUtc(request) > TimeSpan.FromMinutes(1))
                    TryDelete(request);
                continue;
            }
            if (answered.ContainsKey(name))
            {
                TryDelete(request);
                continue;
            }
            var info = new FileInfo(request);
            if (!info.Exists)
                continue;
            if (now - info.LastWriteTimeUtc > TimeSpan.FromMinutes(1))
            {
                File.Delete(request);
                continue;
            }

            Loc.Lang = "fr";
            GuideReply reply;
            try
            {
                if (info.Length > 4096)
                    reply = GuideReply.Error(Loc.T("Requête trop volumineuse."));
                else
                {
                    var message = JsonSerializer.Deserialize<GuideRequest>(File.ReadAllText(request), Json);
                    reply = message is null ? GuideReply.Error(Loc.T("Requête vide.")) : run(message);
                }
            }
            catch (FileNotFoundException)
            {
                continue;
            }
            catch (JsonException)
            {
                reply = GuideReply.Error(Loc.T("Requête JSON invalide."));
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception error)
            {
                log(error);
                reply = GuideReply.Error(Loc.T("La lecture des données FFXIV a échoué. Détails dans le journal Dalamud."));
            }

            stop.ThrowIfCancellationRequested();
            var output = Path.Combine(replies, name + ".json");
            var temporary = output + ".tmp";
            // Some game texts contain control characters that would break the terminal output.
            reply = reply with { Lines = reply.Lines.Select(Clean).ToArray() };
            // Handled from now on: whatever happens while writing, this request is never computed (or its action run) a second time.
            answered[name] = now;
            try
            {
                File.WriteAllText(temporary, JsonSerializer.Serialize(reply, Json));
                File.Move(temporary, output, overwrite: true);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                log(error);
                TryDelete(temporary);
            }
            TryDelete(request);
            return;
        }
    }

    private static string Clean(string line) =>
        line.Any(char.IsControl) ? new string(line.Select(character => char.IsControl(character) ? ' ' : character).ToArray()) : line;

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    public void Dispose() => TryDelete(ready);
}
