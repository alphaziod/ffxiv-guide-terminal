// Activity tracker commands: quotidien, hebdo, farm, gils, monnaies, endgame, reset, activite,
// priorites, contenus. Text is for the player; every command also returns structured data for
// `--json` (see docs/schemas-json.md).

using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

/// <summary>One activity as shown by the dashboards (also the JSON shape, camelCase).</summary>
/// <param name="Deblocage">How the activity is unlocked, or what is missing.</param>
/// <param name="Eligibilite">Whether the current job / gear can take part.</param>
/// <param name="Recompense">Whether the reward of the period is still available.</param>
/// <param name="Compteur">"fait/maximum" for activities with several attempts or rewards.</param>
internal sealed record ActivityView(string Cle, string Nom, string Categorie, string Etat, string Fiabilite, string Progression,
    DateTimeOffset? Reset, string? ResetLocal, int Valeur, int DureeMinutes, string Gain, string CommentFaire,
    string? Deblocage = null, string? Eligibilite = null, string? Recompense = null, string? Compteur = null,
    string? Limite = null, string? Lieu = null, string[]? Objectifs = null);

internal sealed class ActivityGuide(GameCatalog data, ICharacter character, IActivityLog log, DateTimeOffset now, TimeZoneInfo zone)
{
    /// <summary>Content types followed by `farm` (ContentType rows; their names come from the game).</summary>
    private static readonly uint[] FarmContent = [21, 30, 26, 29, 38, 9, 37];

    /// <summary>Content types followed by `endgame`: dungeons, trials, raids, ultimates, chaotic raids.</summary>
    private static readonly uint[] EndgameContent = [2, 4, 5, 28, 37];

    private const uint DeepDungeons = 21;
    private const uint TreasureDungeons = 9;

    private ActivitySnapshot Snapshot => character.Activities!;
    private ActivityContext? context;
    private ActivityContext Context => context ??= new(data, character, Snapshot, now, zone, new Locator(data));

    internal GuideReply Run(GuideRequest request)
    {
        if (character.Activities is null)
            return GuideReply.Error(Loc.T("Le suivi des activités n’est pas lisible pour l’instant : attends que le personnage soit chargé."));
        return request.Mode switch
        {
            "quotidien" => Dashboard(ActivityCatalog.Daily, Loc.T("Activités quotidiennes"), ResetKind.Daily),
            "hebdo" => Dashboard(ActivityCatalog.Weekly, Loc.T("Activités hebdomadaires"), ResetKind.Weekly),
            "farm" => Farm(),
            "endgame" => Endgame(),
            "reset" => Resets(),
            "priorites" => Priorities(request.Objectif),
            "activite" => Detail(request.Query, request.Cible),
            "contenus" => LockedContent(request.Query),
            _ => GuideReply.Error(Loc.T("Commande inconnue.")),
        };
    }

    // ── Status of one activity ───────────────────────────────────────────────

    /// <summary>
    /// Combines the unlock check, what the game says and the player's notes. A locked activity is
    /// always "pas encore disponible"; a detected value wins over a contradicting note; notes only
    /// count for the current period.
    /// </summary>
    internal ActivityStatus Resolve(Activity activity)
    {
        var unlock = activity.Requires?.Invoke(Context);
        if (unlock is { Open: false })
            return new ActivityStatus(ActivityState.Locked, Evidence.Detected, unlock.Detail) { Unlock = unlock.Detail };
        var unlockText = unlock is null ? null : unlock.Open == true ? unlock.Detail : Loc.F("non vérifié : {0}", unlock.Detail);

        var detected = activity.Detect?.Invoke(Context);
        if (detected is { State: ActivityState.Done or ActivityState.Locked or ActivityState.Repeatable })
            return detected with { Unlock = detected.Unlock ?? unlockText };

        var marks = MarksThisPeriod(activity);
        if (marks.Count > 0)
        {
            var count = Math.Min(marks.Count, activity.MaxCount);
            if (detected is { Evidence: Evidence.Detected, State: ActivityState.ToDo or ActivityState.InProgress })
                return detected with { Progress = Loc.F("{0} (noté à la main, mais le jeu indique encore ceci)", detected.Progress), Unlock = unlockText };
            var full = count >= activity.MaxCount;
            var progress = activity.MaxCount > 1 ? Loc.F("{0}/{1} noté(s) à la main", count, activity.MaxCount) : Loc.T("noté fait");
            return new ActivityStatus(full ? ActivityState.Done : ActivityState.InProgress, Evidence.Manual,
                Loc.F("{0}, dernière note {1}", progress, ResetClock.Local(marks[^1], zone)))
            { Unlock = unlockText, Counter = activity.MaxCount > 1 ? (count, activity.MaxCount) : null };
        }
        if (detected is not null)
            return detected with { Unlock = detected.Unlock ?? unlockText };
        if (activity.Category == ActivityCatalog.Repeatable)
            return new ActivityStatus(ActivityState.Repeatable, Evidence.Unavailable, Loc.F("répétable ; progression non lue ({0})", activity.Limit ?? Loc.T("sans limite"))) { Unlock = unlockText };
        return new ActivityStatus(ActivityState.Unknown, Evidence.Unavailable,
            activity.Unread ?? Loc.F("pas lisible en jeu : `activite {0} fait` pour le noter", activity.Key))
        { Unlock = unlockText, Counter = activity.MaxCount > 1 ? (0, activity.MaxCount) : null };
    }

    private List<DateTimeOffset> MarksThisPeriod(Activity activity)
    {
        if (Snapshot.CharacterKey.Length == 0)
            return [];
        var marks = log.Marks(Snapshot.CharacterKey, activity.Key);
        // Activities without a reset (timers) keep a note for 20 hours.
        return ResetClock.Period(activity.Reset, now, Snapshot.Region) is { } period
            ? marks.Where(mark => mark >= period.Start && mark <= now.AddMinutes(5)).ToList()
            : marks.Where(mark => now - mark < TimeSpan.FromHours(20)).ToList();
    }

    private ActivityView View(Activity activity, ActivityStatus status)
    {
        var reset = ResetClock.Period(activity.Reset, now, Snapshot.Region)?.End;
        return new ActivityView(activity.Key, activity.Name, activity.Category, ActivityCatalog.Label(status.State),
            ActivityCatalog.Label(status.Evidence), status.Progress, reset, reset is { } when ? ResetClock.Format(when, now, zone) : null,
            activity.Value, activity.Minutes, activity.Gain, activity.HowTo,
            status.Unlock, status.Eligibility, status.Reward, status.Counter is { } counter ? $"{counter.Done}/{counter.Max}" : null,
            activity.Limit, activity.Where?.Invoke(Context), activity.Goals);
    }

    private static string Line(ActivityView view) =>
        Loc.F("  [{0}] {1} — {2} · {3}", Loc.T(view.Etat), view.Nom, view.Progression, Loc.T(view.Fiabilite))
        + (view.DureeMinutes > 0 ? Loc.F(" · ≈{0} min", view.DureeMinutes) : "");

    // ── Dashboards ───────────────────────────────────────────────────────────

    private static readonly (ActivityState State, string Title)[] Sections =
    [
        (ActivityState.ToDo, "À faire"), (ActivityState.InProgress, "En cours"), (ActivityState.Unknown, "À vérifier (non lisible en jeu)"),
        (ActivityState.Waiting, "En attente d’un minuteur ou d’une ouverture"), (ActivityState.Repeatable, "Répétables, sans limite"),
        (ActivityState.Done, "Faits"), (ActivityState.Locked, "Pas encore disponibles (déblocage requis)"),
    ];

    internal (Activity Activity, ActivityStatus Status)[] Entries(params string[] categories) =>
        ActivityCatalog.All(data).Where(activity => categories.Contains(activity.Category))
            .Select(activity => (activity, Resolve(activity))).ToArray();

    private GuideReply Dashboard(string category, string title, ResetKind reset)
    {
        var entries = Entries(category);
        var views = entries.Select(entry => View(entry.Activity, entry.Status)).ToArray();
        var counted = entries.Where(entry => entry.Status.State is not (ActivityState.Locked or ActivityState.Repeatable)).ToArray();
        var done = counted.Count(entry => entry.Status.State is ActivityState.Done or ActivityState.Waiting);
        var period = ResetClock.Period(reset, now, Snapshot.Region)!.Value;
        var lines = new List<string>
        {
            Loc.F("{0} — {1}/{2} faites ou en attente (hors activités verrouillées) · remise à zéro {3} · heure locale {4}.", title, done, counted.Length,
                ResetClock.Format(period.End, now, zone), ResetClock.OffsetLabel(now, zone)),
        };
        if (category == ActivityCatalog.Daily)
            lines.Add(Loc.F("Grande Compagnie : remise à zéro {0}.", ResetClock.Format(ResetClock.Period(ResetKind.GrandCompany, now)!.Value.End, now, zone)));
        foreach (var (state, sectionTitle) in Sections)
        {
            var section = entries.Select((entry, index) => (entry.Status, View: views[index])).Where(entry => entry.Status.State == state)
                .OrderByDescending(entry => entry.View.Valeur).ToArray();
            if (section.Length == 0)
                continue;
            lines.Add($"{Loc.T(sectionTitle)} ({section.Length})");
            foreach (var (_, view) in section)
                lines.Add(Line(view));
        }
        lines.Add(Loc.T("Détail, déblocage et gains : `ffxiv-guide activite NOM` · noter une activité non lisible : `ffxiv-guide activite NOM fait` (ou `+1`)."));
        return new GuideReply(true, lines) { Data = views };
    }

    private GuideReply Priorities(string? objective)
    {
        objective = objective is null ? null : QuestGraph.Normalize(objective).Replace(' ', '-');
        if (objective is not null && !ActivityCatalog.Objectives.Contains(objective))
            return GuideReply.Error(Loc.F("Objectif inconnu « {0} ». Objectifs : {1}.", objective, string.Join(", ", ActivityCatalog.Objectives)));
        // Locked activities are never offered: only what can be done now (or must be checked) is ranked.
        var ranked = Entries(ActivityCatalog.Daily, ActivityCatalog.Weekly, ActivityCatalog.Repeatable)
            .Where(entry => entry.Status.State is ActivityState.ToDo or ActivityState.InProgress or ActivityState.Unknown
                || (objective is not null && entry.Status.State == ActivityState.Repeatable))
            .Where(entry => objective is null || entry.Activity.Goals.Contains(objective))
            .Select(entry => (entry.Activity, entry.Status, Score: Score(entry.Activity, entry.Status, objective, out var reason), Reason: reason))
            .OrderByDescending(entry => entry.Score).Take(10).ToArray();
        var heading = objective is null ? Loc.T("Priorités maintenant") : Loc.F("Priorités pour l’objectif « {0} »", objective);
        if (ranked.Length == 0)
            return new GuideReply(true, [Loc.F("{0} : rien à faire tout de suite parmi ce qui est lisible. `ffxiv-guide farm` pour des idées.", heading)]) { Data = Array.Empty<ActivityView>() };
        var lines = new List<string> { objective is null
            ? Loc.F("{0} ({1}) — classées par intérêt, urgence et durée :", heading, ranked.Length)
            : Loc.F("{0} ({1}) — classées par intérêt pour cet objectif, urgence et durée :", heading, ranked.Length) };
        lines.AddRange(ranked.Select((entry, index) =>
            Loc.F("  {0}. {1} — {2} ({3})", index + 1, entry.Activity.Name, entry.Status.Progress, entry.Reason)));
        lines.Add(Loc.T("Les activités verrouillées n’apparaissent jamais ici : `ffxiv-guide contenus` liste ce qui reste à débloquer."));
        return new GuideReply(true, lines) { Data = ranked.Select(entry => View(entry.Activity, entry.Status)).ToArray() };
    }

    /// <summary>Interest (boosted by the chosen objective), urgency before the reset, then short activities.</summary>
    private int Score(Activity activity, ActivityStatus status, string? objective, out string reason)
    {
        var notes = new List<string> { Loc.F("intérêt {0}/5", activity.Value) };
        var score = activity.Value * 10;
        if (objective is not null && activity.Goals.Length > 0 && activity.Goals[0] == objective)
        {
            score += 15;
            notes.Add(Loc.F("sert d’abord « {0} »", objective));
        }
        if (ResetClock.Period(activity.Reset, now, Snapshot.Region) is { } period)
        {
            var left = period.End - now;
            var urgent = activity.Reset is ResetKind.Daily or ResetKind.GrandCompany ? left < TimeSpan.FromHours(4) : left < TimeSpan.FromHours(36);
            if (urgent)
            {
                score += 20;
                notes.Add(Loc.F("remise à zéro dans {0}", ResetClock.Duration(left)));
            }
        }
        if (status.State == ActivityState.InProgress)
        {
            score += 5;
            notes.Add(Loc.T("déjà commencé"));
        }
        if (status.State == ActivityState.Unknown)
        {
            score -= 8;
            notes.Add(Loc.T("à vérifier"));
        }
        if (status.State == ActivityState.Repeatable)
            score -= 10;
        score -= activity.Minutes / 15;
        if (activity.Minutes > 0)
            notes.Add(Loc.F("≈{0} min", activity.Minutes));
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
                || QuestGraph.Normalize(activity.NameFr).Contains(wanted, StringComparison.Ordinal)
                || (activity.Aliases ?? []).Any(alias => QuestGraph.Normalize(alias).Contains(wanted, StringComparison.Ordinal))).ToArray();
        if (matches.Length == 0)
            return GuideReply.Error(Loc.F("Aucune activité ne correspond à « {0} ».", query),
                Loc.F("Activités : {0}, roulette-N.", string.Join(", ", all.Where(activity => !activity.Key.StartsWith("roulette-", StringComparison.Ordinal)).Select(activity => activity.Key))));
        if (matches.Length > 1 && action is not null)
            return GuideReply.Error(Loc.F("Plusieurs activités correspondent : {0}. Précise la clé.", string.Join(", ", matches.Select(activity => $"{activity.Name} ({activity.Key})"))));

        var lines = new List<string>();
        if (action is "fait" or "annule" or "+1")
        {
            var activity = matches[0];
            if (Snapshot.CharacterKey.Length == 0)
                return GuideReply.Error(Loc.T("Personnage non identifié : impossible d’enregistrer une note pour l’instant."));
            if (action != "annule" && Resolve(activity) is { State: ActivityState.Locked } locked)
                return GuideReply.Error(Loc.F("{0} n’est pas encore disponible : {1}", activity.Name, locked.Progress));
            if (action != "annule" && activity.Category is ActivityCatalog.Repeatable)
                return GuideReply.Error(Loc.F("{0} est répétable sans limite : rien à noter.", activity.Name));
            var already = MarksThisPeriod(activity).Count;
            switch (action)
            {
                case "fait":
                    log.Add(Snapshot.CharacterKey, activity.Key, now, Math.Max(1, activity.MaxCount - already));
                    lines.Add(Loc.F("Noté : {0} fait (jusqu’à la prochaine remise à zéro).", activity.Name));
                    break;
                case "+1":
                    log.Add(Snapshot.CharacterKey, activity.Key, now);
                    lines.Add(Loc.F("Noté : {0} {1}/{2}.", activity.Name, Math.Min(already + 1, activity.MaxCount), activity.MaxCount));
                    break;
                default:
                    log.Clear(Snapshot.CharacterKey, activity.Key);
                    lines.Add(Loc.F("Notes retirées : {0}.", activity.Name));
                    break;
            }
        }
        var views = new List<ActivityView>();
        foreach (var activity in matches)
        {
            var status = Resolve(activity);
            var view = View(activity, status);
            views.Add(view);
            lines.Add(Loc.F("{0} [{1}] — {2}", activity.Name, activity.Key, Loc.T(view.Etat)));
            lines.Add(Loc.F("  État : {0} ({1}).", status.Progress, Loc.T(view.Fiabilite)));
            if (view.Deblocage is { } unlock) lines.Add(Loc.F("  Déblocage : {0}.", unlock));
            if (view.Eligibilite is { } eligibility) lines.Add(Loc.F("  Éligibilité : {0}.", eligibility));
            if (view.Recompense is { } reward) lines.Add(Loc.F("  Récompense : {0}.", reward));
            if (view.Compteur is { } counter) lines.Add(Loc.F("  Compteur : {0}.", counter));
            lines.Add(view.ResetLocal is { } reset ? Loc.F("  Remise à zéro : {0}.", reset) : Loc.T("  Pas de remise à zéro fixe."));
            if (view.Limite is { } limit) lines.Add(Loc.F("  Limite : {0}.", limit));
            if (view.Lieu is { } where) lines.Add(Loc.F("  Lieu : {0}.", where));
            lines.Add(activity.Minutes > 0
                ? Loc.F("  Gain : {0} · intérêt {1}/5 · ≈{2} min.", activity.Gain, activity.Value, activity.Minutes)
                : Loc.F("  Gain : {0} · intérêt {1}/5.", activity.Gain, activity.Value));
            lines.Add(Loc.F("  Comment : {0}", activity.HowTo));
        }
        return new GuideReply(true, lines) { Data = views };
    }

    // ── Resets ───────────────────────────────────────────────────────────────

    private GuideReply Resets()
    {
        var rows = new List<(string Name, DateTimeOffset When, string Source)>
        {
            (Loc.T("Remise à zéro quotidienne (missions aléatoires, peuples alliés, Mini Cactpot, contrats de chasse)"), ResetClock.Period(ResetKind.Daily, now)!.Value.End, "calculé"),
            (Loc.T("Grande Compagnie (approvisionnement, entraînements d’escadron)"), ResetClock.Period(ResetKind.GrandCompany, now)!.Value.End, "calculé"),
            (Loc.T("Remise à zéro hebdomadaire (mémoquartz, nouveau carnet de Khloé, livraisons, raids, élites, mission prioritaire)"), ResetClock.Period(ResetKind.Weekly, now)!.Value.End, "calculé"),
        };
        var fashion = ResetClock.Period(ResetKind.FashionReport, now)!.Value;
        rows.Add(fashion.IsOpen ? (Loc.T("Fin de la revue de mode"), fashion.End, "calculé") : (Loc.T("Ouverture de la revue de mode"), fashion.End.AddDays(-4), "calculé"));
        rows.Add((Loc.T("Tirage du Jumbo Cactpot"), ResetClock.Period(ResetKind.JumboCactpot, now, Snapshot.Region)!.Value.End, "calculé"));
        if (Snapshot.NextMapAllowance is { } map && map > now)
            rows.Add((Loc.T("Prochaine carte au trésor récoltable"), map, "détecté"));
        if (Snapshot.NextLeveAllowances is { } leves && leves > now)
            rows.Add((Loc.T("+3 mandats"), leves, "détecté"));
        if (Snapshot.WondrousTailsExpires is { } bingo && bingo > now && Snapshot.HasWondrousTails is true)
            rows.Add((Loc.T("Expiration du carnet de Khloé en main"), bingo, "détecté"));
        if (Snapshot.Retainers?.Where(retainer => retainer.VentureDone > now).Min(retainer => retainer.VentureDone) is { } venture)
            rows.Add((Loc.T("Prochain retour de servant"), venture, "détecté"));
        rows.Sort((left, right) => left.When.CompareTo(right.When));
        var lines = new List<string> { Loc.F("Prochaines remises à zéro — heure locale ({0}, changement d’heure pris en compte) :", ResetClock.OffsetLabel(now, zone)) };
        lines.AddRange(rows.Select(row => $"  {ResetClock.Format(row.When, now, zone)} — {row.Name} · {Loc.T(row.Source)}"));
        return new GuideReply(true, lines)
        {
            Data = rows.Select(row => new { nom = row.Name, utc = row.When, local = TimeZoneInfo.ConvertTime(row.When, zone), fiabilite = row.Source }).ToArray(),
        };
    }

    // ── Farm, endgame and content to unlock ──────────────────────────────────

    private GuideReply Farm()
    {
        var lines = new List<string> { Loc.T("Contenus à farmer, sans remise à zéro :") };
        var rows = new List<object>();
        foreach (var (activity, status) in Entries(ActivityCatalog.Repeatable))
            lines.Add(Loc.F("  [{0}] {1} — {2} · {3}", ActivityCatalog.Text(status.State), activity.Name, status.Progress, ActivityCatalog.Text(status.Evidence)));
        var types = data.Sheet<ContentType>();
        foreach (var typeId in FarmContent)
        {
            var duties = DutiesOf(typeId).ToArray();
            if (duties.Length == 0)
                continue;
            var name = types.GetRowOrDefault(typeId)?.Name.ExtractText() ?? Loc.F("Contenu #{0}", typeId);
            var completed = duties.Count(duty => duty.State.Completed);
            if (typeId == TreasureDungeons)
            {
                lines.Add(Loc.F("  {0} — {1} donjons, accessibles uniquement par certaines cartes au trésor (pas de déblocage) · {2} terminés · détecté", name, duties.Length, completed));
                rows.Add(new { contenu = name, total = duties.Length, acces = "par carte", termines = completed });
                continue;
            }
            var open = duties.Where(duty => IsOpen(duty.Duty, duty.State)).ToArray();
            var detail = typeId == DeepDungeons ? Loc.T(" · paliers suivants selon ta sauvegarde (non lisible)") : "";
            lines.Add(Loc.F("  {0} — {1}/{2} débloqués · {3} terminés{4} · détecté", name, open.Length, duties.Length, completed, detail));
            if (FirstLocked(duties) is { } next)
                lines.Add(Loc.F("      prochain déblocage : {0}", next));
            rows.Add(new { contenu = name, total = duties.Length, debloques = open.Length, termines = completed });
        }
        var tribes = data.Sheet<BeastTribe>().Where(tribe => tribe.RowId > 0 && !tribe.Name.IsEmpty)
            .Select(tribe => (Name: tribe.Name.ExtractText(), Max: (int)tribe.MaxRank, Now: character.Reputation(tribe.RowId)?.Rank))
            .Where(tribe => tribe.Now is > 0 && tribe.Now < tribe.Max).ToArray();
        if (tribes.Length > 0)
            lines.Add(Loc.F("  Réputations à monter ({0}) : {1} · détecté", tribes.Length, string.Join(", ", tribes.Select(tribe => $"{tribe.Name} {tribe.Now}/{tribe.Max}"))));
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
            lines.Add(Loc.F("  Jobs sous le niveau {0} ({1}) : {2} · détecté", cap, below.Length, string.Join(", ", below.Take(12).Select(entry => $"{entry.Name} {entry.Value}"))));
        foreach (var (groupName, ids) in data.JournalGroups(data.Graph).Where(group => IsWeaponSeries(group.Name)))
        {
            var done = ids.Count(character.Completed);
            if (done > 0 && done < ids.Length)
                lines.Add(Loc.F("  {0} — {1}/{2} quêtes · `ffxiv-guide suite \"{0}\"` · détecté", groupName, done, ids.Length));
        }
        foreach (var (label, (ownedCount, total)) in Snapshot.Collections)
            lines.Add(Loc.F("  Collection — {0} : {1}/{2} · détecté (total = lignes du jeu, certaines ne s’obtiennent plus)", Loc.T(label), ownedCount, total));
        if (!Snapshot.Collections.ContainsKey("Hauts faits"))
            lines.Add(Loc.T("  Collection — Hauts faits : non lus tant que la fenêtre des hauts faits n’a pas été ouverte pendant la session."));
        lines.Add(Loc.T("  Trains de chasse et rangs des ALÉA partagés : non lus par le guide."));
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
        var lines = new List<string> { Loc.F("Fin de jeu (niveau {0}) :", cap) };
        var types = data.Sheet<ContentType>();
        var rows = new List<object>();
        foreach (var typeId in EndgameContent)
        {
            var duties = DutiesOf(typeId).Where(duty => duty.Duty.ClassJobLevelRequired >= cap).ToArray();
            if (duties.Length == 0)
                continue;
            var name = types.GetRowOrDefault(typeId)?.Name.ExtractText() ?? Loc.F("Contenu #{0}", typeId);
            var unlocked = duties.Count(duty => duty.State.Unlocked);
            var completed = duties.Count(duty => duty.State.Completed);
            var open = duties.Where(duty => duty.State.Unlocked && !duty.State.Completed).Select(duty => duty.Duty.Name.ExtractText()).ToArray();
            lines.Add(Loc.F("  {0} — {1}/{2} débloqués · {3} terminés · détecté", name, unlocked, duties.Length, completed));
            if (open.Length > 0)
                lines.Add(Loc.F("    débloqués, jamais terminés : {0}{1}", string.Join(", ", open.Take(6)), open.Length > 6 ? "…" : ""));
            if (FirstLocked(duties) is { } next)
                lines.Add(Loc.F("    prochain déblocage : {0}", next));
            rows.Add(new { contenu = name, total = duties.Length, debloques = unlocked, termines = completed, aTerminer = open });
        }
        foreach (var key in new[] { "memoquartz", "raids", "roulette-5", "roulette-8" })
            if (ActivityCatalog.All(data).FirstOrDefault(activity => activity.Key == key) is { } activity)
            {
                var status = Resolve(activity);
                lines.Add(Loc.F("  [{0}] {1} — {2} · {3}", ActivityCatalog.Text(status.State), activity.Name, status.Progress, ActivityCatalog.Text(status.Evidence)));
            }
        lines.Add(Loc.T("Liste complète de ce qui reste à débloquer, avec quêtes et lieux : `ffxiv-guide contenus [TYPE]`."));
        return new GuideReply(true, lines) { Data = rows };
    }

    /// <summary>Named list of locked duties, with the quest that unlocks each one and where it starts.</summary>
    private GuideReply LockedContent(string query)
    {
        var types = data.Sheet<ContentType>();
        var wanted = QuestGraph.Normalize(query);
        var selected = types.Where(type => !type.Name.IsEmpty && type.RowId != TreasureDungeons
            && (wanted.Length == 0 || QuestGraph.Normalize(type.Name.ExtractText()).Contains(wanted, StringComparison.Ordinal))).ToArray();
        if (selected.Length == 0)
            return GuideReply.Error(Loc.F("Aucun type de contenu ne correspond à « {0} ».", query),
                Loc.F("Types : {0}.", string.Join(", ", types.Where(type => !type.Name.IsEmpty).Select(type => type.Name.ExtractText()).Distinct())));
        var lines = new List<string>();
        var rows = new List<object>();
        var limit = wanted.Length == 0 ? 5 : 40;
        foreach (var type in selected)
        {
            var locked = DutiesOf(type.RowId).Where(duty => !IsOpen(duty.Duty, duty.State) && OwnsExpansion(duty.Duty))
                .OrderBy(duty => duty.Duty.ClassJobLevelRequired).ThenBy(duty => duty.Duty.SortKey).ToArray();
            if (locked.Length == 0)
                continue;
            lines.Add(Loc.F("{0} — {1} à débloquer :", type.Name.ExtractText(), locked.Length));
            foreach (var (duty, _) in locked.Take(limit))
            {
                var how = UnlockText(duty);
                lines.Add(duty.ItemLevelRequired > 0
                    ? Loc.F("  - {0} · niv. {1} · niveau d’objet {2} · {3}", duty.Name.ExtractText(), duty.ClassJobLevelRequired, duty.ItemLevelRequired, how)
                    : Loc.F("  - {0} · niv. {1} · {2}", duty.Name.ExtractText(), duty.ClassJobLevelRequired, how));
                rows.Add(new { type = type.Name.ExtractText(), mission = duty.Name.ExtractText(), niveau = duty.ClassJobLevelRequired, niveauObjet = duty.ItemLevelRequired, deblocage = how });
            }
            if (locked.Length > limit)
                lines.Add(Loc.F("  … et {0} autres : `ffxiv-guide contenus \"{1}\"`.", locked.Length - limit, type.Name.ExtractText()));
        }
        if (lines.Count == 0)
            lines.Add(Loc.T("Rien à débloquer dans cette sélection pour les extensions possédées."));
        return new GuideReply(true, lines) { Data = rows };
    }

    private bool OwnsExpansion(ContentFinderCondition duty) =>
        character.MaxExpansion < 0 || duty.RequiredExVersion.RowId <= (uint)character.MaxExpansion;

    private string UnlockText(ContentFinderCondition duty) => duty.UnlockType == 1 && duty.UnlockCriteria.RowId > 0
        ? Context.Where.Quest(duty.UnlockCriteria.RowId)
        : Loc.T("déblocage non décrit par le client (souvent la quête ou la mission précédente de la série)");

    /// <summary>Unlocked as far as the player can tell: the unlock quest is done, or the game flag says so.</summary>
    private bool IsOpen(ContentFinderCondition duty, DutyState state) =>
        duty.UnlockType == 1 && duty.UnlockCriteria.RowId > 0 ? character.Completed(duty.UnlockCriteria.RowId) : state.Unlocked;

    private string? FirstLocked((ContentFinderCondition Duty, DutyState State)[] duties) =>
        duties.Where(duty => !IsOpen(duty.Duty, duty.State) && OwnsExpansion(duty.Duty)).OrderBy(duty => duty.Duty.ClassJobLevelRequired)
            .Select(duty => $"{duty.Duty.Name.ExtractText()} — {UnlockText(duty.Duty)}").FirstOrDefault();

    private IEnumerable<(ContentFinderCondition Duty, DutyState State)> DutiesOf(uint contentType)
    {
        var duties = data.Sheet<ContentFinderCondition>();
        foreach (var state in Snapshot.Duties.Values)
            if (duties.GetRowOrDefault(state.DutyId) is { } duty && duty.ContentType.RowId == contentType && !duty.Name.IsEmpty)
                yield return (duty, state);
    }
}
