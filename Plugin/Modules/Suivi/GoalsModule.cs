// `suivi`: personal goals and favourites, saved per character, with their live progress.
//
//   suivi                                  list the goals and how far they are
//   suivi ajoute gils 5000000              gils held
//   suivi ajoute pgs 1000000               Gold Saucer points
//   suivi ajoute niveau faucheur 100       level of a class or job
//   suivi ajoute monnaie NOM 2000          any currency
//   suivi ajoute collection montures 50    a collection count (names of `farm`/`historique`)
//   suivi ajoute quete NOM                 a quest to complete
//   suivi ajoute reputation PEUPLE 8       an allied society rank
//   suivi ajoute note TEXTE                a free favourite (not checked, kept as a reminder)
//   suivi retire 2                         remove goal number 2
//
// Progress is always read from the game (détecté); a goal whose value cannot be read says "non lu".

using System.Text.Json;
using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

/// <summary>One saved goal. Kind: gils, pgs, niveau, monnaie, collection, quete, reputation, note.</summary>
internal sealed record Goal
{
    public string Kind { get; init; } = "";
    /// <summary>Row id of the job, currency item, quest or tribe (0 when not needed).</summary>
    public uint Id { get; init; }
    /// <summary>Collection label, or the note text.</summary>
    public string Text { get; init; } = "";
    public long Target { get; init; }
    public DateTimeOffset Added { get; init; }
}

/// <summary>Progress of a goal: current value (null = not readable), target, and whether it is reached.</summary>
internal sealed record GoalProgress(Goal Goal, string Label, long? Current, long Target, bool? Reached);

internal sealed class GoalsModule : IGuideModule
{
    private const uint GilItem = 1;
    private const uint GoldSaucerPointsItem = 29;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly Dictionary<string, List<Goal>> Memory = [];

    public IReadOnlyCollection<string> Modes => ["suivi"];

    public ModuleNeeds Needs(GuideRequest request) => ModuleNeeds.Quests | ModuleNeeds.Activities;

    public GuideReply Run(ModuleContext context, GuideRequest request)
    {
        if (context.Character.CharacterKey.Length == 0)
            return GuideReply.Error(Loc.T("Personnage non lu : attends qu’il soit chargé."));
        var words = request.Query.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        var action = words.Count > 0 ? QuestGraph.Normalize(words[0]) : "liste";
        var goals = Load(context);
        switch (action)
        {
            case "ajoute" or "ajouter" or "add" or "+":
                var (goal, error) = Parse(context, words.Skip(1).ToList());
                if (goal is null)
                    return GuideReply.Error(error ?? Loc.T("Objectif illisible."), Loc.T("Exemples : `suivi ajoute gils 5000000`, `suivi ajoute niveau faucheur 100`, `suivi ajoute collection montures 50`, `suivi ajoute note farmer la monture de Zadnor`."));
                if (goals.Count >= 50)
                    return GuideReply.Error(Loc.T("50 objectifs au plus : retire-en un avec `suivi retire N`."));
                goals.Add(goal with { Added = context.Now });
                Save(context, goals);
                var added = Evaluate(context, goal);
                return new GuideReply(true, [Loc.F("Objectif ajouté (n° {0}) : {1} — {2}.", goals.Count, added.Label, Describe(added))]) { Data = added };
            case "retire" or "retirer" or "supprime" or "remove" or "-":
                if (words.Count < 2 || !int.TryParse(words[1], out var number) || number < 1 || number > goals.Count)
                    return GuideReply.Error(Loc.F("Indique le numéro de l’objectif à retirer (1 à {0}) : `suivi retire 2`.", goals.Count));
                var removed = goals[number - 1];
                goals.RemoveAt(number - 1);
                Save(context, goals);
                return GuideReply.Output(Loc.F("Objectif retiré : {0}.", Evaluate(context, removed).Label));
            case "liste" or "list" or "":
                return List(context, goals);
            default:
                return GuideReply.Error(Loc.F("Action inconnue « {0} » : `suivi`, `suivi ajoute …` ou `suivi retire N`.", words[0]));
        }
    }

    private static GuideReply List(ModuleContext context, List<Goal> goals)
    {
        if (goals.Count == 0)
            return GuideReply.Output(Loc.T("Aucun objectif suivi pour ce personnage."),
                Loc.T("Ajoute-en un : `suivi ajoute gils 5000000`, `suivi ajoute niveau faucheur 100`, `suivi ajoute collection montures 50`, `suivi ajoute quete NOM`."));
        var progress = goals.Select(goal => Evaluate(context, goal)).ToArray();
        var lines = new List<string>
        {
            Loc.F("Objectifs suivis — {0}/{1} atteints · détecté.", progress.Count(item => item.Reached == true), progress.Count(item => item.Goal.Kind != "note")),
        };
        for (var index = 0; index < progress.Length; index++)
            lines.Add(Loc.F("  {0}. [{1}] {2} — {3}", index + 1,
                Loc.T(progress[index].Reached switch { true => "fait", false => "en cours", null => progress[index].Goal.Kind == "note" ? "note" : "non lu" }),
                progress[index].Label, Describe(progress[index])));
        lines.Add(Loc.T("Retirer : `suivi retire N`. Les alertes signalent un objectif atteint (`ff14 --veille`)."));
        return new GuideReply(true, lines) { Data = progress };
    }

    private static string Describe(GoalProgress progress)
    {
        if (progress.Goal.Kind == "note")
            return Loc.T("rappel");
        if (progress.Goal.Kind == "quete")
            return Loc.T(progress.Reached switch { true => "terminée", false => "pas encore terminée", null => "non lu" });
        if (progress.Current is not { } current)
            return Loc.T("non lu");
        var percent = progress.Target > 0 ? Math.Min(100, 100.0 * current / progress.Target) : 100;
        return progress.Reached == true
            ? Loc.F("{0}/{1} ({2:0} %) — atteint", Gil.Number(current), Gil.Number(progress.Target), percent)
            : Loc.F("{0}/{1} ({2:0} %) — reste {3}", Gil.Number(current), Gil.Number(progress.Target), percent, Gil.Number(progress.Target - current));
    }

    /// <summary>Current value of a goal, read from the character.</summary>
    internal static GoalProgress Evaluate(ModuleContext context, Goal goal)
    {
        var data = context.Data;
        var character = context.Character;
        var activities = character.Activities;
        long? Currency(uint item) => activities?.Currencies.TryGetValue(item, out var amount) == true ? amount : activities is null ? null : 0;
        string ItemName(uint id) => data.Sheet<Item>().GetRowOrDefault(id)?.Name.ExtractText() ?? Loc.F("objet #{0}", id);
        GoalProgress Count(string label, long? current) => new(goal, label, current, goal.Target, current is null ? null : current >= goal.Target);
        switch (goal.Kind)
        {
            case "gils":
                return Count(Loc.T("Gils"), Currency(GilItem));
            case "pgs":
                return Count(Loc.T("Points du Gold Saucer"), Currency(GoldSaucerPointsItem));
            case "monnaie":
                return Count(ItemName(goal.Id), Currency(goal.Id));
            case "niveau":
            {
                var job = data.Sheet<ClassJob>().GetRowOrDefault(goal.Id);
                long? level = character.JobLevels.Count == 0 ? null : character.JobLevels.GetValueOrDefault(goal.Id);
                return Count(Loc.F("Niveau {0}", job?.Name.ExtractText() ?? Loc.F("job #{0}", goal.Id)), level);
            }
            case "collection":
            {
                long? owned = activities is null ? null : activities.Collections.TryGetValue(goal.Text, out var value) ? value.Owned : null;
                return Count(Loc.F("Collection {0}", Loc.T(goal.Text)), owned);
            }
            case "reputation":
            {
                var tribe = data.Sheet<BeastTribe>().GetRowOrDefault(goal.Id)?.Name.ExtractText() ?? Loc.F("peuple #{0}", goal.Id);
                return Count(Loc.F("Rang {0}", tribe), character.Reputation(goal.Id)?.Rank);
            }
            case "quete":
            {
                var name = data.Sheet<Quest>().GetRowOrDefault(goal.Id)?.Name.ExtractText() ?? Loc.F("quête #{0}", goal.Id);
                var done = character.Completed(goal.Id);
                return new GoalProgress(goal, Loc.F("Quête « {0} »", name), done ? 1 : 0, 1, done);
            }
            default:
                return new GoalProgress(goal, goal.Text, null, 0, null);
        }
    }

    private static (Goal? Goal, string? Error) Parse(ModuleContext context, List<string> words)
    {
        if (words.Count == 0)
            return (null, Loc.T("Indique le type d’objectif."));
        var data = context.Data;
        var kind = QuestGraph.Normalize(words[0]);
        var rest = words.Skip(1).ToList();
        long? Target() => rest.Count > 0 && long.TryParse(rest[^1].Replace(".", "").Replace(" ", ""), out var value) && value > 0 ? value : null;
        string Name() => string.Join(' ', Target() is null ? rest : rest.SkipLast(1));
        switch (kind)
        {
            case "gils" or "gil":
                return Target() is { } gils ? (new Goal { Kind = "gils", Target = gils }, null) : (null, Loc.T("Indique le montant : `suivi ajoute gils 5000000`."));
            case "pgs" or "mgp":
                return Target() is { } mgp ? (new Goal { Kind = "pgs", Target = mgp }, null) : (null, Loc.T("Indique le montant : `suivi ajoute pgs 1000000`."));
            case "niveau" or "job" or "level":
            {
                if (Target() is not { } level || level > 200)
                    return (null, Loc.T("Indique le job et le niveau : `suivi ajoute niveau faucheur 100`."));
                var wanted = QuestGraph.Normalize(Name());
                var job = data.Sheet<ClassJob>().Where(row => row.RowId > 0 && !row.Name.IsEmpty)
                    .FirstOrDefault(row => QuestGraph.Normalize(row.Name.ExtractText()) == wanted || QuestGraph.Normalize(row.Abbreviation.ExtractText()) == wanted);
                return job.RowId == 0 ? (null, Loc.F("Job inconnu « {0} ».", Name())) : (new Goal { Kind = "niveau", Id = job.RowId, Target = level }, null);
            }
            case "monnaie":
            {
                if (Target() is not { } amount)
                    return (null, Loc.T("Indique la monnaie et la quantité : `suivi ajoute monnaie Mémoquartz allagois poétique 2000`."));
                var wanted = QuestGraph.Normalize(Name());
                var item = data.Sheet<Item>().FirstOrDefault(row => !row.Name.IsEmpty && QuestGraph.Normalize(row.Name.ExtractText()) == wanted);
                return item.RowId == 0 ? (null, Loc.F("Monnaie inconnue « {0} ».", Name())) : (new Goal { Kind = "monnaie", Id = item.RowId, Target = amount }, null);
            }
            case "collection":
            {
                if (Target() is not { } count)
                    return (null, Loc.T("Indique la collection et le nombre visé : `suivi ajoute collection montures 50`."));
                var wanted = QuestGraph.Normalize(Name());
                var labels = context.Character.Activities?.Collections.Keys.ToArray() ?? [];
                // The collection labels are French keys: the player may type them in French or in the answer language.
                var label = labels.FirstOrDefault(name => QuestGraph.Normalize(name) == wanted || QuestGraph.Normalize(Loc.T(name)) == wanted)
                    ?? labels.FirstOrDefault(name => QuestGraph.Normalize(name).Contains(wanted) || QuestGraph.Normalize(Loc.T(name)).Contains(wanted));
                return label is null
                    ? (null, labels.Length == 0 ? Loc.T("Collections non lues pour l’instant : réessaie une fois le personnage chargé.") : Loc.F("Collection inconnue « {0} ». Possibles : {1}.", Name(), string.Join(", ", labels.Select(name => Loc.T(name)))))
                    : (new Goal { Kind = "collection", Text = label, Target = count }, null);
            }
            case "reputation" or "peuple":
            {
                if (Target() is not { } rank || rank > 20)
                    return (null, Loc.T("Indique le peuple et le rang : `suivi ajoute reputation Sylphes 4`."));
                var wanted = QuestGraph.Normalize(Name());
                var tribe = data.Sheet<BeastTribe>().Where(row => row.RowId > 0 && !row.Name.IsEmpty)
                    .FirstOrDefault(row => QuestGraph.Normalize(row.Name.ExtractText()).Contains(wanted));
                return tribe.RowId == 0 ? (null, Loc.F("Peuple inconnu « {0} ».", Name())) : (new Goal { Kind = "reputation", Id = tribe.RowId, Target = rank }, null);
            }
            case "quete":
            {
                var wanted = QuestGraph.Normalize(string.Join(' ', rest));
                var matches = data.Sheet<Quest>().Where(row => !row.Name.IsEmpty && QuestGraph.Normalize(row.Name.ExtractText()) == wanted).ToArray();
                return matches.Length == 0 ? (null, Loc.F("Quête introuvable « {0} » (nom exact du jeu).", string.Join(' ', rest))) : (new Goal { Kind = "quete", Id = matches[0].RowId, Target = 1 }, null);
            }
            case "note" or "favori":
                return rest.Count == 0 ? (null, Loc.T("Indique le texte : `suivi ajoute note …`.")) : (new Goal { Kind = "note", Text = string.Join(' ', rest) }, null);
            default:
                return (null, Loc.F("Type d’objectif inconnu « {0} » (gils, pgs, niveau, monnaie, collection, quete, reputation, note).", words[0]));
        }
    }

    private static string? FileOf(ModuleContext context) => context.StorageDirectory is null ? null
        : Path.Combine(context.StorageDirectory, "suivi", (context.Character.CharacterKey is { Length: > 0 } key ? key : "inconnu") + ".json");

    internal static List<Goal> Load(ModuleContext context)
    {
        if (FileOf(context) is not { } file)
            lock (Memory)
                return [.. Memory.GetValueOrDefault(context.Character.CharacterKey) ?? []];
        try
        {
            return File.Exists(file) ? JsonSerializer.Deserialize<List<Goal>>(File.ReadAllText(file), Json) ?? [] : [];
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static void Save(ModuleContext context, List<Goal> goals)
    {
        if (FileOf(context) is not { } file)
        {
            lock (Memory)
                Memory[context.Character.CharacterKey] = [.. goals];
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(goals, Json));
        File.Move(file + ".tmp", file, overwrite: true);
    }
}
