// Manual tracking: activities the game does not let the plugin read (Fashion Report, Mini Cactpot…)
// are noted by the player with `activite NOM fait` or `activite NOM +1`. Each note is a timestamp;
// only the notes of the current reset period count, so they expire by themselves.

using System.Text.Json;

namespace GuideFFXIVTerminal;

internal interface IActivityLog
{
    /// <summary>Every note taken for this activity (oldest first).</summary>
    IReadOnlyList<DateTimeOffset> Marks(string character, string activity);
    void Add(string character, string activity, DateTimeOffset when, int count = 1);
    void Clear(string character, string activity);
}

/// <summary>Notes kept in memory only (tests).</summary>
internal sealed class MemoryActivityLog : IActivityLog
{
    private readonly Dictionary<string, List<DateTimeOffset>> marks = [];

    public IReadOnlyList<DateTimeOffset> Marks(string character, string activity) =>
        marks.TryGetValue(Key(character, activity), out var list) ? list : [];

    public void Add(string character, string activity, DateTimeOffset when, int count = 1)
    {
        if (!marks.TryGetValue(Key(character, activity), out var list))
            marks[Key(character, activity)] = list = [];
        list.AddRange(Enumerable.Repeat(when, Math.Max(1, count)));
    }

    public void Clear(string character, string activity) => marks.Remove(Key(character, activity));

    internal static string Key(string character, string activity) => $"{character}|{activity}";
}

/// <summary>Notes saved to activites.json in the plugin configuration folder.</summary>
internal sealed class FileActivityLog(string path) : IActivityLog
{
    private readonly Lock gate = new();
    private Dictionary<string, List<DateTimeOffset>>? marks;

    public IReadOnlyList<DateTimeOffset> Marks(string character, string activity)
    {
        lock (gate)
            return Load().TryGetValue(MemoryActivityLog.Key(character, activity), out var list) ? list.ToArray() : [];
    }

    public void Add(string character, string activity, DateTimeOffset when, int count = 1)
    {
        lock (gate)
        {
            var all = Load();
            if (!all.TryGetValue(MemoryActivityLog.Key(character, activity), out var list))
                all[MemoryActivityLog.Key(character, activity)] = list = [];
            list.AddRange(Enumerable.Repeat(when, Math.Max(1, count)));
            Save();
        }
    }

    public void Clear(string character, string activity)
    {
        lock (gate)
            if (Load().Remove(MemoryActivityLog.Key(character, activity)))
                Save();
    }

    private Dictionary<string, List<DateTimeOffset>> Load()
    {
        if (marks is not null)
            return marks;
        marks = [];
        if (!File.Exists(path))
            return marks;
        try
        {
            var text = File.ReadAllText(path);
            try
            {
                marks = JsonSerializer.Deserialize<Dictionary<string, List<DateTimeOffset>>>(text) ?? [];
            }
            catch (JsonException)
            {
                // 0.8 format: one timestamp per activity.
                marks = (JsonSerializer.Deserialize<Dictionary<string, DateTimeOffset>>(text) ?? [])
                    .ToDictionary(entry => entry.Key, entry => new List<DateTimeOffset> { entry.Value });
            }
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
        {
            // A damaged file only loses manual notes: start again rather than failing every command.
            marks = [];
        }
        return marks;
    }

    private void Save()
    {
        // Notes older than three weeks can no longer match any reset period.
        var limit = DateTimeOffset.UtcNow.AddDays(-21);
        foreach (var list in marks!.Values)
            list.RemoveAll(when => when < limit);
        foreach (var empty in marks.Where(entry => entry.Value.Count == 0).Select(entry => entry.Key).ToArray())
            marks.Remove(empty);
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(marks));
        File.Move(temporary, path, overwrite: true);
    }
}
