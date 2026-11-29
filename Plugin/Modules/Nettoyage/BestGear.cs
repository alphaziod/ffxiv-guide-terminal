// Best gear per class and slot, by item level: what `nettoyage` keeps. Two rings per class; a two-handed weapon
// competes with one-handed main hands. Worn gear and gear-set items take part (they may be the best already).
//
// Per class, with its current level: the best piece the class can wear NOW is kept, and every piece bought ahead
// (required level above the current one but at most 10 levels ahead, better than what it can wear) is kept too.
// A class never played (level 1 or unread) keeps only its single best piece. Seen in game: keeping every piece
// "for later" kept 126 pieces for level-1 classes.

using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

internal sealed class BestGear
{
    private const uint MainHand = 1, TwoHanded = 13, Ring = 12;
    private const int AheadWindow = 10;

    /// <summary>Kept because a class actually played (level above 1) can wear it now or soon.</summary>
    internal HashSet<(uint Id, bool Hq)> KeptForPlayed { get; } = [];

    /// <summary>Kept items, (id, HQ) → the classes they are the best for ("MBL, ÉRU").</summary>
    internal Dictionary<(uint Id, bool Hq), string> Kept { get; } = [];
    private readonly Dictionary<(uint Id, bool Hq), string> better = [];

    /// <summary>Why an item is not kept: "MBL garde Bague X (iLvl 780)".</summary>
    internal string Better((uint Id, bool Hq) key) => better.GetValueOrDefault(key) ?? Loc.T("une meilleure pièce existe pour chacune de ses classes");

    internal static BestGear Compute(GameCatalog data, IEnumerable<(uint Id, bool Hq)> owned, IReadOnlyDictionary<uint, int>? levels = null)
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
            var label = jobs.First(entry => entry.RowId == job).Abbreviation.ExtractText();
            var level = levels?.GetValueOrDefault(job) ?? 0;
            var count = slot == Ring ? 2 : 1;
            List<((uint Id, bool Hq) Key, Item Row)> keep;
            var ahead = new List<((uint Id, bool Hq) Key, Item Row)>();
            if (level <= 1)
                keep = ordered.Take(count).ToList();
            else
            {
                keep = ordered.Where(entry => entry.Row.LevelEquip <= level).Take(count).ToList();
                var bestNow = keep.Count == 0 ? 0 : keep.Min(entry => entry.Row.LevelItem.RowId);
                ahead = ordered.Where(entry => entry.Row.LevelEquip > level && entry.Row.LevelEquip <= level + AheadWindow
                                               && entry.Row.LevelItem.RowId > bestNow).ToList();
                foreach (var entry in keep.Concat(ahead))
                    result.KeptForPlayed.Add(entry.Key);
            }
            foreach (var entry in keep)
                Add(entry.Key, level <= 1 ? Loc.F("{0} (classe pas encore jouée)", label) : label);
            foreach (var entry in ahead)
                Add(entry.Key, Loc.F("{0} plus tard (niv. {1} requis, tu es niv. {2})", label, entry.Row.LevelEquip, level));
            var reference = keep.Count > 0 ? keep[0] : ahead.Count > 0 ? ahead[^1] : default;
            foreach (var entry in ordered.Except(keep).Except(ahead))
                result.better.TryAdd(entry.Key, reference.Row.RowId == 0 ? Loc.F("{0} n’en a pas l’usage", label)
                    : Loc.F("{0} garde {1} (iLvl {2})", label, reference.Row.Name.ExtractText(), reference.Row.LevelItem.RowId));
        }
        void Add((uint, bool) key, string label)
        {
            if (!keptFor.TryGetValue(key, out var labels))
                keptFor[key] = labels = [];
            labels.Add(label);
        }
        foreach (var (key, labels) in keptFor)
            result.Kept[key] = string.Join(", ", labels.Distinct().Take(6)) + (labels.Distinct().Count() > 6 ? "…" : "");
        return result;
    }
}
