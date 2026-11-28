// Small helpers shared by the collection modules (French number formatting, name matching).

using System.Globalization;

namespace GuideFFXIVTerminal;

internal static class CollectionsText
{
    internal static readonly CultureInfo French = CultureInfo.GetCultureInfo("fr-FR");

    /// <summary>"33,8 %" (one decimal at most, French decimal comma).</summary>
    internal static string Percent(int part, int total) =>
        total <= 0 ? "0 %" : $"{(100d * part / total).ToString("0.#", French)} %";

    internal static string Count(long value) => value.ToString("N0", French).Replace('\u202f', '\u00a0');

    /// <summary>Lower case, no accents, single spaces: the form used to compare player input with game names.</summary>
    internal static string Key(string text) => QuestGraph.Normalize(text);

    /// <summary>True when every word typed by the player appears in the name (accent and case insensitive).</summary>
    internal static bool Contains(string name, string query)
    {
        var key = Key(query);
        return key.Length == 0 || Key(name).Contains(key, StringComparison.Ordinal);
    }

    /// <summary>Adds at most <paramref name="max"/> lines and a "… et N autres" tail telling how to see more.</summary>
    internal static void AddCapped(List<string> lines, IReadOnlyList<string> items, int max, string more)
    {
        lines.AddRange(items.Take(max));
        if (items.Count > max)
            lines.Add($"  … et {items.Count - max} autres : {more}");
    }

    /// <summary>First word(s) of the query that equal a keyword (the keyword may also be given as a flag).</summary>
    internal static bool HasWord(GuideRequest request, string word) =>
        request.Flag(word) || Key(request.Query).Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains(word);

    /// <summary>The query without the given keywords.</summary>
    internal static string Without(string query, params string[] words)
    {
        var skip = words.Select(Key).ToHashSet();
        return string.Join(' ', query.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(word => !skip.Contains(Key(word))));
    }
}
