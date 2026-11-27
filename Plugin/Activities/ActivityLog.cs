// Manual tracking: activities the game does not let the plugin read (Fashion Report, Mini Cactpot…)
// are marked by the player with `activite NOM fait`. Marks are kept in a small JSON file, per
// character, and expire by themselves when the activity resets.

using System.Text.Json;

namespace GuideFFXIVTerminal;

internal interface IActivityLog
{
    /// <summary>When the player marked this activity as done, or null.</summary>
    DateTimeOffset? MarkedAt(string character, string activity);
    void Mark(string character, string activity, DateTimeOffset when);
    void Clear(string character, string activity);
}

/// <summary>Marks kept in memory only (tests, or when no character key is known).</summary>
internal sealed class MemoryActivityLog : IActivityLog
{
    private readonly Dictionary<string, DateTimeOffset> marks = [];

    public DateTimeOffset? MarkedAt(string character, string activity) =>
        marks.TryGetValue(Key(character, activity), out var when) ? when : null;

    public void Mark(string character, string activity, DateTimeOffset when) => marks[Key(character, activity)] = when;

    public void Clear(string character, string activity) => marks.Remove(Key(character, activity));

    internal static string Key(string character, string activity) => $"{character}|{activity}";
}

/// <summary>Marks saved to activites.json in the plugin configuration folder.</summary>
internal sealed class FileActivityLog(string path) : IActivityLog
{
    private readonly Lock gate = new();
    private Dictionary<string, DateTimeOffset>? marks;

    public DateTimeOffset? MarkedAt(string character, string activity)
    {
        lock (gate)
            return Load().TryGetValue(MemoryActivityLog.Key(character, activity), out var when) ? when : null;
    }

    public void Mark(string character, string activity, DateTimeOffset when)
    {
        lock (gate)
        {
            Load()[MemoryActivityLog.Key(character, activity)] = when;
            Save();
        }
    }

    public void Clear(string character, string activity)
    {
        lock (gate)
            if (Load().Remove(MemoryActivityLog.Key(character, activity)))
                Save();
    }

    private Dictionary<string, DateTimeOffset> Load()
    {
        if (marks is not null)
            return marks;
        try
        {
            marks = File.Exists(path)
                ? JsonSerializer.Deserialize<Dictionary<string, DateTimeOffset>>(File.ReadAllText(path)) ?? []
                : [];
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
        {
            // A damaged file only loses manual marks: start again rather than failing every command.
            marks = [];
        }
        return marks;
    }

    private void Save()
    {
        // Marks older than two weeks can no longer match any reset period.
        var limit = DateTimeOffset.UtcNow.AddDays(-14);
        foreach (var old in marks!.Where(entry => entry.Value < limit).Select(entry => entry.Key).ToArray())
            marks.Remove(old);
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(marks));
        File.Move(temporary, path, overwrite: true);
    }
}
