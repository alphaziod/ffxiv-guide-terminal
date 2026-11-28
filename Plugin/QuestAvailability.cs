// Decides whether a quest can be taken now, and why not.
//
// Every rule is a small method that adds French reasons to one of three lists:
//   blockers  — a known condition is not met (the quest is "bloquée");
//   unknowns  — a condition exists that the client data cannot settle ("à confirmer");
//   exclusion — the quest will never be offered to this character: a choice already closed it,
//               it belongs to another starting class or city, or it unlocks a class or job the
//               character already has (the other variant of the unlock was done). Exclusions
//               propagate: a quest that needs an excluded quest (or all of its alternatives) is
//               excluded too, so obsolete branches leave the totals.
// A quest whose only problem is the active job, while another job the player owns qualifies,
// is "accessible en changeant de job".

using System.Reflection;
using System.Text.RegularExpressions;
using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

internal sealed record QuestAccess(string[] Blockers, string[] Unknowns, string? Exclusion = null, string? JobSwitch = null)
{
    internal const string ClosedByChoice = "choix déjà fait";
    internal const string OtherStartLabel = "autre départ du personnage";
    internal const string AlreadyUnlockedLabel = "classe ou job déjà débloqué";

    /// <summary>The quest can no longer, or will never, be offered to this character.</summary>
    internal bool Excluded => Exclusion is not null;

    internal string Status =>
        Exclusion is { } why ? $"exclue ({why})"
        : Blockers.Length > 0 ? "bloquée"
        : Unknowns.Length > 0 ? "accessibilité à confirmer"
        : JobSwitch is not null ? "accessible en changeant de job"
        : "accessible";
}

internal sealed class QuestAvailability
{
    /// <summary>Class unlock quests appear once the starting class reaches this level.</summary>
    private const int ClassUnlockLevel = 10;
    private const uint FirstQuestRowId = 65_536;

    internal static readonly Dictionary<string, PropertyInfo> CategoryColumns = typeof(ClassJobCategory).GetProperties()
        .Where(property => property.PropertyType == typeof(bool))
        .ToDictionary(property => property.Name, StringComparer.Ordinal);

    private readonly GameCatalog data;
    private readonly ICharacter character;
    private readonly StartProfile start;
    private readonly Dictionary<uint, QuestAccess> checks = [];
    private readonly Dictionary<uint, Exclusion?> unreachable = [];
    private readonly Dictionary<uint, int> jobLevels = [];
    private readonly Dictionary<uint, ClassJob[]> categoryMembers = [];

    internal QuestAvailability(GameCatalog data, ICharacter character)
    {
        this.data = data;
        this.character = character;
        start = StartProfile.Of(data, character);
    }

    /// <summary>Starting class and city used by the rules, with the evidence behind them (for `perso`).</summary>
    internal IEnumerable<string> DescribeStart()
    {
        var done = data.StarterQuests.Where(starter => character.Completed(starter.Id)).Select(starter => data.Graph.Display(starter.Id)).ToArray();
        yield return $"Classe de départ retenue : {(start.ClassId == 0 ? "inconnue" : JobName(start.ClassId))} (lue en jeu : {(character.FirstClassId == 0 ? "aucune" : JobName(character.FirstClassId))}).";
        yield return $"Cité de départ retenue : {(start.City is { } city ? StartProfile.CityName(city) : "inconnue")} (lue en jeu : {(character.StartTownId == 0 ? "aucune" : data.Sheet<Town>().GetRowOrDefault(character.StartTownId)?.Name.ExtractText() ?? "aucune")}).";
        yield return done.Length == 0 ? "Aucune quête d’introduction terminée trouvée." : $"Quêtes d’introduction terminées : {string.Join(", ", done)}.";
    }

    /// <summary>State of a quest for this character. Results are cached for the current request.</summary>
    internal QuestAccess Check(Quest quest)
    {
        if (!checks.TryGetValue(quest.RowId, out var access))
            checks[quest.RowId] = access = Evaluate(quest);
        return access;
    }

    private QuestAccess Evaluate(Quest quest)
    {
        var blockers = new List<string>();
        var unknowns = new List<string>();

        if (Unreachable(quest.RowId) is { } exclusion)
            return new QuestAccess([exclusion.Reason + "."], [], exclusion.Kind);

        CheckPrerequisites(quest, blockers);
        var jobSwitch = CheckJob(quest, blockers, unknowns);
        CheckReputation(quest, blockers, unknowns);
        CheckZodiacWeapon(quest, blockers, unknowns);
        CheckExpansion(quest, blockers);
        CheckGrandCompany(quest, blockers, unknowns);
        CheckOtherConditions(quest, unknowns);
        CheckMounts(quest, blockers, unknowns);
        return new QuestAccess(blockers.ToArray(), unknowns.ToArray(), null, jobSwitch);
    }

    // ── Mounts the server checks (not described in the game sheets) ───────────

    /// <summary>
    /// Quests the NPC only offers once some mounts are learned. The sheets do not describe it (server check), so the
    /// list is written here: Kirin's quest asks for the six mounts of the A Realm Reborn extreme trials.
    /// Seen in game: the quest was shown "accessible" while two of the mounts were missing.
    /// </summary>
    internal static readonly IReadOnlyDictionary<uint, string[]> MountGatedQuests = new Dictionary<uint, string[]>
    {
        [65968] = ["Aithon", "Xanthos", "Gullfaxi", "Enbarr", "Markab", "Boréas"],   // Qui se ressemble s'assemble → Kirin
    };

    private void CheckMounts(Quest quest, List<string> blockers, List<string> unknowns)
    {
        if (!MountGatedQuests.TryGetValue(quest.RowId, out var names))
            return;
        var mounts = CollectionCatalog.For(data).Kinds.First(kind => kind.Key == "montures").Entries;
        var items = data.Sheet<Item>();
        var missing = new List<string>();
        var unread = new List<string>();
        foreach (var name in names)
        {
            var entry = mounts.FirstOrDefault(mount => string.Equals(mount.Name, name, StringComparison.OrdinalIgnoreCase));
            var whistle = entry?.Items.Select(id => items.GetRowOrDefault(id)).FirstOrDefault(row => row is not null);
            switch (whistle is { } row ? character.ItemUnlocked(row) : null)
            {
                case true: break;
                case false: missing.Add(name); break;
                default: unread.Add(name); break;
            }
        }
        if (missing.Count > 0)
            blockers.Add($"montures à posséder : {string.Join(", ", missing)} (condition du serveur, absente des données du jeu ; lue sur tes montures).");
        if (unread.Count > 0)
            unknowns.Add($"montures à posséder, état non lu : {string.Join(", ", unread)}.");
    }

    // ── Prerequisites and choices ─────────────────────────────────────────────

    private void CheckPrerequisites(Quest quest, List<string> blockers)
    {
        var node = data.Graph.Quests[quest.RowId];
        var missing = node.Previous.Where(id => !Satisfied(id)).ToArray();
        // PreviousQuestJoin 2 = "any one of them"; otherwise all of them are needed.
        var stillLocked = missing.Length > 0 && (!node.Any || missing.Length == node.Previous.Length);
        if (!stillLocked)
            return;
        // Alternatives that can no longer be done are not worth showing.
        var shown = node.Any ? missing.Where(id => !IsUnreachable(id)).DefaultIfEmpty(missing[0]).ToArray() : missing;
        var label = node.Any && shown.Length > 1 ? "une des quêtes prérequises" : "quête prérequise";
        blockers.Add($"{label} : {string.Join(node.Any ? " / " : ", ", shown.Select(data.Graph.Display))}.");
    }

    /// <summary>
    /// Why a quest can never be offered to this character. <paramref name="CountsAsDone"/> marks an
    /// obsolete unlock variant: the class it unlocks is already owned, so quests that follow it are
    /// still open (the game checks the class, not which variant unlocked it).
    /// </summary>
    private sealed record Exclusion(string Kind, string Reason, bool CountsAsDone = false);

    /// <summary>A prerequisite that no longer stands in the way: completed, or an obsolete unlock variant.</summary>
    internal bool Satisfied(uint id) => character.Completed(id) || Unreachable(id) is { CountsAsDone: true };

    /// <summary>
    /// Why the quest will never be offered to this character (null if it still can be).
    /// Direct reasons come first; otherwise the quest inherits the exclusion of a required
    /// prerequisite, or of all its alternatives.
    /// </summary>
    private Exclusion? Unreachable(uint id)
    {
        if (unreachable.TryGetValue(id, out var known))
            return known;
        unreachable[id] = null; // guards against prerequisite cycles
        var exclusion = ComputeUnreachable(id);
        unreachable[id] = exclusion;
        return exclusion;
    }

    /// <summary>Public form used by the series view and the zone totals.</summary>
    internal bool IsUnreachable(uint id) => Unreachable(id) is not null;

    private Exclusion? ComputeUnreachable(uint id)
    {
        if (character.Completed(id) || character.Sequence(id).HasValue || data.Sheet<Quest>().GetRowOrDefault(id) is not { } quest)
            return null;
        if (ClosedChoice(quest) is { } closed)
            return new Exclusion(QuestAccess.ClosedByChoice, closed);
        if (OtherStart(id) is { } elsewhere)
            return new Exclusion(QuestAccess.OtherStartLabel, elsewhere);
        // Class unlock variants (city openings are handled by OtherStart above). Each class has a
        // starting path (the quest asks to already be that class, e.g. ClsArc000) and a "join later"
        // path open to every class (e.g. ClsArc999, then 998 and 100).
        if (data.StarterQuest(id) is null && data.UnlockVariantOf(quest) is { } unlocked)
        {
            var startingPath = RequiresBeing(quest, unlocked);
            if (start.ClassId != 0 && startingPath && unlocked != start.ClassId)
                return new Exclusion(QuestAccess.OtherStartLabel,
                    $"réservée aux personnages qui ont commencé en {JobName(unlocked)}");
            if (start.ClassId != 0 && !startingPath && unlocked == start.ClassId)
                return new Exclusion(QuestAccess.OtherStartLabel,
                    $"{JobName(unlocked)} est la classe de départ du personnage : ce déblocage pour une classe rejointe plus tard ne lui est jamais proposé");
            // Already owned through the other path: nothing left to unlock, and the next class
            // quests stay open (they accept either path).
            var ownStartingPath = startingPath && unlocked == start.ClassId;
            if (!ownStartingPath && Owns(unlocked))
                return new Exclusion(QuestAccess.AlreadyUnlockedLabel,
                    $"{JobName(unlocked)} est déjà débloqué : cette variante de la quête de déblocage n’a plus d’objet", CountsAsDone: true);
        }

        if (!data.Graph.Quests.TryGetValue(id, out var node))
            return null;
        var previous = node.Previous.Where(data.Graph.Quests.ContainsKey).ToArray();
        if (previous.Length == 0)
            return null;
        var inherited = previous.Select(prev => (Id: prev, Exclusion: Satisfied(prev) ? null : Unreachable(prev))).ToArray();
        if (node.Any)
            return inherited.All(entry => entry.Exclusion is not null)
                ? inherited[0].Exclusion! with { Reason = $"aucune quête prérequise n’est encore possible ({inherited[0].Exclusion!.Reason})" }
                : null;
        return inherited.FirstOrDefault(entry => entry.Exclusion is not null) is { Exclusion: { } blocked } first
            ? blocked with { Reason = $"prérequis {data.Graph.Display(first.Id)} : {blocked.Reason}" }
            : null;
    }

    /// <summary>A quest closed by a choice already made (QuestLock), or null.</summary>
    private string? ClosedChoice(Quest quest)
    {
        var locks = quest.QuestLock.Select(row => row.RowId).Where(id => id > 0).Distinct().ToArray();
        var done = locks.Where(character.Completed).ToArray();
        // QuestLockJoin 2 = closed by any of them, 1 = closed only when all of them are done.
        var closed = done.Length > 0 && (quest.QuestLockJoin == 2 || (quest.QuestLockJoin == 1 && done.Length == locks.Length));
        return closed ? $"choix incompatible déjà terminé : {string.Join(", ", done.Select(data.Graph.Display))}" : null;
    }

    /// <summary>A starter quest of another starting class or city, or null.</summary>
    private string? OtherStart(uint id)
    {
        if (data.StarterQuest(id) is not { } starter)
            return null;
        if (starter.ClassId != 0 && start.ClassId != 0 && starter.ClassId != start.ClassId)
            return $"réservée aux personnages qui ont commencé en {JobName(starter.ClassId)}";
        if (starter.IsCityOpening && start.City is { } city && starter.City != city)
            return $"réservée aux personnages qui ont commencé à {StartProfile.CityName(starter.City!)}";
        return null;
    }

    /// <summary>
    /// True when the quest can only be taken as this class (its category lists nothing but the class
    /// and the jobs built on it): the starting-class variant of an unlock quest.
    /// </summary>
    private bool RequiresBeing(Quest quest, uint classId) =>
        quest.ClassJobCategory0.ValueNullable is { } category && CategoryMembers(category) is { Length: > 0 } members
        && members.All(member => member.RowId == classId || member.ClassJobParent.RowId == classId);

    /// <summary>True when the character already has this class or job (or a job built on this class).</summary>
    private bool Owns(uint classJobId)
    {
        if (character.ClassJobUnlocked(classJobId) is { } known)
            return known;
        if (data.Sheet<ClassJob>().GetRowOrDefault(classJobId) is not { } target)
            return false;
        return LevelOf(target) > 0 || data.Sheet<ClassJob>()
            .Any(job => job.RowId != classJobId && job.ClassJobParent.RowId == classJobId && LevelOf(job) > 0);
    }

    // ── Job and level ─────────────────────────────────────────────────────────

    /// <summary>Checks job and level. Returns a hint when another owned job would qualify.</summary>
    private string? CheckJob(Quest quest, List<string> blockers, List<string> unknowns)
    {
        if (quest.ClassJobUnlock.RowId > 0 && data.StarterQuest(quest.RowId) is null && !RequiresBeing(quest, quest.ClassJobUnlock.RowId))
        {
            CheckClassUnlock(blockers, unknowns);
            return null;
        }

        // A quest may list two (category, level) conditions; the second one only counts with a level.
        var conditions = new List<(ClassJobCategory Category, int Level)>();
        if (quest.ClassJobCategory0.ValueNullable is { RowId: > 0 } first)
            conditions.Add((first, quest.ClassJobLevel[0]));
        if (quest.ClassJobCategory1.ValueNullable is { RowId: > 0 } second && quest.ClassJobLevel[1] > 0)
            conditions.Add((second, quest.ClassJobLevel[1]));
        var requiredJob = quest.ClassJobRequired.RowId;

        if (character.CurrentJobLevel <= 0)
        {
            if (conditions.Any(condition => condition.Level > 0))
                unknowns.Add("niveau du job actuel indisponible.");
            return null;
        }
        if (data.Sheet<ClassJob>().GetRowOrDefault(character.CurrentJobId) is not { } current)
        {
            unknowns.Add("job actuel non lu.");
            return null;
        }

        if (Qualifies(current, character.CurrentJobLevel, conditions, requiredJob))
            return null;

        // The active job does not fit: is there another job the player has at the right level?
        var candidate = data.Sheet<ClassJob>()
            .Where(job => job.RowId > 0 && job.RowId != current.RowId)
            .Select(job => (Job: job, Level: LevelOf(job)))
            .Where(entry => entry.Level > 0 && Qualifies(entry.Job, entry.Level, conditions, requiredJob))
            .OrderByDescending(entry => entry.Level).FirstOrDefault();
        if (candidate.Level > 0)
            return $"passe en {candidate.Job.Name.ExtractText()} (niv. {candidate.Level}).";

        blockers.Add(DescribeJobProblem(current, conditions, requiredJob));
        return null;
    }

    private void CheckClassUnlock(List<string> blockers, List<string> unknowns)
    {
        // A class unlock quest targets a class the character does not have yet.
        if (data.Sheet<ClassJob>().GetRowOrDefault(start.ClassId) is not { RowId: > 0 } first)
        {
            unknowns.Add($"déblocage de classe : la classe de départ doit avoir atteint le niveau {ClassUnlockLevel}.");
            return;
        }
        var level = Math.Max(LevelOf(first), first.ClassJobParent.RowId is > 0 and var parent && parent != first.RowId
            ? LevelOf(data.Sheet<ClassJob>().GetRow(parent)) : 0);
        if (level < ClassUnlockLevel)
            blockers.Add($"déblocage de classe : {first.Name.ExtractText()} (classe de départ) niveau {level}, niveau {ClassUnlockLevel} requis.");
    }

    private bool Qualifies(ClassJob job, int level, List<(ClassJobCategory Category, int Level)> conditions, uint requiredJob)
    {
        if (requiredJob > 0 && job.RowId != requiredJob && job.ClassJobParent.RowId != requiredJob)
            return false;
        return conditions.Count == 0 || conditions.Any(condition => InCategory(job, condition.Category) && level >= condition.Level);
    }

    private string DescribeJobProblem(ClassJob current, List<(ClassJobCategory Category, int Level)> conditions, uint requiredJob)
    {
        if (requiredJob > 0 && current.RowId != requiredJob && current.ClassJobParent.RowId != requiredJob)
            return $"passe en {JobName(requiredJob)} (ou son job) pour cette quête.";
        var fitting = conditions.Where(condition => InCategory(current, condition.Category)).ToArray();
        if (fitting.Length > 0)
            return $"niveau du job actuel {character.CurrentJobLevel}, niveau {fitting.Min(condition => condition.Level)} requis.";
        var wanted = string.Join(" ou ", conditions.Select(condition =>
            $"{condition.Category.Name.ExtractText()}{(condition.Level > 0 ? $" niv. {condition.Level}" : "")}"));
        return $"job actuel incompatible (requis : {wanted}).";
    }

    private bool InCategory(ClassJob job, ClassJobCategory category) =>
        CategoryMembers(category).Any(member => member.RowId == job.RowId);

    /// <summary>Jobs allowed by a category. Columns are named after English abbreviations (GLA, PLD…).</summary>
    private ClassJob[] CategoryMembers(ClassJobCategory category)
    {
        if (categoryMembers.TryGetValue(category.RowId, out var members))
            return members;
        members = data.Sheet<ClassJob>().Where(job => job.RowId > 0 &&
                CategoryColumns.TryGetValue(data.ClassJobAbbreviation(job.RowId) ?? "", out var column) &&
                column.GetValue(category) is true)
            .ToArray();
        categoryMembers[category.RowId] = members;
        return members;
    }

    private int LevelOf(ClassJob job)
    {
        if (!jobLevels.TryGetValue(job.RowId, out var level))
            jobLevels[job.RowId] = level = character.JobLevels.TryGetValue(job.RowId, out var known) ? known : character.JobLevel(job);
        return level;
    }

    private string JobName(uint id) => data.Sheet<ClassJob>().GetRowOrDefault(id)?.Name.ExtractText() ?? $"classe #{id}";

    // ── Other conditions ──────────────────────────────────────────────────────

    /// <summary>"L'âme des armes" (first Zodiac quest) also needs a Zenith relic in the main hand (patch 2.2 notes).</summary>
    private void CheckZodiacWeapon(Quest quest, List<string> blockers, List<string> unknowns)
    {
        if (quest.RowId != 66971)
            return;
        if (character.EquippedMainHandId is not uint equipped)
            unknowns.Add("arme équipée non lue. Une relique zénithéenne doit être équipée.");
        else if (equipped is not (>= 6257 and <= 6265 or 9250))
            blockers.Add("équiper une relique zénithéenne sur le job qui l’utilise.");
    }

    /// <summary>Quests of an expansion the account does not own are never offered.</summary>
    private void CheckExpansion(Quest quest, List<string> blockers)
    {
        if (character.MaxExpansion is int owned and >= 0 && quest.Expansion.RowId > owned)
            blockers.Add($"extension {data.Sheet<ExVersion>().GetRowOrDefault(quest.Expansion.RowId)?.Name.ExtractText()} non possédée sur ce compte.");
    }

    /// <summary>Grand Company quests need membership of that company and, sometimes, a minimum rank.</summary>
    private void CheckGrandCompany(Quest quest, List<string> blockers, List<string> unknowns)
    {
        var company = quest.GrandCompany.RowId;
        var rank = quest.GrandCompanyRank.RowId;
        if (company == 0 && rank == 0)
            return;
        if (character.GrandCompanyId is not { } current)
        {
            unknowns.Add("Grande Compagnie du personnage non lue.");
            return;
        }
        var name = data.Sheet<GrandCompany>().GetRowOrDefault(company)?.Name.ExtractText();
        if (company != 0 && current != company)
            blockers.Add(current == 0 ? $"rejoins une Grande Compagnie ({name})." : $"réservée aux membres de {name}.");
        else if (rank > 0 && character.GrandCompanyRank(company == 0 ? current : company) is { } owned && owned < rank)
            blockers.Add($"grade de Grande Compagnie {owned}, grade {rank} requis.");
    }

    private static void CheckOtherConditions(Quest quest, List<string> unknowns)
    {
        if (quest.DailyQuestPool > 0)
            unknowns.Add("la sélection des quêtes quotidiennes et le quota du jour se vérifient auprès du peuple allié.");
        if (quest.Festival.RowId > 0)
            unknowns.Add("événement saisonnier. L’offre dépend de l’ouverture de l’événement correspondant.");
        if (quest.InstanceContent.Any(row => row.RowId > 0) || quest.IsHouseRequired ||
            quest.MountRequired.RowId > 0 || quest.LevelMax > 0 || quest.BellStart != quest.BellEnd)
            unknowns.Add("cette quête a des conditions supplémentaires dont la validation est à confirmer.");
    }

    /// <summary>Beast tribe rank and reputation points.</summary>
    private void CheckReputation(Quest quest, List<string> blockers, List<string> unknowns)
    {
        var tribeId = quest.BeastTribe.RowId;
        if (tribeId == 0)
            return;

        var rankId = quest.BeastReputationRank.RowId;
        var rank = data.Sheet<BeastReputationRank>().GetRowOrDefault(rankId);
        var tribe = data.Sheet<BeastTribe>().GetRowOrDefault(tribeId)?.Name.ExtractText() ?? $"Peuple allié #{tribeId}";
        // 65535 means "the whole bar of that rank", i.e. the rank-up quest.
        var capRequired = quest.BeastReputationValue == ushort.MaxValue;
        if (capRequired && rank is null)
        {
            unknowns.Add($"réputation {tribe} : seuil du rang {rankId} indisponible.");
            return;
        }

        var points = capRequired ? rank!.Value.RequiredReputation : quest.BeastReputationValue;
        if (rankId == 0 && points == 0)
            return;

        var rankName = rank?.Name.ExtractText();
        var requirement = $"rang {rankId}{(string.IsNullOrWhiteSpace(rankName) ? "" : $" ({rankName})")}";
        var pointsText = points > 0 ? $" et {points} points" : "";
        if (character.Reputation(tribeId) is not { } current)
            unknowns.Add($"réputation {tribe} non lue · {requirement}{pointsText} requis.");
        else if (current.Rank < rankId)
            blockers.Add($"réputation {tribe} · rang actuel {current.Rank} · {requirement}{pointsText} requis.");
        else if (current.Rank == rankId && current.Points < points)
        {
            var missing = points - current.Points;
            blockers.Add($"réputation {tribe} · {requirement} · {current.Points}/{points} points · il manque {missing} point{(missing == 1 ? "" : "s")}. Fais les quêtes quotidiennes de ce peuple allié.");
        }
    }

    /// <summary>
    /// The class and city the character started with. Completed introduction quests are the most
    /// reliable evidence; the values read from the game are only a fallback.
    /// </summary>
    private sealed record StartProfile(uint ClassId, string? City)
    {
        internal static StartProfile Of(GameCatalog data, ICharacter character)
        {
            var done = data.StarterQuests.Where(starter => character.Completed(starter.Id)).ToArray();
            var classId = done.FirstOrDefault(starter => starter.ClassId != 0)?.ClassId ?? character.FirstClassId;
            var city = done.FirstOrDefault(starter => starter.City is not null)?.City ?? CityOfTown(data, character.StartTownId);
            return new StartProfile(classId, city);
        }

        internal static string CityName(string city) => city switch { "Fst" => "Gridania", "Sea" => "Limsa Lominsa", _ => "Ul'dah" };

        private static string? CityOfTown(GameCatalog data, uint townId)
        {
            var town = QuestGraph.Normalize(data.Sheet<Town>().GetRowOrDefault(townId)?.Name.ExtractText() ?? "");
            return town.Contains("gridania", StringComparison.Ordinal) ? "Fst"
                : town.Contains("limsa", StringComparison.Ordinal) ? "Sea"
                : town.Contains("ul dah", StringComparison.Ordinal) ? "Wil"
                : null;
        }
    }
}

/// <summary>
/// An opening quest of the starting city: ManXxx001 opens the city, ManXxx002–004 are its per-class
/// variants (each one unlocks the starting class). Class guild quests are not starters: ClsXxx999
/// ("Premiers pas à la guilde…") is the path for a class joined later.
/// </summary>
internal sealed record StarterQuest(uint Id, uint ClassId, string? City, bool IsCityOpening)
{
    private static readonly Regex CityQuest = new(@"^Man(Fst|Sea|Wil)(\d{3})_", RegexOptions.CultureInvariant);

    /// <summary>Recognises a starter quest from its script id, or returns null.</summary>
    internal static StarterQuest? From(Quest quest)
    {
        var code = quest.Id.ExtractText();
        var unlock = quest.ClassJobUnlock.RowId;
        if (CityQuest.Match(code) is { Success: true } match && int.Parse(match.Groups[2].Value) <= 4)
            // ManXxx001 opens the city; ManXxx002–004 are the per-class variants of the next step.
            return new StarterQuest(quest.RowId, unlock, match.Groups[1].Value, match.Groups[2].Value == "001");
        return null;
    }
}
