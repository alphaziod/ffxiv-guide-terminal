// Helpers shared by the "systems" modules (allies, compagnie, inventaire, ventes, chocobo, mirage…):
// local JSON caches, age formatting, NPC and shop lookups built once per catalog.

using System.Runtime.CompilerServices;
using System.Text.Json;
using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

/// <summary>
/// A small JSON file kept per character: `StorageDirectory/&lt;module&gt;/&lt;CharacterKey&gt;/&lt;file&gt;`.
/// Written atomically (temp file then move). Without a storage directory (tests) it lives in memory.
/// </summary>
internal sealed class LocalCache<T>(string? storage, string module, string characterKey, string file) where T : class
{
    private static readonly Dictionary<string, string> Memory = [];
    private static readonly object Gate = new();
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = false };

    private string Key => $"{module}/{characterKey}/{file}";
    private string? Path => storage is null || characterKey.Length == 0 ? null
        : System.IO.Path.Combine(storage, module, characterKey, file);

    internal T? Load()
    {
        try
        {
            lock (Gate)
            {
                string? json;
                if (Path is null)
                    Memory.TryGetValue(Key, out json);
                else
                    json = File.Exists(Path) ? File.ReadAllText(Path) : null;
                return json is null ? null : JsonSerializer.Deserialize<T>(json, Options);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    /// <summary>Saves the value; returns false when the disk refused (the answer still works from memory).</summary>
    internal bool Save(T value)
    {
        var json = JsonSerializer.Serialize(value, Options);
        lock (Gate)
        {
            if (Path is null)
            {
                Memory[Key] = json;
                return true;
            }
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
                var temporary = Path + ".tmp";
                File.WriteAllText(temporary, json);
                File.Move(temporary, Path, true);
                return true;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }

    /// <summary>Forgets the in-memory copy (tests only).</summary>
    internal static void ClearMemory()
    {
        lock (Gate)
            Memory.Clear();
    }
}

internal static class SystemeText
{
    /// <summary>"il y a 3 min", "il y a 2 h", "il y a 5 j".</summary>
    internal static string Age(DateTimeOffset readAt, DateTimeOffset now)
    {
        var span = now - readAt;
        if (span < TimeSpan.Zero)
            span = TimeSpan.Zero;
        return span.TotalMinutes < 1 ? Loc.T("il y a moins d’une minute")
            : span.TotalHours < 1 ? Loc.F("il y a {0} min", (int)span.TotalMinutes)
            : span.TotalDays < 1 ? Loc.F("il y a {0} h", (int)span.TotalHours)
            : Loc.F("il y a {0} j", (int)span.TotalDays);
    }

    /// <summary>"… et 12 autres : `commande`" line when a list was capped.</summary>
    internal static string More(int hidden, string hint) => hidden > 1 ? Loc.F("… et {0} autres : {1}", hidden, hint) : Loc.F("… et {0} autre : {1}", hidden, hint);

    /// <summary>A space name of the inventory (kept in French in the data) in the answer language.</summary>
    internal static string Space(string space) => space switch
    {
        "sacs" => Loc.T("sacs"),
        "équipement porté" => Loc.T("équipement porté"),
        "arsenal" => Loc.T("arsenal"),
        "sacoche" => Loc.T("sacoche"),
        "sacoche premium" => Loc.T("sacoche premium"),
        "cristaux" => Loc.T("cristaux"),
        "objets-clés" => Loc.T("objets-clés"),
        _ when space.StartsWith("servant ", StringComparison.Ordinal) => Loc.F("servant {0}", space["servant ".Length..]),
        _ => space,
    };

    /// <summary>Drops the private-use icon glyphs the game puts in some names and trims the result.</summary>
    internal static string Clean(string text) => new string(text.Where(character => character is < '\uE000' or > '\uF8FF').ToArray()).Trim();

    internal static string ItemName(GameCatalog data, uint itemId) =>
        data.Sheet<Item>().GetRowOrDefault(itemId) is { } item && !item.Name.IsEmpty ? item.Name.ExtractText() : Loc.F("objet #{0}", itemId);
}

/// <summary>NPC lookups used by several modules, built once per catalog.</summary>
internal sealed class NpcIndex
{
    private static readonly ConditionalWeakTable<GameCatalog, NpcIndex> Cache = [];
    private const byte NpcLevelType = 8;

    /// <summary>The index holds Locator texts in the game language it was built for.</summary>
    private readonly Lumina.Data.Language language = Loc.GameLanguage;

    private readonly ILookup<uint, Level> levels;
    private readonly ILookup<uint, uint> npcsBySpecialShop;
    private readonly Locator locator;

    internal static NpcIndex For(GameCatalog data)
    {
        if (Cache.TryGetValue(data, out var known) && known.language == Loc.GameLanguage)
            return known;
        Cache.Remove(data);
        var built = new NpcIndex(data);
        Cache.Add(data, built);
        return built;
    }

    private NpcIndex(GameCatalog data)
    {
        levels = data.Sheet<Level>().Where(row => row.Type == NpcLevelType && row.Territory.RowId > 0).ToLookup(row => row.Object.RowId);
        npcsBySpecialShop = data.Sheet<ENpcBase>()
            .SelectMany(npc => npc.ENpcData.Where(entry => entry.RowId > 0 && entry.Is<SpecialShop>()).Select(entry => (Shop: entry.RowId, Npc: npc.RowId)))
            .Distinct().ToLookup(pair => pair.Shop, pair => pair.Npc);
        locator = new Locator(data);
        Data = data;
    }

    private GameCatalog Data { get; }

    /// <summary>NPCs holding a SpecialShop row.</summary>
    internal IEnumerable<uint> NpcsOfShop(uint shopId) => npcsBySpecialShop[shopId];

    /// <summary>"Nom — Zone (X · Y) · éthérite …" for an NPC (ENpcResident row), or just the name when it has no position.</summary>
    internal (string Name, string? Where, Level? Level) Describe(uint npcId)
    {
        var name = Data.Sheet<ENpcResident>().GetRowOrDefault(npcId)?.Singular.ExtractText() ?? Loc.F("PNJ #{0}", npcId);
        var level = levels[npcId].Cast<Level?>().FirstOrDefault();
        return (name, level is null ? null : locator.Describe(level, name), level);
    }
}
