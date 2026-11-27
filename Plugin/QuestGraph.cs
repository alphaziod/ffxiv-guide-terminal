// Quest prerequisite graph: series, ordering and the list of missing prerequisites.

using System.Globalization;
using System.Text;

namespace GuideFFXIVTerminal;

internal record QuestNode(uint Id, string Name, uint Genre, uint[] Previous, bool Any, int Sort);
internal record QuestRequirements(List<uint> Required, List<uint[]> Alternatives);

internal sealed class QuestGraph(IEnumerable<QuestNode> rows)
{
    internal Dictionary<uint, QuestNode> Quests { get; } = rows.ToDictionary(row => row.Id);

    internal IReadOnlyList<uint> Chain(uint anchor)
    {
        var genre = Quests[anchor].Genre;
        var members = Quests.Values.Where(row => row.Genre == genre).ToArray();
        var children = members.SelectMany(row => row.Previous.Select(id => (id, row.Id))).ToLookup(pair => pair.id, pair => pair.Id);
        var pending = new Queue<uint>();
        var visited = new HashSet<uint>();
        pending.Enqueue(anchor);
        while (pending.TryDequeue(out var id))
        {
            if (!Quests.TryGetValue(id, out var node) || node.Genre != genre || !visited.Add(id))
                continue;
            foreach (var neighbor in node.Previous.Concat(children[id]))
                pending.Enqueue(neighbor);
        }
        return Order(visited);
    }

    internal IReadOnlyList<uint> Order(IEnumerable<uint> ids)
    {
        var included = ids.ToHashSet();
        var visited = new HashSet<uint>();
        var ordered = new List<uint>();
        foreach (var quest in included.Select(id => Quests[id]).OrderBy(q => q.Sort).ThenBy(q => q.Id))
            Visit(quest.Id);
        return ordered;

        void Visit(uint id)
        {
            if (!included.Contains(id) || !visited.Add(id))
                return;
            foreach (var previous in Quests[id].Previous)
                Visit(previous);
            ordered.Add(id);
        }
    }

    internal QuestRequirements Requirements(uint target, Func<uint, bool> done)
    {
        var visited = new HashSet<uint>();
        var result = new QuestRequirements([], []);
        Visit(target);
        return result;

        void Visit(uint id)
        {
            if (!visited.Add(id) || !Quests.TryGetValue(id, out var node))
                return;
            var missing = node.Previous.Where(previous => !done(previous)).ToArray();
            if (node.Any && missing.Length != node.Previous.Length)
                return;
            if (node.Any && missing.Length > 1)
            {
                // A shared prerequisite is still required whichever alternative the player follows.
                var choices = missing.Select(choice => MandatoryAncestors(choice, [])).ToArray();
                var common = choices[0];
                foreach (var choice in choices.Skip(1))
                    common.IntersectWith(choice);
                foreach (var previous in Order(common))
                {
                    Visit(previous);
                    if (!result.Required.Contains(previous))
                        result.Required.Add(previous);
                }
                result.Alternatives.Add(missing);
                return;
            }
            foreach (var previous in missing)
            {
                Visit(previous);
                if (previous != target && !result.Required.Contains(previous))
                    result.Required.Add(previous);
            }
        }

        HashSet<uint> MandatoryAncestors(uint id, HashSet<uint> seen)
        {
            var found = new HashSet<uint>();
            if (!seen.Add(id) || !Quests.TryGetValue(id, out var node))
                return found;
            var missing = node.Previous.Where(previous => !done(previous)).ToArray();
            if (node.Any && (missing.Length != node.Previous.Length || missing.Length > 1))
                return found;
            foreach (var previous in missing.Where(Quests.ContainsKey))
            {
                found.Add(previous);
                found.UnionWith(MandatoryAncestors(previous, seen));
            }
            return found;
        }
    }

    internal string Name(uint id) => Quests.TryGetValue(id, out var node) ? node.Name : $"Quête #{id}";

    internal string Display(uint id) => $"{Name(id)} [#{id}]";


    internal static string Normalize(string input)
    {
        var text = input.ToLowerInvariant().Replace("œ", "oe").Replace("æ", "ae").Normalize(NormalizationForm.FormD);
        var result = new StringBuilder(text.Length);
        var space = false;
        foreach (var character in text)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) == UnicodeCategory.NonSpacingMark)
                continue;
            if (!char.IsLetterOrDigit(character))
            {
                space = result.Length > 0;
                continue;
            }
            if (space)
                result.Append(' ');
            result.Append(character);
            space = false;
        }
        return result.ToString();
    }
}
