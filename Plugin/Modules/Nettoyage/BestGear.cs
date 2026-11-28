// Best gear per class and slot, by item level: what `nettoyage` keeps. Two rings per class; a two-handed weapon
// competes with one-handed main hands. Worn gear and gear-set items take part (they may be the best already).

using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

internal sealed class BestGear
{
    private const uint MainHand = 1, TwoHanded = 13, Ring = 12;

    /// <summary>Kept items, (id, HQ) → the classes they are the best for ("MBL, ÉRU").</summary>
    internal Dictionary<(uint Id, bool Hq), string> Kept { get; } = [];
    private readonly Dictionary<(uint Id, bool Hq), string> better = [];

    /// <summary>Why an item is not kept: "MBL garde Bague X (iLvl 780)".</summary>
    internal string Better((uint Id, bool Hq) key) => better.GetValueOrDefault(key, "une meilleure pièce existe pour chacune de ses classes");

    internal static BestGear Compute(GameCatalog data, IEnumerable<(uint Id, bool Hq)> owned)
    {
        var items = data.Sheet<Item>();
        var categories = data.Sheet<ClassJobCategory>();
        var jobs = data.Sheet<ClassJob>().Where(job => job.RowId > 0 && !job.Abbreviation.IsEmpty).ToArray();
        var abbreviations = jobs.ToDictionary(job => job.RowId, job => data.ClassJobAbbreviation(job.RowId) ?? "");
        var membersByCategory = new Dictionary<uint, ClassJob[]>();
        ClassJob[] Members(uint category)
        {
            if (membersByCategory.TryGetValue(category, out var found))
                return found;
            var row = categories.GetRowOrDefault(category);
            return membersByCategory[category] = row is null ? [] : jobs.Where(job =>
                QuestAvailability.CategoryColumns.TryGetValue(abbreviations[job.RowId], out var column) && column.GetValue(row.Value) is true).ToArray();
        }

        var candidates = owned.Distinct()
            .Select(key => (Key: key, Row: items.GetRowOrDefault(key.Id)))
            .Where(entry => entry.Row is { EquipSlotCategory.RowId: > 0 } row && row.LevelItem.RowId > 0)
            .Select(entry => (entry.Key, Row: entry.Row!.Value))
            .ToArray();
        var result = new BestGear();
        var ranking = new Dictionary<(uint Job, uint Slot), List<((uint Id, bool Hq) Key, Item Row)>>();
        foreach (var candidate in candidates)
        {
            var slot = candidate.Row.EquipSlotCategory.RowId == TwoHanded ? MainHand : candidate.Row.EquipSlotCategory.RowId;
            foreach (var job in Members(candidate.Row.ClassJobCategory.RowId))
            {
                if (!ranking.TryGetValue((job.RowId, slot), out var list))
                    ranking[(job.RowId, slot)] = list = [];
                list.Add(candidate);
            }
        }
        var keptFor = new Dictionary<(uint, bool), List<string>>();
        foreach (var ((job, slot), list) in ranking)
        {
            var ordered = list.OrderByDescending(entry => entry.Row.LevelItem.RowId).ThenByDescending(entry => entry.Key.Hq).ToList();
            var keep = ordered.Take(slot == Ring ? 2 : 1).ToList();
            var label = jobs.First(entry => entry.RowId == job).Abbreviation.ExtractText();
            foreach (var entry in keep)
            {
                if (!keptFor.TryGetValue(entry.Key, out var labels))
                    keptFor[entry.Key] = labels = [];
                labels.Add(label);
            }
            foreach (var entry in ordered.Skip(keep.Count))
                result.better.TryAdd(entry.Key, $"{label} garde {keep[0].Row.Name.ExtractText()} (iLvl {keep[0].Row.LevelItem.RowId})");
        }
        foreach (var (key, labels) in keptFor)
            result.Kept[key] = string.Join(", ", labels.Distinct().Take(6)) + (labels.Distinct().Count() > 6 ? "…" : "");
        return result;
    }
}
