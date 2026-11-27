// Activity tracker commands: quotidien, hebdo, farm, gils, monnaies, endgame, reset, activite, priorites.
// Text is for the player; every command also returns structured data for `--json`.

using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

/// <summary>One activity as shown by the dashboards (also the JSON shape, camelCase).</summary>
internal sealed record ActivityView(string Cle, string Nom, string Categorie, string Etat, string Fiabilite, string Progression,
    DateTimeOffset? Reset, string? ResetLocal, int Valeur, int DureeMinutes, string Gain, string CommentFaire);

internal sealed class ActivityGuide(GameCatalog data, ICharacter character, IActivityLog log, DateTimeOffset now, TimeZoneInfo zone)
{
    /// <summary>Content types followed by `farm` (ContentType rows: their names come from the game).</summary>
    private static readonly uint[] FarmContent = [21, 30, 26, 29, 38, 9, 37];

    /// <summary>Content types followed by `endgame`: dungeons, trials, raids, ultimates, chaotic raids.</summary>
    private static readonly uint[] EndgameContent = [2, 4, 5, 28, 37];

    private ActivitySnapshot Snapshot => character.Activities!;
    private ActivityContext Context => new(data, character, Snapshot, now, zone);

    internal GuideReply Run(GuideRequest request)
    {
        if (character.Activities is null)
            return GuideReply.Error("Le suivi des activités n’est pas lisible pour l’instant : attends que le personnage soit chargé.");
        return request.Mode switch
        {
            "quotidien" => Dashboard(ActivityCatalog.Daily, "Activités quotidiennes", ResetKind.Daily),
            "hebdo" => Dashboard(ActivityCatalog.Weekly, "Activités hebdomadaires", ResetKind.Weekly),
            "farm" => Farm(),
            "gils" => Gils(),
            "monnaies" => Currencies(),
            "endgame" => Endgame(),
            "reset" => Resets(),
            "priorites" => Priorities(),
            "activite" => Detail(request.Query, request.Cible),
            _ => GuideReply.Error("Commande inconnue."),
        };
    }

    // ── Status of one activity ───────────────────────────────────────────────

    /// <summary>
    /// Combines what the game says with the player's manual mark. A detected value always wins
    /// over a manual mark that contradicts it; a manual mark only counts for the current period.
    /// </summary>
    internal ActivityStatus Resolve(Activity activity)
    {
        var detected = activity.Detect?.Invoke(Context);
        if (detected is { State: ActivityState.Done or ActivityState.Locked })
            return detected;
        if (MarkedThisPeriod(activity) is { } mark)
        {
            if (detected is { Evidence: Evidence.Detected, State: ActivityState.ToDo or ActivityState.InProgress })
                return detected with { Progress = $"{detected.Progress} (noté fait à la main, mais le jeu indique encore ceci)" };
            return new ActivityStatus(ActivityState.Done, Evidence.Manual, $"noté fait {ResetClock.Local(mark, zone)}");
        }
        return detected ?? new ActivityStatus(ActivityState.Unknown, Evidence.Unavailable,
            activity.Unread ?? $"pas lisible en jeu : `activite {activity.Key} fait` pour le noter");
    }

    private DateTimeOffset? MarkedThisPeriod(Activity activity)
    {
        if (Snapshot.CharacterKey.Length == 0 || log.MarkedAt(Snapshot.CharacterKey, activity.Key) is not { } mark)
            return null;
        // Activities without a reset (timers) keep a manual mark for 20 hours.
        return ResetClock.Period(activity.Reset, now, Snapshot.Region) is { } period
            ? mark >= period.Start && mark <= now.AddMinutes(5) ? mark : null
            : now - mark < TimeSpan.FromHours(20) ? mark : null;
    }

    private ActivityView View(Activity activity, ActivityStatus status)
    {
        var reset = ResetClock.Period(activity.Reset, now, Snapshot.Region)?.End;
        return new ActivityView(activity.Key, activity.Name, activity.Category, ActivityCatalog.Label(status.State),
            ActivityCatalog.Label(status.Evidence), status.Progress, reset, reset is { } when ? ResetClock.Format(when, now, zone) : null,
            activity.Value, activity.Minutes, activity.Gain, activity.HowTo);
    }

    private static string Line(ActivityView view) =>
        $"  [{view.Etat}] {view.Nom} — {view.Progression} · {view.Fiabilite}{(view.DureeMinutes > 0 ? $" · ≈{view.DureeMinutes} min" : "")}";

    // ── Dashboards ───────────────────────────────────────────────────────────

    private static readonly (ActivityState State, string Title)[] Sections =
    [
        (ActivityState.ToDo, "À faire"), (ActivityState.InProgress, "En cours"), (ActivityState.Unknown, "À vérifier (non lisible en jeu)"),
        (ActivityState.Waiting, "En attente d’un minuteur"), (ActivityState.Done, "Faits"), (ActivityState.Locked, "Pas encore disponibles"),
    ];

    private GuideReply Dashboard(string category, string title, ResetKind reset)
    {
        var entries = ActivityCatalog.All(data).Where(activity => activity.Category == category)
            .Select(activity => (Activity: activity, Status: Resolve(activity))).ToArray();
        var views = entries.Select(entry => View(entry.Activity, entry.Status)).ToArray();
        var counted = entries.Where(entry => entry.Status.State != ActivityState.Locked).ToArray();
        var done = counted.Count(entry => entry.Status.State is ActivityState.Done or ActivityState.Waiting);
        var period = ResetClock.Period(reset, now, Snapshot.Region)!.Value;
        var lines = new List<string>
        {
            $"{title} — {done}/{counted.Length} faites ou en attente · remise à zéro {ResetClock.Format(period.End, now, zone)} · heure locale {ResetClock.OffsetLabel(now, zone)}.",
        };
        if (category == ActivityCatalog.Daily)
            lines.Add($"Grande Compagnie : remise à zéro {ResetClock.Format(ResetClock.Period(ResetKind.GrandCompany, now)!.Value.End, now, zone)}.");
        foreach (var (state, sectionTitle) in Sections)
        {
            var section = entries.Select((entry, index) => (entry.Status, View: views[index])).Where(entry => entry.Status.State == state)
                .OrderByDescending(entry => entry.View.Valeur).ToArray();
            if (section.Length == 0)
                continue;
            lines.Add($"{sectionTitle} ({section.Length})");
            lines.AddRange(section.Select(entry => Line(entry.View)));
        }
        lines.Add("Détail et gains : `ffxiv-guide activite NOM` · noter une activité non lisible : `ffxiv-guide activite NOM fait`.");
        return new GuideReply(true, lines) { Data = views };
    }

    private GuideReply Priorities()
    {
        var ranked = ActivityCatalog.All(data).Where(activity => activity.Category is ActivityCatalog.Daily or ActivityCatalog.Weekly)
            .Select(activity => (Activity: activity, Status: Resolve(activity)))
            .Where(entry => entry.Status.State is ActivityState.ToDo or ActivityState.InProgress or ActivityState.Unknown)
            .Select(entry => (entry.Activity, entry.Status, Score: Score(entry.Activity, entry.Status, out var reason), Reason: reason))
            .OrderByDescending(entry => entry.Score).Take(10).ToArray();
        if (ranked.Length == 0)
            return new GuideReply(true, ["Rien d’urgent : tout ce qui est lisible est fait ou attend un minuteur. `ffxiv-guide farm` pour des idées."]) { Data = Array.Empty<ActivityView>() };
        var lines = new List<string> { $"Priorités maintenant ({ranked.Length}) — classées par intérêt, urgence et durée :" };
        lines.AddRange(ranked.Select((entry, index) =>
            $"  {index + 1}. {entry.Activity.Name} — {entry.Status.Progress} ({entry.Reason})"));
        lines.Add("Les activités « à vérifier » ne sont pas lisibles en jeu : note-les avec `ffxiv-guide activite NOM fait`.");
        return new GuideReply(true, lines) { Data = ranked.Select(entry => View(entry.Activity, entry.Status)).ToArray() };
    }

    /// <summary>Interest first, then urgency (time left before the reset), then short activities.</summary>
    private int Score(Activity activity, ActivityStatus status, out string reason)
    {
        var notes = new List<string> { $"intérêt {activity.Value}/5" };
        var score = activity.Value * 10;
        if (ResetClock.Period(activity.Reset, now, Snapshot.Region) is { } period)
        {
            var left = period.End - now;
            var urgent = activity.Reset is ResetKind.Daily or ResetKind.GrandCompany ? left < TimeSpan.FromHours(4) : left < TimeSpan.FromHours(36);
            if (urgent)
            {
                score += 20;
                notes.Add($"remise à zéro dans {ResetClock.Duration(left)}");
            }
        }
        if (status.State == ActivityState.InProgress)
        {
            score += 5;
            notes.Add("déjà commencé");
        }
        if (status.State == ActivityState.Unknown)
        {
            score -= 8;
            notes.Add("à vérifier");
        }
        score -= activity.Minutes / 15;
        if (activity.Minutes > 0)
            notes.Add($"≈{activity.Minutes} min");
        reason = string.Join(" · ", notes);
        return score;
    }

    private GuideReply Detail(string query, string? action)
    {
        var all = ActivityCatalog.All(data);
        var wanted = QuestGraph.Normalize(query);
        var matches = all.Where(activity => activity.Key == wanted.Replace(' ', '-')).ToArray();
        if (matches.Length == 0)
            matches = all.Where(activity => QuestGraph.Normalize(activity.Name).Contains(wanted, StringComparison.Ordinal)
                || (activity.Aliases ?? []).Any(alias => QuestGraph.Normalize(alias).Contains(wanted, StringComparison.Ordinal))).ToArray();
        if (matches.Length == 0)
            return GuideReply.Error($"Aucune activité ne correspond à « {query} ».",
                "Activités : " + string.Join(", ", all.Where(activity => !activity.Key.StartsWith("roulette-", StringComparison.Ordinal)).Select(activity => activity.Key)) + ", roulette-N.");
        if (matches.Length > 1 && action is not null)
            return GuideReply.Error($"Plusieurs activités correspondent : {string.Join(", ", matches.Select(activity => $"{activity.Name} ({activity.Key})"))}. Précise la clé.");

        var lines = new List<string>();
        if (action is "fait" or "annule")
        {
            var activity = matches[0];
            if (Snapshot.CharacterKey.Length == 0)
                return GuideReply.Error("Personnage non identifié : impossible d’enregistrer une note pour l’instant.");
            if (action == "fait")
                log.Mark(Snapshot.CharacterKey, activity.Key, now);
            else
                log.Clear(Snapshot.CharacterKey, activity.Key);
            lines.Add(action == "fait" ? $"Noté : {activity.Name} fait (jusqu’à la prochaine remise à zéro)." : $"Note retirée : {activity.Name}.");
        }
        var views = new List<ActivityView>();
        foreach (var activity in matches)
        {
            var status = Resolve(activity);
            var view = View(activity, status);
            views.Add(view);
            lines.Add($"{activity.Name} [{activity.Key}] — {view.Etat}");
            lines.Add($"  État : {status.Progress} ({view.Fiabilite}).");
            lines.Add(view.ResetLocal is { } reset ? $"  Remise à zéro : {reset}." : "  Pas de remise à zéro fixe (minuteur personnel).");
            lines.Add($"  Gain : {activity.Gain} · intérêt {activity.Value}/5{(activity.Minutes > 0 ? $" · ≈{activity.Minutes} min" : "")}.");
            lines.Add($"  Comment : {activity.HowTo}");
        }
        return new GuideReply(true, lines) { Data = views };
    }

    // ── Resets ───────────────────────────────────────────────────────────────

    private GuideReply Resets()
    {
        var rows = new List<(string Name, DateTimeOffset When, string Source)>
        {
            ("Remise à zéro quotidienne (missions aléatoires, peuples alliés, Mini Cactpot, chasse)", ResetClock.Period(ResetKind.Daily, now)!.Value.End, "calculé"),
            ("Grande Compagnie (approvisionnement, escadron)", ResetClock.Period(ResetKind.GrandCompany, now)!.Value.End, "calculé"),
            ("Remise à zéro hebdomadaire (mémoquartz, Khloé, livraisons, raids, élites)", ResetClock.Period(ResetKind.Weekly, now)!.Value.End, "calculé"),
        };
        var fashion = ResetClock.Period(ResetKind.FashionReport, now)!.Value;
        rows.Add(fashion.IsOpen ? ("Fin de la revue de mode", fashion.End, "calculé") : ("Ouverture de la revue de mode", fashion.End.AddDays(-4), "calculé"));
        rows.Add(("Tirage du Jumbo Cactpot", ResetClock.Period(ResetKind.JumboCactpot, now, Snapshot.Region)!.Value.End, "calculé"));
        if (Snapshot.NextMapAllowance is { } map && map > now)
            rows.Add(("Prochaine carte au trésor", map, "détecté"));
        if (Snapshot.NextLeveAllowances is { } leves && leves > now)
            rows.Add(("+3 mandats", leves, "détecté"));
        if (Snapshot.WondrousTailsExpires is { } bingo && bingo > now && Snapshot.HasWondrousTails is true)
            rows.Add(("Expiration du carnet de Khloé", bingo, "détecté"));
        if (Snapshot.Retainers?.Where(retainer => retainer.VentureDone > now).Min(retainer => retainer.VentureDone) is { } venture)
            rows.Add(("Prochain retour de servant", venture, "détecté"));
        rows.Sort((left, right) => left.When.CompareTo(right.When));
        var lines = new List<string> { $"Prochaines remises à zéro — heure locale ({ResetClock.OffsetLabel(now, zone)}, changement d’heure pris en compte) :" };
        lines.AddRange(rows.Select(row => $"  {ResetClock.Format(row.When, now, zone)} — {row.Name} · {row.Source}"));
        return new GuideReply(true, lines)
        {
            Data = rows.Select(row => new { nom = row.Name, utc = row.When, local = TimeZoneInfo.ConvertTime(row.When, zone), fiabilite = row.Source }).ToArray(),
        };
    }

    // ── Currencies and gil ───────────────────────────────────────────────────

    private GuideReply Currencies()
    {
        var items = data.Sheet<Item>();
        var rows = Snapshot.Currencies.Where(entry => entry.Value > 0 && items.GetRowOrDefault(entry.Key) is { } item && !item.Name.IsEmpty)
            .Select(entry =>
            {
                var item = items.GetRow(entry.Key);
                var cap = entry.Key is 20 or 21 or 22 && Snapshot.GrandCompanySealCap is > 0 ? Snapshot.GrandCompanySealCap!.Value : (int)item.StackSize;
                return (Id: entry.Key, Name: item.Name.ExtractText(), Amount: entry.Value, Cap: cap);
            })
            .OrderBy(row => row.Name, StringComparer.Create(System.Globalization.CultureInfo.GetCultureInfo("fr-FR"), true)).ToArray();
        if (rows.Length == 0)
            return GuideReply.Output("Aucune monnaie lue (le portefeuille n’est peut-être pas encore chargé).");
        var lines = new List<string> { $"Monnaies ({rows.Length}) — quantité / plafond :" };
        foreach (var row in rows)
        {
            var share = row.Cap > 1 ? 100.0 * row.Amount / row.Cap : 0;
            lines.Add($"  {row.Name} : {Gil.Number(row.Amount)}{(row.Cap > 1 ? $" / {Gil.Number(row.Cap)}" : "")}{(share >= 90 ? " — presque au plafond, à dépenser" : "")}");
        }
        if (Snapshot.WeeklyTomestones is { } weekly && Snapshot.WeeklyTomestoneLimit is > 0)
            lines.Add($"Mémoquartz plafonnés cette semaine : {weekly}/{Snapshot.WeeklyTomestoneLimit} (remise à zéro {ResetClock.Format(ResetClock.Period(ResetKind.Weekly, now)!.Value.End, now, zone)}).");
        return new GuideReply(true, lines)
        {
            Data = rows.Select(row => new { objet = row.Id, nom = row.Name, quantite = row.Amount, plafond = row.Cap }).ToArray(),
        };
    }

    private GuideReply Gils()
    {
        var gil = Snapshot.Currencies.GetValueOrDefault(1u);
        var lines = new List<string> { $"Gils : {Gil.Format(gil)}." };
        var ideas = new List<(string Name, string State, string Detail)>
        {
            ("Vendre l’inventaire au tableau des ventes", "à lancer", "`ffxiv-guide vente` (prix Universalis, taxe déduite)"),
            ("Transformer un objet en produit plus cher", "à lancer", "`ffxiv-guide transfo`"),
        };
        foreach (var key in new[] { "servants", "livraisons", "carte-tresor", "mandats", "chasse" })
            if (ActivityCatalog.All(data).FirstOrDefault(activity => activity.Key == key) is { } activity)
            {
                var status = Resolve(activity);
                ideas.Add((activity.Name, ActivityCatalog.Label(status.State), $"{status.Progress} — {activity.Gain}"));
            }
        if (Snapshot.Currencies.GetValueOrDefault(26807u) is var gems and > 0)
            ideas.Add(("Gemmes bicolores (ALÉA)", "à dépenser", $"{Gil.Number(gems)} gemmes : échange-les contre des matériaux revendables"));
        if (Snapshot.Retainers is { } retainers && retainers.Sum(retainer => retainer.MarketItems) is var listed and > 0)
            ideas.Add(("Objets en vente chez les servants", "en cours", $"{listed} annonce(s) en vente"));
        lines.Add("Pistes pour gagner des gils, de la plus directe à la plus longue :");
        lines.AddRange(ideas.Select(idea => $"  [{idea.State}] {idea.Name} — {idea.Detail}"));
        return new GuideReply(true, lines) { Data = new { gils = gil, pistes = ideas.Select(idea => new { nom = idea.Name, etat = idea.State, detail = idea.Detail }) } };
    }

    // ── Farm and endgame ─────────────────────────────────────────────────────

    private GuideReply Farm()
    {
        var lines = new List<string> { "Contenus à farmer, sans remise à zéro :" };
        var types = data.Sheet<ContentType>();
        var rows = new List<object>();
        foreach (var typeId in FarmContent)
        {
            var duties = DutiesOf(typeId).ToArray();
            if (duties.Length == 0)
                continue;
            var name = types.GetRowOrDefault(typeId)?.Name.ExtractText() ?? $"Contenu #{typeId}";
            var unlocked = duties.Count(duty => duty.Unlocked);
            var completed = duties.Count(duty => duty.Completed);
            lines.Add($"  {name} — {unlocked}/{duties.Length} débloqués · {completed} terminés · détecté");
            rows.Add(new { contenu = name, total = duties.Length, debloques = unlocked, termines = completed });
        }
        var tribes = data.Sheet<BeastTribe>().Where(tribe => tribe.RowId > 0 && !tribe.Name.IsEmpty)
            .Select(tribe => (Name: tribe.Name.ExtractText(), Max: (int)tribe.MaxRank, Now: character.Reputation(tribe.RowId)?.Rank))
            .Where(tribe => tribe.Now is > 0 && tribe.Now < tribe.Max).ToArray();
        if (tribes.Length > 0)
            lines.Add($"  Réputations à monter ({tribes.Length}) : {string.Join(", ", tribes.Select(tribe => $"{tribe.Name} {tribe.Now}/{tribe.Max}"))} · détecté");
        var cap = ActivityCatalog.MaxLevel(character);
        var jobs = data.Sheet<ClassJob>();
        var owned = character.JobLevels;
        // Classes and their jobs share a level: list the job only.
        var below = owned.Where(entry => entry.Value > 1 && entry.Value < cap)
            .Select(entry => jobs.GetRowOrDefault(entry.Key)).OfType<ClassJob>()
            .Where(job => !jobs.Any(other => other.RowId != job.RowId && other.ClassJobParent.RowId == job.RowId && owned.GetValueOrDefault(other.RowId) > 0))
            .Select(job => (Name: job.Name.ExtractText(), Value: owned[job.RowId])).Where(entry => entry.Name.Length > 0)
            .OrderByDescending(entry => entry.Value).ToArray();
        if (below.Length > 0)
            lines.Add($"  Jobs sous le niveau {cap} ({below.Length}) : {string.Join(", ", below.Take(12).Select(entry => $"{entry.Name} {entry.Value}"))} · détecté");
        foreach (var (groupName, ids) in data.JournalGroups(data.Graph).Where(group => IsWeaponSeries(group.Name)))
        {
            var done = ids.Count(character.Completed);
            if (done > 0 && done < ids.Length)
                lines.Add($"  {groupName} — {done}/{ids.Length} quêtes · `ffxiv-guide suite \"{groupName}\"` · détecté");
        }
        if (Snapshot.Currencies.GetValueOrDefault(26807u) is var gems and > 0)
            lines.Add($"  ALÉA : {gems} gemmes bicolores en poche · détecté");
        lines.Add("  Trains de chasse, collections, mirages et hauts faits : non lus par le guide.");
        return new GuideReply(true, lines) { Data = rows };
    }

    private static bool IsWeaponSeries(string name)
    {
        var normalized = QuestGraph.Normalize(name);
        return normalized.Contains("arme", StringComparison.Ordinal) && (normalized.Contains("relique", StringComparison.Ordinal)
            || normalized.Contains("zodia", StringComparison.Ordinal) || normalized.Contains("anima", StringComparison.Ordinal)
            || normalized.Contains("eureka", StringComparison.Ordinal) || normalized.Contains("resistance", StringComparison.Ordinal)
            || normalized.Contains("manderville", StringComparison.Ordinal) || normalized.Contains("phantasm", StringComparison.Ordinal));
    }

    private GuideReply Endgame()
    {
        var cap = ActivityCatalog.MaxLevel(character);
        var lines = new List<string> { $"Fin de jeu (niveau {cap}) :" };
        var types = data.Sheet<ContentType>();
        var duties = data.Sheet<ContentFinderCondition>();
        var rows = new List<object>();
        foreach (var typeId in EndgameContent)
        {
            var states = DutiesOf(typeId).Where(state => duties.GetRowOrDefault(state.DutyId)?.ClassJobLevelRequired >= cap).ToArray();
            if (states.Length == 0)
                continue;
            var name = types.GetRowOrDefault(typeId)?.Name.ExtractText() ?? $"Contenu #{typeId}";
            var open = states.Where(state => state.Unlocked && !state.Completed)
                .Select(state => duties.GetRowOrDefault(state.DutyId)?.Name.ExtractText() ?? "").Where(text => text.Length > 0).ToArray();
            lines.Add($"  {name} — {states.Count(state => state.Unlocked)}/{states.Length} débloqués · {states.Count(state => state.Completed)} terminés · détecté");
            if (open.Length > 0)
                lines.Add($"    jamais terminés : {string.Join(", ", open.Take(6))}{(open.Length > 6 ? "…" : "")}");
            rows.Add(new { contenu = name, total = states.Length, debloques = states.Count(state => state.Unlocked), termines = states.Count(state => state.Completed), aTerminer = open });
        }
        foreach (var key in new[] { "memoquartz", "raids", "roulette-5" })
            if (ActivityCatalog.All(data).FirstOrDefault(activity => activity.Key == key) is { } activity)
            {
                var status = Resolve(activity);
                lines.Add($"  [{ActivityCatalog.Label(status.State)}] {activity.Name} — {status.Progress} · {ActivityCatalog.Label(status.Evidence)}");
            }
        return new GuideReply(true, lines) { Data = rows };
    }

    private IEnumerable<DutyState> DutiesOf(uint contentType)
    {
        var duties = data.Sheet<ContentFinderCondition>();
        return Snapshot.Duties.Values.Where(state => duties.GetRowOrDefault(state.DutyId)?.ContentType.RowId == contentType);
    }
}
