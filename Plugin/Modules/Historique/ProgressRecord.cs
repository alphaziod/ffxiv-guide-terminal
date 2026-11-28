// One saved picture of the character's progress, and the local store that keeps them.
//
// Records are plain JSON files, one per record, in <plugin folder>/historique/<character key>/.
// The key is an anonymous hash of the character id, so two characters never share a history
// and no name is written to disk. Nothing here is sent anywhere.

using System.Collections.Concurrent;
using System.Text.Json;

namespace GuideFFXIVTerminal;

/// <summary>Progress of one character at one moment. Every collection is a plain id list.</summary>
internal sealed record ProgressRecord
{
    public int Version { get; init; } = 1;
    public DateTimeOffset Time { get; init; }
    public uint[] Quests { get; init; } = [];
    /// <summary>ClassJob row → level (0 = not started).</summary>
    public Dictionary<uint, int> Jobs { get; init; } = [];
    /// <summary>BeastTribe row → [rank, points].</summary>
    public Dictionary<uint, int[]> Reputations { get; init; } = [];
    /// <summary>AetherCurrentCompFlgSet rows where flying is unlocked.</summary>
    public uint[] FlyingZones { get; init; } = [];
    /// <summary>Attuned aether currents in zones where flying is not unlocked yet.</summary>
    public uint[] Currents { get; init; } = [];
    public uint[] Aetherytes { get; init; } = [];
    /// <summary>Collection label → [owned, total].</summary>
    public Dictionary<string, int[]> Collections { get; init; } = [];
    /// <summary>Currency item → amount.</summary>
    public Dictionary<uint, int> Currencies { get; init; } = [];
    public uint[] UnlockedDuties { get; init; } = [];
    public uint[] CompletedDuties { get; init; } = [];

    /// <summary>Parts that could not be read when the record was taken (so a "+0" is not misread).</summary>
    public string[] Missing { get; init; } = [];
}

/// <summary>Reads and writes the records of one character.</summary>
internal sealed class ProgressStore
{
    /// <summary>Records kept in full; older ones are thinned to one per day.</summary>
    private static readonly TimeSpan FullDetail = TimeSpan.FromDays(45);

    /// <summary>In-memory stores used when the plugin folder is unknown (tests).</summary>
    private static readonly ConcurrentDictionary<string, List<ProgressRecord>> Memory = new();

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = false };

    private readonly string? folder;
    private readonly string key;

    internal ProgressStore(string? storageDirectory, string characterKey)
    {
        key = characterKey.Length > 0 ? characterKey : "inconnu";
        folder = storageDirectory is null ? null : Path.Combine(storageDirectory, "historique", key);
    }

    /// <summary>All records, oldest first.</summary>
    internal IReadOnlyList<ProgressRecord> All()
    {
        if (folder is null)
            return Memory.GetOrAdd(key, _ => []).OrderBy(record => record.Time).ToArray();
        if (!Directory.Exists(folder))
            return [];
        var records = new List<ProgressRecord>();
        foreach (var file in Directory.EnumerateFiles(folder, "*.json"))
        {
            try
            {
                if (JsonSerializer.Deserialize<ProgressRecord>(File.ReadAllText(file), Json) is { Version: 1 } record)
                    records.Add(record);
            }
            catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
            {
                // A damaged file is skipped: the other records stay usable.
            }
        }
        return records.OrderBy(record => record.Time).ToArray();
    }

    /// <summary>
    /// Saves the record. A record taken less than 30 minutes after the previous one replaces it,
    /// except the first record of a day, which is kept as that day's starting point.
    /// </summary>
    internal void Save(ProgressRecord record, TimeZoneInfo zone)
    {
        var all = All();
        var last = all.LastOrDefault();
        var replace = last is not null && record.Time - last.Time < TimeSpan.FromMinutes(30)
            && all.Count(other => Day(other.Time, zone) == Day(last.Time, zone)) > 1;
        if (folder is null)
        {
            var list = Memory.GetOrAdd(key, _ => []);
            lock (list)
            {
                if (replace)
                    list.RemoveAll(other => other.Time == last!.Time);
                list.Add(record);
            }
            return;
        }

        Directory.CreateDirectory(folder);
        if (replace)
            File.Delete(FileOf(last!));
        var path = FileOf(record);
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(record, Json));
        File.Move(temporary, path, overwrite: true);
        Thin(all, record.Time, zone);
    }

    /// <summary>Keeps one record per day for records older than <see cref="FullDetail"/>.</summary>
    private void Thin(IReadOnlyList<ProgressRecord> all, DateTimeOffset now, TimeZoneInfo zone)
    {
        foreach (var day in all.Where(record => now - record.Time > FullDetail).GroupBy(record => Day(record.Time, zone)))
            foreach (var extra in day.OrderBy(record => record.Time).Skip(1))
                File.Delete(FileOf(extra));
    }

    private string FileOf(ProgressRecord record) => Path.Combine(folder!, record.Time.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'") + ".json");

    internal static DateOnly Day(DateTimeOffset time, TimeZoneInfo zone) => DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time, zone).DateTime);
}
