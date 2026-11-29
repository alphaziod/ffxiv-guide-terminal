// `reliques [extension|job]`: relic weapon series, derived from the quest data.
//
// A relic series is a journal genre of the "Sagas des armes légendaires" category (plus the Manderville
// weapons). Each step is a quest whose reward is a per-job weapon (Quest.ItemRewardType 6 → QuestClassJobReward
// subrows, one per ClassJobCategory, with the weapon given and the items to bring). The stage reached by a job
// is the last step whose weapon for that job is owned or worn. Quest flags are not used for the stage: the game
// lets the same quests be redone for another job. Series without per-job weapon rewards are reported as such.

using System.Reflection;
using System.Runtime.CompilerServices;
using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

internal sealed partial class ReliquesModule : IGuideModule
{
    private const int Cap = 25;
    private static readonly ConditionalWeakTable<GameCatalog, RelicIndex> Indexes = [];

    public IReadOnlyCollection<string> Modes => ["reliques"];

    public ModuleNeeds Needs(GuideRequest request) => ModuleNeeds.Quests;

    /// <summary>One quest step of a series: the weapon each job receives and the items it asks for.</summary>
    internal sealed record Step(uint QuestId, string Name, int Level, IReadOnlyDictionary<uint, uint[]> WeaponsByJob,
        IReadOnlyDictionary<uint, (uint Item, int Amount)[]> RequiredByJob, uint[] ScriptItems);

    internal sealed record Series(uint Genre, string Name, string Expansion, uint ExpansionId, IReadOnlyList<Step> Steps, IReadOnlyList<uint> AllQuests);

    internal sealed class RelicIndex
    {
        internal Lumina.Data.Language Language { get; } = Loc.GameLanguage;
        internal IReadOnlyList<Series> Series { get; }
        internal IReadOnlyDictionary<uint, ClassJob> Jobs { get; }

        internal RelicIndex(GameCatalog data)
        {
            var classJobs = data.Sheet<ClassJob>().Where(job => job.RowId > 0 && !job.Name.IsEmpty).ToArray();
            // Base classes that have a job (GLA → PLD…) are left out: the job is what players ask for.
            var parents = classJobs.Where(job => job.ClassJobParent.RowId != job.RowId).Select(job => job.ClassJobParent.RowId).ToHashSet();
            Jobs = classJobs.Where(job => !parents.Contains(job.RowId) && data.ClassJobAbbreviation(job.RowId) is { Length: > 0 }).ToDictionary(job => job.RowId);

            // ClassJobCategory rows expose one boolean per job, named after its English abbreviation.
            var flags = typeof(ClassJobCategory).GetProperties().Where(property => property.PropertyType == typeof(bool)).ToDictionary(property => property.Name, StringComparer.Ordinal);
            var jobsOfCategory = new Dictionary<uint, uint[]>();
            uint[] JobsOf(uint category)
            {
                if (!jobsOfCategory.TryGetValue(category, out var jobs))
                {
                    var row = data.Sheet<ClassJobCategory>().GetRowOrDefault(category);
                    jobsOfCategory[category] = jobs = row is null ? [] : Jobs.Keys.Where(id => flags.TryGetValue(data.ClassJobAbbreviation(id)!, out var flag) && (bool)flag.GetValue(row.Value)!).ToArray();
                }
                return jobs;
            }

            var rewards = data.Subrows<QuestClassJobReward>().ToLookup(row => row.RowId);
            var graph = data.Graph;
            var items = data.Sheet<Item>();
            var series = new List<Series>();
            var genres = data.Sheet<JournalGenre>().Where(genre => genre.RowId > 0).ToArray();
            foreach (var genre in genres)
            {
                var category = data.Sheet<JournalCategory>().GetRowOrDefault(genre.JournalCategory.RowId)?.Name.ExtractText() ?? "";
                var genreName = genre.Name.ExtractText();
                var normalizedCategory = QuestGraph.Normalize(category);
                // Journal category 56 ("Sagas des armes légendaires") and genre 86 (Manderville weapons): ids hold in every game language.
                var isRelic = genre.JournalCategory.RowId == 56 || genre.RowId == 86
                    || normalizedCategory.Contains("sagas des armes legendaires", StringComparison.Ordinal)
                    || (QuestGraph.Normalize(genreName).StartsWith("armes", StringComparison.Ordinal) && QuestGraph.Normalize(genreName).Contains("manderville", StringComparison.Ordinal));
                if (!isRelic)
                    continue;
                var ids = graph.Quests.Values.Where(node => node.Genre == genre.RowId).Select(node => node.Id).ToArray();
                if (ids.Length == 0)
                    continue;
                var steps = new List<Step>();
                foreach (var id in graph.Order(ids))
                {
                    var quest = data.Sheet<Quest>().GetRowOrDefault(id);
                    if (quest is not { ItemRewardType: 6 } row)
                        continue;
                    var weapons = new Dictionary<uint, List<uint>>();
                    var required = new Dictionary<uint, List<(uint, int)>>();
                    foreach (var reference in row.Reward.Where(reference => reference.RowId > 0))
                        foreach (var sub in rewards[reference.RowId])
                            foreach (var job in JobsOf(sub.ClassJobCategory.RowId))
                            {
                                weapons.TryAdd(job, []);
                                weapons[job].AddRange(sub.RewardItem.Where(item => item.RowId > 0).Select(item => item.RowId));
                                required.TryAdd(job, []);
                                for (var slot = 0; slot < sub.RequiredItem.Count; slot++)
                                    if (sub.RequiredItem[slot].RowId > 0)
                                        required[job].Add((sub.RequiredItem[slot].RowId, Math.Max(1, (int)sub.RequiredAmount[slot])));
                            }
                    if (weapons.Count == 0)
                        continue;
                    steps.Add(new Step(id, SystemeText.Clean(row.Name.ExtractText()), row.ClassJobLevel.Count > 0 ? row.ClassJobLevel[0] : 0,
                        weapons.ToDictionary(pair => pair.Key, pair => pair.Value.Distinct().ToArray()),
                        required.ToDictionary(pair => pair.Key, pair => pair.Value.Distinct().ToArray()), data.QuestScriptItems(row).ToArray()));
                }
                var first = data.Sheet<Quest>().GetRowOrDefault(ids[0]);
                var expansionId = first?.Expansion.RowId ?? 0;
                series.Add(new Series(genre.RowId, genreName, data.Sheet<ExVersion>().GetRowOrDefault(expansionId)?.Name.ExtractText() ?? "", expansionId, steps, ids));
            }
            Series = series.OrderBy(entry => entry.ExpansionId).ThenBy(entry => entry.Genre).ToArray();
        }
    }

    /// <summary>Stage of a job in a series: index (1-based) of the last step whose weapon is held, 0 when none.</summary>
    private static RelicIndex IndexFor(GameCatalog data)
    {
        if (Indexes.TryGetValue(data, out var known) && known.Language == Loc.GameLanguage)
            return known;
        Indexes.Remove(data);
        var built = new RelicIndex(data);
        Indexes.Add(data, built);
        return built;
    }

    internal static int Stage(Series series, uint job, IReadOnlySet<uint> held)
    {
        var stage = 0;
        for (var index = 0; index < series.Steps.Count; index++)
            if (series.Steps[index].WeaponsByJob.TryGetValue(job, out var weapons) && weapons.Any(held.Contains))
                stage = index + 1;
        return stage;
    }

    public GuideReply Run(ModuleContext context, GuideRequest request)
    {
        var data = context.Data;
        var index = IndexFor(data);
        var snapshot = context.SnapshotAs<InventorySnapshot>();
        var held = (snapshot?.Mine?.Select(stack => stack.ItemId) ?? Enumerable.Empty<uint>()).Concat(context.Character.EquippedItems).ToHashSet();
        var itemsRead = snapshot?.Mine is not null || context.Character.EquippedItems.Count > 0;
        var query = QuestGraph.Normalize(request.Query);

        var series = index.Series.ToList();
        ClassJob? job = null;
        if (query.Length > 0)
        {
            var byExpansion = series.Where(entry => QuestGraph.Normalize(entry.Expansion) == query || QuestGraph.Normalize(entry.Expansion).Contains(query, StringComparison.Ordinal)).ToArray();
            var bySeries = series.Where(entry => QuestGraph.Normalize(entry.Name).Contains(query, StringComparison.Ordinal)).ToArray();
            var jobMatches = index.Jobs.Values.Where(candidate => QuestGraph.Normalize(candidate.Name.ExtractText()) == query
                || string.Equals(data.ClassJobAbbreviation(candidate.RowId), query, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (byExpansion.Length > 0)
                series = [.. byExpansion];
            else if (bySeries.Length > 0)
                series = [.. bySeries];
            else if (jobMatches.Length == 1)
                job = jobMatches[0];
            else
                return GuideReply.Error(Loc.F("« {0} » ne correspond à aucune extension, série de reliques ou job. Séries : {1}.", request.Query, string.Join(", ", index.Series.Select(entry => $"{entry.Name} ({entry.Expansion})"))));
        }

        var lines = new List<string>();
        if (!itemsRead)
            lines.Add(Loc.T("Armes possédées : non lues (inventaire indisponible) : les étapes ne peuvent pas être déterminées."));
        var rows = new List<object>();
        foreach (var entry in series)
        {
            if (entry.Steps.Count == 0)
            {
                lines.Add(Loc.F("{0} ({1}) — {2} quête(s) dans le journal, mais aucune ne donne d’arme par job dans les données : étapes par arme non dérivables (suite de quêtes : `suite \"{3}\"`).", entry.Name, entry.Expansion, entry.AllQuests.Count, entry.Name));
                rows.Add(new { serie = entry.Name, extension = entry.Expansion, etapes = 0, derivable = false });
                continue;
            }
            var perJob = index.Jobs.Keys.Where(id => entry.Steps.Any(step => step.WeaponsByJob.ContainsKey(id)))
                .Select(id => (Job: index.Jobs[id], Stage: Stage(entry, id, held))).ToArray();
            lines.Add(Loc.F("{0} ({1}) — {2} étapes d’arme · {3}/{4} jobs commencés", entry.Name, entry.Expansion, entry.Steps.Count, perJob.Count(state => state.Stage > 0), perJob.Length) +
                (itemsRead ? Loc.T(" · détecté (armes possédées ou portées) ; calculé (étapes depuis les quêtes)") : ""));
            if (job is null)
            {
                foreach (var (candidate, stage) in perJob.Where(state => state.Stage > 0).OrderByDescending(state => state.Stage).ThenBy(state => state.Job.RowId).Take(Cap))
                    lines.Add(Loc.F("  {0} : étape {1}/{2} — « {3} »", candidate.Name.ExtractText(), stage, entry.Steps.Count, entry.Steps[stage - 1].Name));
                if (perJob.All(state => state.Stage == 0))
                    lines.Add(Loc.T("  aucun job n’a d’arme de cette série dans les espaces lus."));
                rows.Add(new { serie = entry.Name, extension = entry.Expansion, etapes = entry.Steps.Count, derivable = true,
                    jobs = perJob.Where(state => state.Stage > 0).Select(state => new { job = state.Job.Name.ExtractText(), etape = state.Stage }) });
            }
            else
            {
                if (!entry.Steps.Any(step => step.WeaponsByJob.ContainsKey(job.Value.RowId)))
                {
                    lines.Add(Loc.F("  {0} : pas d’arme dans cette série.", job.Value.Name.ExtractText()));
                    continue;
                }
                var stage = Stage(entry, job.Value.RowId, held);
                lines.Add(Loc.F("  {0} : étape {1}/{2}", job.Value.Name.ExtractText(), stage, entry.Steps.Count) + (stage > 0 ? Loc.F(" — « {0} »", entry.Steps[stage - 1].Name) : Loc.T(" — aucune arme de la série dans les espaces lus")));
                var remaining = entry.Steps.Skip(stage).ToArray();
                foreach (var (step, number) in remaining.Select((step, offset) => (step, stage + offset + 1)).Take(Cap))
                {
                    var weapon = step.WeaponsByJob[job.Value.RowId].Select(id => SystemeText.ItemName(data, id)).FirstOrDefault();
                    lines.Add(Loc.F("    {0}. « {1} » [#{2}] niv. {3}", number, step.Name, step.QuestId, step.Level) + (weapon is null ? "" : " → " + weapon));
                    var materials = step.RequiredByJob.GetValueOrDefault(job.Value.RowId, [])
                        .Select(item => Loc.F("{0} ×{1} (possédé {2})", SystemeText.ItemName(data, item.Item), item.Amount, context.Character.InventoryCount(item.Item)))
                        .Concat(step.ScriptItems.Select(item => Loc.F("{0} (possédé {1})", SystemeText.ItemName(data, item), context.Character.InventoryCount(item)))).Distinct().ToArray();
                    if (materials.Length > 0)
                        lines.Add(Loc.F("       à apporter : {0}{1} · calculé", string.Join(" ; ", materials.Take(6)), materials.Length > 6 ? " …" : ""));
                }
                if (remaining.Length > Cap)
                    lines.Add("    " + SystemeText.More(remaining.Length - Cap, Loc.F("`suite \"{0}\"`", entry.Name)));
                rows.Add(new { serie = entry.Name, extension = entry.Expansion, job = job.Value.Name.ExtractText(), etape = stage, etapes = entry.Steps.Count,
                    restantes = remaining.Select(step => new { quete = step.QuestId, nom = step.Name, niveau = step.Level }) });
            }
        }
        lines.Add(Loc.T("Limites : les matériaux ne sont donnés que quand la quête les expose (objets à apporter) ; les étapes de farm (ALÉA, Eurêka, Bozja) et les carnets de reliques ne sont pas lus."));
        return new GuideReply(true, lines) { Data = new { series = rows, armesLues = itemsRead } };
    }
}
