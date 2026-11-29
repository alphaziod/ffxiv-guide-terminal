using System.Globalization;
using System.Reflection;
using System.Text.Json;
using Lumina.Data;

namespace GuideFFXIVTerminal;

/// <summary>Languages of the answers: the four of the game's Party Finder. French is the source: every text is
/// written in French and that exact text is the key of the embedded Locales/&lt;lang&gt;.json catalogues.</summary>
internal static class Loc
{
    internal static readonly string[] Languages = ["fr", "en", "de", "ja"];
    private static readonly AsyncLocal<string?> current = new();
    private static readonly Dictionary<string, IReadOnlyDictionary<string, string>> catalogues = new();
    private static readonly object gate = new();

    /// <summary>Language of the request being answered (fr when the terminal did not say, like older terminals).</summary>
    internal static string Lang
    {
        get => current.Value ?? "fr";
        set => current.Value = Normalize(value);
    }

    internal static string Normalize(string? code) => code?.Trim().ToLowerInvariant() switch
    {
        "en" or "de" or "ja" => code.Trim().ToLowerInvariant(),
        _ => "fr",
    };

    /// <summary>Game data language matching the answer language (names of quests, items, zones…).</summary>
    internal static Language GameLanguage => Lang switch
    {
        "en" => Language.English,
        "de" => Language.German,
        "ja" => Language.Japanese,
        _ => Language.French,
    };

    /// <summary>The French text in the current language (the French text itself when no translation exists).</summary>
    internal static string T(string french)
    {
        if (Lang == "fr")
            return french;
        return Catalogue(Lang).TryGetValue(french, out var text) && !string.IsNullOrWhiteSpace(text) ? text : french;
    }

    /// <summary>T, then string.Format with {0}, {1}… (same placeholders in every language).</summary>
    internal static string F(string french, params object?[] values) =>
        string.Format(CultureInfo.InvariantCulture, T(french), values);

    private static IReadOnlyDictionary<string, string> Catalogue(string language)
    {
        lock (gate)
        {
            if (catalogues.TryGetValue(language, out var known))
                return known;
            var loaded = new Dictionary<string, string>();
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream($"GuideFFXIVTerminal.Locales.{language}.json");
            if (stream is not null)
                loaded = JsonSerializer.Deserialize<Dictionary<string, string>>(stream) ?? loaded;
            catalogues[language] = loaded;
            return loaded;
        }
    }
}
