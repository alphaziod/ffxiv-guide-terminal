// The recurring activities the tracker knows: how each one is unlocked, whether the current job
// can do it, whether it is done for the current period, and what it gives.
//
// Reliability is explicit: a status is "détecté" (read from the game), "calculé" (derived from a
// timer or a reset), "confirmé à la main" (noted by the player) or "non lisible". An activity is
// never reported as done without one of the first three, and a locked activity is never offered
// as something to do now.
//
// Quest ids used below are fixed game content (the quest that opens a feature), not facts about a
// particular character.

using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

internal enum ActivityState { Done, ToDo, InProgress, Waiting, Locked, Unknown, Repeatable }

internal enum Evidence { Detected, Computed, Manual, Unavailable }

/// <summary>State of an activity for the current period.</summary>
/// <param name="Progress">What is known right now, in French.</param>
internal sealed record ActivityStatus(ActivityState State, Evidence Evidence, string Progress)
{
    /// <summary>How the activity is unlocked, or why it is not (null when not checked).</summary>
    internal string? Unlock { get; init; }

    /// <summary>Whether the current job / gear can take part right now (null when not relevant).</summary>
    internal string? Eligibility { get; init; }

    /// <summary>Whether the reward of the period is still available.</summary>
    internal string? Reward { get; init; }

    /// <summary>Attempts or rewards counted this period, out of the maximum.</summary>
    internal (int Done, int Max)? Counter { get; init; }
}

/// <summary>Result of an unlock check: Open null = could not be verified.</summary>
internal sealed record Unlock(bool? Open, string Detail);

/// <summary>Everything a detector may look at, for one request.</summary>
internal sealed record ActivityContext(GameCatalog Data, ICharacter Character, ActivitySnapshot Snapshot, DateTimeOffset Now, TimeZoneInfo Zone, Locator Where)
{
    internal Unlock Quest(uint questId, string? what = null)
    {
        var name = Data.Sheet<Quest>().GetRowOrDefault(questId)?.Name.ExtractText() ?? $"#{questId}";
        return Character.Completed(questId)
            ? new Unlock(true, Loc.F("débloqué (quête « {0} » terminée)", name))
            : new Unlock(false, what is null ? Where.Quest(questId) : Loc.F("{0} : {1}", Loc.T(what), Where.Quest(questId)));
    }

    internal int BestLevel(params uint[] jobs) =>
        jobs.Select(job => Character.JobLevels.GetValueOrDefault(job)).DefaultIfEmpty(0).Max();
}

/// <summary>One activity of the dashboards.</summary>
/// <param name="Key">Short id used by `activite` (lowercase, no accents).</param>
/// <param name="Category">quotidien, hebdo, repetable or farm.</param>
/// <param name="Value">Interest from 1 to 5, used to rank `priorites`.</param>
/// <param name="Minutes">Rough time needed.</param>
/// <param name="Detect">Reads the game; returns null when the game gives nothing usable.</param>
/// <param name="Unread">What to tell the player when <paramref name="Detect"/> has nothing.</param>
internal sealed record Activity(string Key, string NameFr, string Category, ResetKind Reset, int Value, int Minutes,
    string GainFr, string HowToFr, Func<ActivityContext, ActivityStatus?>? Detect = null, string[]? Aliases = null, string? UnreadFr = null)
{
    // The catalogue is built once, in French: the texts are translated when they are read.
    internal string Name => Loc.T(NameFr);

    internal string Gain => Loc.T(GainFr);

    internal string HowTo => Loc.T(HowToFr);

    internal string? Unread => UnreadFr is null ? null : Loc.T(UnreadFr);

    /// <summary>Unlock check; a closed result makes the activity "pas encore disponible".</summary>
    internal Func<ActivityContext, Unlock?>? Requires { get; init; }

    /// <summary>Objectives this activity serves: gils, equipement, pgs, experience, montures, completion, deblocages.</summary>
    internal string[] Goals { get; init; } = [];

    /// <summary>Where it happens (fixed text, or computed from the game data).</summary>
    internal Func<ActivityContext, string?>? Where { get; init; }

    /// <summary>Limit per period, in words ("3 tickets par jour").</summary>
    internal string? LimitFr { get; init; }

    internal string? Limit => LimitFr is null ? null : Loc.T(LimitFr);

    /// <summary>For manual tracking: number of notes that make the activity complete (1 = a single "fait").</summary>
    internal int MaxCount { get; init; } = 1;
}

internal static class ActivityCatalog
{
    internal const string Daily = "quotidien";
    internal const string Weekly = "hebdo";
    internal const string Repeatable = "repetable";
    internal const string Farm = "farm";

    internal static readonly string[] Objectives = ["gils", "equipement", "pgs", "experience", "montures", "completion", "deblocages"];

    // Feature unlock quests (game content).
    private const uint GoldSaucerQuest = 65971;     // « Bienvenue au Gold Saucer ! »
    private const uint TripleTriadQuest = 65973;    // « Triple Triade en trois mots »
    private const uint FashionReportQuest = 68617;  // « Le masque et le costume »
    private const uint BlueMage = 36;
    private static readonly uint[] Gatherers = [16, 17, 18];

    internal static string Label(ActivityState state) => state switch
    {
        ActivityState.Done => "fait",
        ActivityState.ToDo => "à faire",
        ActivityState.InProgress => "en cours",
        ActivityState.Waiting => "en attente",
        ActivityState.Locked => "pas encore disponible",
        ActivityState.Repeatable => "répétable",
        _ => "à vérifier",
    };

    /// <summary>The state in the answer language (<see cref="Label(ActivityState)"/> stays French for the structured data).</summary>
    internal static string Text(ActivityState state) => Loc.T(Label(state));

    internal static string Text(Evidence evidence) => Loc.T(Label(evidence));

    internal static string Label(Evidence evidence) => evidence switch
    {
        Evidence.Detected => "détecté",
        Evidence.Computed => "calculé",
        Evidence.Manual => "confirmé à la main",
        _ => "non lisible",
    };

    private static Item[]? currencies;
    private static Lumina.Data.Language currenciesLanguage;

    /// <summary>
    /// Currencies: items of ItemUICategory 63 (gil, seals, tomestones…) or 100 (scrips, gems, allied
    /// society tokens…) that a vendor accepts as payment, plus gil.
    /// </summary>
    internal static IReadOnlyList<Item> CurrencyItems(GameCatalog data)
    {
        if (currencies is not null && currenciesLanguage == Loc.GameLanguage)
            return currencies;
        currenciesLanguage = Loc.GameLanguage;
        var paid = EconomyGuide.Exchanges(data).ByCurrency.Select(group => group.Key).ToHashSet();
        // Tomestones: their shops name them by slot (1, 2, 3…), not by item id, so "paid" misses the current ones
        // (the capped tomestone was absent from `monnaie` and counted 0 in costs).
        var tomestones = data.Sheet<TomestonesItem>().Where(row => row.Item.RowId > 0).Select(row => row.Item.RowId).ToHashSet();
        return currencies = data.Sheet<Item>()
            .Where(item => !item.Name.IsEmpty && item.ItemUICategory.RowId is 63 or 100
                           && (item.RowId == 1 || paid.Contains(item.RowId) || tomestones.Contains(item.RowId)))
            .ToArray();
    }

    /// <summary>The tomestone with a weekly cap (the Tomestones row with a WeeklyLimit), or 0.</summary>
    internal static uint LimitedTomestone(GameCatalog data)
    {
        var capped = data.Sheet<Tomestones>().Where(row => row.WeeklyLimit > 0).Select(row => row.RowId).ToHashSet();
        return data.Sheet<TomestonesItem>().Where(row => row.Item.RowId > 0 && capped.Contains(row.Tomestones.RowId))
            .Select(row => row.Item.RowId).FirstOrDefault();
    }

    /// <summary>Level cap of the owned expansions (50 for A Realm Reborn, +10 per expansion).</summary>
    internal static int MaxLevel(ICharacter character) =>
        character.MaxExpansion >= 0 ? 50 + 10 * character.MaxExpansion : character.JobLevels.Values.DefaultIfEmpty(0).Max();

    private static IReadOnlyList<Activity>? cache;
    private static Lumina.Data.Language cacheLanguage;

    /// <summary>All activities: one per duty roulette, then the fixed list.</summary>
    internal static IReadOnlyList<Activity> All(GameCatalog data)
    {
        // The roulette names come from the game sheets: rebuilt when the answer language changes.
        if (cache is null || cacheLanguage != Loc.GameLanguage)
        {
            cacheLanguage = Loc.GameLanguage;
            cache = [.. Roulettes(data), .. Fixed];
        }
        return cache;
    }

    // ── Duty roulettes ───────────────────────────────────────────────────────

    /// <summary>Which duties belong to each roulette (ContentFinderCondition columns).</summary>
    internal static readonly Dictionary<uint, Func<ContentFinderCondition, bool>> RouletteDuties = new()
    {
        [1] = duty => duty.LevelingRoulette, [2] = duty => duty.HighLevelRoulette, [3] = duty => duty.MSQRoulette,
        [4] = duty => duty.GuildHestRoulette, [5] = duty => duty.ExpertRoulette, [6] = duty => duty.TrialRoulette,
        [7] = duty => duty.DailyFrontlineChallenge, [8] = duty => duty.LevelCapRoulette, [9] = duty => duty.MentorRoulette,
        [15] = duty => duty.AllianceRoulette, [17] = duty => duty.NormalRaidRoulette,
    };

    private const uint MentorRoulette = 9;
    private const uint HighLevelRoulette = 2;

    private static IEnumerable<Activity> Roulettes(GameCatalog data)
    {
        foreach (var row in data.Sheet<ContentRoulette>())
        {
            // Only roulettes with a daily bonus (they have a completion slot); Gold Saucer races are not.
            if (row.Name.IsEmpty || !row.IsInDutyFinder || row.IsGoldSaucer || row.CompletionArrayIndex < 0)
                continue;
            var tomes = row.RewardTomeA + row.RewardTomeB + row.RewardTomeC;
            var value = tomes >= 300 ? 5 : tomes >= 150 ? 4 : tomes >= 80 ? 3 : tomes > 0 ? 2 : 1;
            yield return new Activity($"roulette-{row.RowId}", row.Name.ExtractText(), Daily, ResetKind.Daily, value, tomes >= 300 ? 60 : 25,
                tomes > 0 ? "expérience, gils et mémoquartz du bonus quotidien" : "expérience et gils du bonus quotidien",
                "Outil de mission (Ctrl+U, onglet missions aléatoires).",
                context => RouletteDone(context, row), ["roulette"])
            {
                Requires = context => RouletteUnlock(context, row),
                Goals = tomes > 0 ? ["equipement", "gils", "experience"] : ["experience", "gils"],
                LimitFr = "1 bonus par jour",
                Where = _ => Loc.T("outil de mission, depuis n’importe où"),
            };
        }
    }

    private static Unlock RouletteUnlock(ActivityContext context, ContentRoulette row)
    {
        if (context.Character.MaxExpansion >= 0 && row.RequiredExVersion.RowId > (uint)context.Character.MaxExpansion)
            return new Unlock(false, Loc.T("extension non possédée"));
        var best = context.Character.JobLevels.Values.DefaultIfEmpty(context.Character.CurrentJobLevel).Max();
        if (best < row.RequiredLevel)
            return new Unlock(false, Loc.F("niveau {0} requis (meilleur job : {1})", row.RequiredLevel, best));
        if (row.RowId == MentorRoulette)
            return context.Snapshot.IsMentor switch
            {
                true => new Unlock(true, Loc.T("statut de mentor obtenu")),
                false => new Unlock(false, Loc.T("réservée aux mentors (statut de mentor non obtenu)")),
                null => new Unlock(null, Loc.T("statut de mentor non lu")),
            };
        if (!RouletteDuties.TryGetValue(row.RowId, out var member) || context.Snapshot.Duties.Count == 0)
            return new Unlock(null, Loc.T("missions de la roulette non lues"));
        var duties = context.Data.Sheet<ContentFinderCondition>().Where(duty => !duty.Name.IsEmpty && member(duty)).ToArray();
        var unlocked = duties.Where(duty => context.Snapshot.Duties.TryGetValue(duty.RowId, out var state) && state.Unlocked).ToArray();
        // Expert and level-cap roulettes need every duty they contain; high-level dungeons need two.
        var needed = row.OpenRule.ValueNullable?.HasDutyRequirements == true ? duties.Length : row.RowId == HighLevelRoulette ? 2 : 1;
        if (unlocked.Length >= needed)
            return new Unlock(true, Loc.F("{0}/{1} missions débloquées", unlocked.Length, duties.Length));
        var missing = duties.Except(unlocked).Take(3).Select(duty => duty.UnlockType == 1 && duty.UnlockCriteria.RowId > 0
            ? $"{duty.Name.ExtractText()} ({context.Where.Quest(duty.UnlockCriteria.RowId)})" : duty.Name.ExtractText());
        return new Unlock(false, Loc.F("{0}/{1} missions débloquées, {2} requises — manque : {3}", unlocked.Length, duties.Length, needed, string.Join(" ; ", missing)));
    }

    private static ActivityStatus? RouletteDone(ActivityContext context, ContentRoulette row)
    {
        if (!context.Snapshot.Roulettes.TryGetValue(row.RowId, out var done))
            return null;
        var job = context.Data.Sheet<ClassJob>().GetRowOrDefault(context.Character.CurrentJobId);
        string? eligibility = null;
        if (job is { } current && current.ClassJobCategory.RowId is 32 or 33)
            eligibility = Loc.T("job actuel d’artisan ou de récolteur : passe sur un job de combat");
        else if (context.Character.CurrentJobLevel < row.RequiredLevel)
            eligibility = Loc.F("job actuel niveau {0}, niveau {1} requis : change de job", context.Character.CurrentJobLevel, row.RequiredLevel);
        else if (context.Snapshot.AverageItemLevel is { } ilvl && ilvl < row.ItemLevelRequired)
            eligibility = Loc.F("niveau d’objet moyen {0}, {1} requis", ilvl, row.ItemLevelRequired);
        return (done
            ? new ActivityStatus(ActivityState.Done, Evidence.Detected, Loc.T("bonus quotidien obtenu"))
            : new ActivityStatus(ActivityState.ToDo, Evidence.Detected, eligibility is null ? Loc.T("bonus quotidien disponible") : Loc.F("bonus disponible — {0}", eligibility)))
            with { Eligibility = eligibility ?? Loc.T("job actuel éligible"), Reward = done ? Loc.T("bonus du jour déjà obtenu") : Loc.T("bonus du jour disponible") };
    }

    // ── Fixed activities ─────────────────────────────────────────────────────

    private static readonly Activity[] Fixed =
    [
        // Daily
        new("tribus", "Quêtes des peuples alliés", Daily, ResetKind.Daily, 3, 30,
            "réputation (montures, mobilier), monnaies de peuple, gils",
            "12 quêtes par jour au total, chez les peuples alliés débloqués.",
            Tribes, ["peuples allies", "tribales", "beast tribes"])
        {
            Goals = ["montures", "completion", "experience"], LimitFr = "12 quêtes par jour, tous peuples confondus",
            Requires = context => context.Data.Sheet<BeastTribe>().Any(tribe => context.Character.Reputation(tribe.RowId)?.Rank > 0)
                ? new Unlock(true, Loc.T("au moins un peuple allié débloqué"))
                : context.Character.Reputation(1) is null ? null : new Unlock(false, Loc.T("aucun peuple allié débloqué (quêtes d’introduction dans chaque zone)")),
        },
        new("chasse", "Contrats de chasse quotidiens", Daily, ResetKind.Daily, 3, 25,
            "sceaux alliés, centurio ou insignes de chasse, expérience",
            "Contrats auprès des responsables de chasse de chaque extension, puis `ffxiv-guide chasse`.",
            context => Bills(context, elite: false), ["contrats", "hunt"],
            "aucun contrat quotidien en main : déjà rendu ou pas encore pris (le jeu ne dit pas lequel)")
        {
            Goals = ["gils", "equipement", "experience"], LimitFr = "1 contrat par niveau et par extension, chaque jour",
            Requires = context => HuntUnlock(context, elite: false),
        },
        new("mini-cactpot", "Mini Cactpot", Daily, ResetKind.Daily, 2, 3,
            "PGS (jusqu’à 10 000 par ticket)",
            "Guichet du Cactpot au Gold Saucer. Note chaque ticket avec `activite mini-cactpot +1`.",
            Aliases: ["cactpot", "mini cactpot"], UnreadFr: "tickets non lisibles en jeu : `activite mini-cactpot +1` après chaque ticket")
        {
            Goals = ["pgs"], LimitFr = "3 tickets par jour", MaxCount = 3,
            Requires = context => context.Quest(GoldSaucerQuest, "Gold Saucer"),
        },
        new("approvisionnement", "Approvisionnement de la Grande Compagnie", Daily, ResetKind.GrandCompany, 3, 15,
            "expérience d’artisan et de récolteur, sceaux de compagnie",
            "Missions d’approvisionnement et de ravitaillement au bureau du personnel de ta compagnie.",
            UnreadFr: "non lisible en jeu : `activite approvisionnement fait` une fois les remises faites")
        {
            Goals = ["experience", "gils"], LimitFr = "1 remise par objet demandé et par jour (remise à zéro de la Grande Compagnie)",
            Requires = context => context.Character.GrandCompanyId switch
            {
                0 => new Unlock(false, Loc.T("aucune Grande Compagnie rejointe")),
                null => null,
                _ => new Unlock(true, Loc.T("Grande Compagnie rejointe")),
            },
        },
        new("carte-recolte", "Carte au trésor à récolter", Daily, ResetKind.None, 3, 15,
            "une vieille carte (à ouvrir ou à revendre)",
            "Une carte au plus toutes les 18 h en récolte (points de niveau 40 ou plus). Les cartes achetées n’ont pas de délai.",
            MapGathering, ["carte", "tresor", "map", "carte au tresor"])
        {
            Goals = ["gils"], LimitFr = "1 carte récoltée toutes les 18 h (délai partagé entre récolteurs)",
            Requires = context => context.BestLevel(Gatherers) >= 40
                ? new Unlock(true, Loc.F("récolteur niveau {0}", context.BestLevel(Gatherers)))
                : new Unlock(false, Loc.F("un récolteur (mineur, botaniste ou pêcheur) niveau 40 est requis — meilleur : {0}", context.BestLevel(Gatherers))),
        },
        new("servants", "Servants (tâches et ventes)", Daily, ResetKind.None, 4, 5,
            "gils, matériaux, objets rares des tâches",
            "Sonnette d’appel : relance les tâches terminées et vérifie les ventes.",
            Retainers, ["servant", "retainers", "taches"],
            "liste des servants pas encore chargée par le jeu : passe à une sonnette d’appel")
        { Goals = ["gils"], LimitFr = "tâches de 1 h ou 18 h" },
        new("mandats", "Mandats", Daily, ResetKind.None, 1, 20,
            "expérience (surtout artisans et récolteurs), gils",
            "Bureau des mandats de chaque zone.",
            context => context.Snapshot.LeveAllowances is not { } left ? null
                : left == 0 ? new(ActivityState.Waiting, Evidence.Detected, Loc.T("aucun mandat disponible"))
                : new ActivityStatus(ActivityState.ToDo, Evidence.Detected, left >= 90
                    ? Loc.F("{0} mandat(s) disponible(s) — presque au maximum (100)", left) : Loc.F("{0} mandat(s) disponible(s)", left))
                    with { Counter = (left, 100) },
            ["leves"])
        { Goals = ["experience", "gils"], LimitFr = "+3 mandats toutes les 12 h, 100 au maximum" },
        new("escadron-entrainement", "Entraînements de l’escadron", Daily, ResetKind.GrandCompany, 1, 3,
            "expérience d’escadron",
            "Tableau d’entraînement de la caserne ; impossible pendant une mission.",
            Aliases: ["entrainement"], UnreadFr: "non lisible en jeu : `activite escadron-entrainement +1` par entraînement")
        {
            Goals = ["completion"], LimitFr = "3 entraînements par jour (remise à zéro de la Grande Compagnie)", MaxCount = 3,
            Requires = SquadronUnlock,
        },

        // Weekly
        new("carnet-khloe", "Carnet de vignettes de Khloé", Weekly, ResetKind.Weekly, 5, 120,
            "expérience, objets au choix, PGS",
            "Prends le carnet auprès de Khloé à Idyllée, complète 9 vignettes et rends-le avant son expiration.",
            WondrousTails, ["khloe", "vignettes", "wondrous tails"],
            "pas de carnet en main : rendu cette semaine ou pas encore pris (non lisible) — `activite carnet-khloe fait` une fois rendu")
        {
            Goals = ["experience", "pgs", "montures", "completion"], LimitFr = "un nouveau carnet chaque mardi ; un carnet se garde deux semaines",
            Requires = context => KhloeUnlock(context),
            Where = context => context.Where.Npc("Khloe Aliapoh"),
        },
        new("livraisons", "Livraisons spéciales", Weekly, ResetKind.Weekly, 4, 30,
            "gils, expérience, assignats d’artisan et de récolteur",
            "Clients de livraisons spéciales débloqués, chacun par sa quête.",
            Deliveries, ["custom deliveries", "livraisons speciales"])
        {
            Goals = ["gils", "experience"], LimitFr = "12 livraisons par semaine au total, 6 par client",
            Requires = DeliveriesUnlock,
        },
        new("memoquartz", "Mémoquartz plafonnés", Weekly, ResetKind.Weekly, 5, 120,
            "équipement de la saison",
            "Missions aléatoires et contenus de fin de jeu jusqu’au plafond hebdomadaire.",
            Tomestones, ["tomestones", "cap"])
        { Goals = ["equipement"], LimitFr = "plafond hebdomadaire du mémoquartz courant" },
        new("chasse-elite", "Contrats de chasse d’élite", Weekly, ResetKind.Weekly, 3, 20,
            "sceaux alliés, centurio ou insignes de chasse",
            "Un contrat d’élite (rang B) par semaine et par extension.",
            context => Bills(context, elite: true), ["elite", "chasse elite"],
            "aucun contrat d’élite en main : déjà rendu ou pas encore pris (non lisible)")
        {
            Goals = ["gils", "equipement"], LimitFr = "1 contrat d’élite par extension et par semaine",
            Requires = context => HuntUnlock(context, elite: true),
        },
        new("revue-de-mode", "Revue de mode", Weekly, ResetKind.FashionReport, 3, 10,
            "60 000 PGS (80 points ou plus)",
            "Masque de la Rosée au Gold Saucer, du vendredi à la remise à zéro du mardi. Non lisible : note-la à la main.",
            context => ResetClock.Period(ResetKind.FashionReport, context.Now) is { IsOpen: false } period
                ? new(ActivityState.Waiting, Evidence.Computed, Loc.F("ouvre {0}", ResetClock.Format(period.End.AddDays(-4), context.Now, context.Zone))) : null,
            ["fashion report", "revue"])
        {
            Goals = ["pgs"], LimitFr = "1 jugement noté par semaine",
            Requires = context => context.Quest(FashionReportQuest, "revue de mode"),
        },
        new("jumbo-cactpot", "Jumbo Cactpot", Weekly, ResetKind.JumboCactpot, 2, 3,
            "PGS (gros lot cumulatif)",
            "Guichet du Jumbo Cactpot au Gold Saucer, tirage le samedi soir. Note chaque billet avec `activite jumbo-cactpot +1`.",
            Aliases: ["jumbo"], UnreadFr: "billets non lisibles en jeu : `activite jumbo-cactpot +1` après chaque billet")
        {
            Goals = ["pgs"], LimitFr = "3 billets par semaine", MaxCount = 3,
            Requires = context => context.Quest(GoldSaucerQuest, "Gold Saucer"),
        },
        new("raids", "Butin des raids de la saison", Weekly, ResetKind.Weekly, 4, 60,
            "équipement et jetons de la saison",
            "Un butin par semaine et par étage. Le verrouillage n’est pas lisible : note chaque étage avec `activite raids +1`.",
            Aliases: ["raid", "lockout"], UnreadFr: "verrouillage du butin non lisible : `activite raids +1` par étage terminé")
        { Goals = ["equipement"], LimitFr = "1 butin par étage et par semaine", MaxCount = 4 },
        new("journal-defis", "Journal des défis", Weekly, ResetKind.Weekly, 2, 0,
            "expérience, gils, PGS",
            "Se remplit en jouant (menu Journal des défis).",
            ChallengeLog, ["defis", "challenge log"])
        { Goals = ["experience", "gils", "pgs"], LimitFr = "défis remis à zéro chaque mardi" },
        new("jcj", "JcJ hebdomadaire (Front)", Weekly, ResetKind.Weekly, 2, 20,
            "expérience de série JcJ, marques de loup",
            "Le défi quotidien de Front est suivi avec les missions aléatoires ; ici, les parties de Front de la semaine.",
            context => context.Snapshot.FrontlineWeeklyMatches is not { } matches ? null
                : matches == 0 ? new(ActivityState.ToDo, Evidence.Detected, Loc.T("aucune partie de Front cette semaine"))
                : new(ActivityState.InProgress, Evidence.Detected, Loc.F("{0} partie(s) de Front cette semaine", matches)),
            ["pvp", "front", "frontline"])
        { Goals = ["montures", "completion"], LimitFr = "aucune limite ; récompenses de série JcJ" },
        new("escadron-prioritaire", "Mission prioritaire de l’escadron", Weekly, ResetKind.Weekly, 2, 5,
            "manuels d’escadron, sceaux de compagnie",
            "Bureau de l’escadron de ta Grande Compagnie. Une seule mission prioritaire par semaine ; une mission dure 18 h.",
            Aliases: ["squadron", "escadron", "prioritaire"], UnreadFr: "non lisible en jeu : `activite escadron-prioritaire fait`")
        {
            Goals = ["experience", "gils"], LimitFr = "1 mission prioritaire par semaine",
            Requires = SquadronUnlock,
        },
        new("carnaval-masque", "Carnaval masqué (mage bleu)", Weekly, ResetKind.Weekly, 2, 30,
            "marques d’Allagan, montures et équipement de mage bleu",
            "Trois défis ciblés par semaine au Carnaval masqué d’Ul’dah. Non lisibles : note-les avec `activite carnaval-masque +1`.",
            Aliases: ["mage bleu", "carnaval"], UnreadFr: "défis hebdomadaires non lisibles : `activite carnaval-masque +1`")
        {
            Goals = ["completion", "montures"], LimitFr = "3 défis ciblés par semaine", MaxCount = 3,
            Requires = context => context.Character.ClassJobUnlocked(BlueMage) switch
            {
                true => new Unlock(true, Loc.T("mage bleu débloqué")),
                false => new Unlock(false, Loc.T("mage bleu non débloqué (quête de départ à Ul’dah, un autre job niveau 50 requis)")),
                null => null,
            },
        },
        new("defi-irreel", "Défi irréel", Weekly, ResetKind.Weekly, 2, 20,
            "feuilles de faux-semblant (montures, mobilier)",
            "Défi irréel de la période, dans l’outil de mission.",
            Aliases: ["irreel", "unreal", "faux"], UnreadFr: "victoires non lisibles : `activite defi-irreel +1`")
        {
            Goals = ["montures", "completion"], LimitFr = "récompense limitée à quelques victoires par semaine", MaxCount = 2,
            Requires = UnrealUnlock,
        },

        // Repeatable: no daily cap
        new("role-recherche", "Rôle recherché", Repeatable, ResetKind.None, 2, 25,
            "bonus de gils et d’expérience, parfois une monture ou un mini-familier",
            "Bonus à chaque mission aléatoire terminée dans le rôle en manque (icône dans l’outil de mission). Pas de limite quotidienne.",
            _ => new(ActivityState.Repeatable, Evidence.Computed, Loc.T("répétable sans limite ; le rôle en manque s’affiche dans l’outil de mission")),
            ["role recherche", "adventurer in need"])
        { Goals = ["gils", "montures", "experience"], LimitFr = "aucune limite" },
        new("cartes-possedees", "Cartes au trésor en main", Repeatable, ResetKind.None, 3, 15,
            "gils, matériaux, accès aux donjons de trésor",
            "Déchiffre une carte (une seule déchiffrée à la fois), puis cherche le trésor. Pas de délai pour ouvrir.",
            MapsHeld, ["cartes", "decoder"])
        { Goals = ["gils"], LimitFr = "une carte déchiffrée à la fois" },
        new("gate", "GATE du Gold Saucer", Repeatable, ResetKind.None, 2, 10,
            "PGS",
            "Un GATE commence toutes les 20 minutes au Gold Saucer.",
            NextGate, ["gate", "gates"])
        {
            Goals = ["pgs"], LimitFr = "aucune limite",
            Requires = context => context.Quest(GoldSaucerQuest, "Gold Saucer"),
        },
        new("alea", "ALÉA et gemmes bicolores", Repeatable, ResetKind.None, 3, 30,
            "gemmes bicolores (matériaux revendables), rang de zone, expérience",
            "ALÉA des zones de chaque extension ; les gemmes s’échangent auprès des marchands de gemmes.",
            context => context.Snapshot.Currencies.TryGetValue(26807, out var gems)
                ? new ActivityStatus(ActivityState.Repeatable, Evidence.Detected,
                    gems >= 1350 ? Loc.F("{0}/1 500 gemmes bicolores — presque au plafond, à dépenser", gems) : Loc.F("{0}/1 500 gemmes bicolores", gems)) with { Counter = (gems, 1500) }
                : null,
            ["fate", "gemmes", "aleas"])
        { Goals = ["gils", "experience", "montures"], LimitFr = "1 500 gemmes au maximum" },
        new("triple-triade", "Triple Triade", Repeatable, ResetKind.None, 1, 20,
            "cartes, PGS, montures et mini-familiers",
            "Parties contre les PNJ et tournois au Gold Saucer.",
            context => context.Snapshot.Collections.TryGetValue("Cartes de Triple Triade", out var cards)
                ? new ActivityStatus(ActivityState.Repeatable, Evidence.Detected, Loc.F("{0}/{1} cartes", cards.Owned, cards.Total)) with { Counter = (cards.Owned, cards.Total) }
                : null,
            ["cartes", "triade"])
        {
            Goals = ["pgs", "completion", "montures"], LimitFr = "aucune limite",
            Requires = context => context.Quest(TripleTriadQuest, "Triple Triade"),
        },
    ];

    // ── Detectors and unlock checks ──────────────────────────────────────────

    private static ActivityStatus? Tribes(ActivityContext context)
    {
        if (context.Snapshot.TribeAllowances is not { } left)
            return null;
        var below = context.Data.Sheet<BeastTribe>()
            .Where(tribe => context.Character.Reputation(tribe.RowId) is { Rank: > 0 } reputation && reputation.Rank < tribe.MaxRank)
            .Select(tribe => $"{tribe.Name.ExtractText()} {context.Character.Reputation(tribe.RowId)!.Value.Rank}/{tribe.MaxRank}").ToArray();
        var progress = left == 0 ? Loc.T("les 12 quêtes du jour sont prises") : Loc.F("{0} quête(s) encore possible(s) aujourd’hui", left);
        return new ActivityStatus(left == 0 ? ActivityState.Done : ActivityState.ToDo, Evidence.Detected,
            below.Length == 0 ? progress : Loc.F("{0} · rangs à monter : {1}{2}", progress, string.Join(", ", below.Take(5)), below.Length > 5 ? "…" : ""))
            with { Counter = (12 - left, 12) };
    }

    private static Unlock? HuntUnlock(ActivityContext context, bool elite)
    {
        var types = context.Data.Sheet<MobHuntOrderType>().Where(row => (row.Type == 2) == elite && row.Quest.RowId > 0).ToArray();
        var open = types.Where(row => context.Character.Completed(row.Quest.RowId)).ToArray();
        if (open.Length > 0)
            return new Unlock(true, Loc.F("{0}/{1} contrats d’extension débloqués (+ A Realm Reborn selon ton rang de compagnie)", open.Length, types.Length));
        if (types.Length == 0)
            return null;
        // A Realm Reborn bills depend on the Grand Company rank, which has no quest flag.
        return context.Character.GrandCompanyId == 0
            ? new Unlock(false, Loc.F("aucune Grande Compagnie rejointe ; contrats d’extension : {0}", context.Where.Quest(types[0].Quest.RowId)))
            : new Unlock(null, Loc.F("contrats d’A Realm Reborn selon ton rang de compagnie ; extensions : {0}", context.Where.Quest(types[0].Quest.RowId)));
    }

    private static ActivityStatus? Bills(ActivityContext context, bool elite)
    {
        var types = context.Data.Sheet<MobHuntOrderType>();
        var held = context.Character.HuntBills.Where(bill => (types.GetRowOrDefault(bill.OrderType)?.Type == 2) == elite).ToArray();
        if (held.Length == 0)
            return null;
        var orders = context.Data.Subrows<MobHuntOrder>().ToLookup(row => row.RowId);
        var finished = held.Count(bill => orders[bill.OrderRow]
            .Select((target, index) => index < bill.Kills.Length && bill.Kills[index] >= target.NeededKills).All(done => done));
        var names = held.Select(bill => context.Data.Sheet<EventItem>().GetRowOrDefault(types.GetRowOrDefault(bill.OrderType)?.EventItem.RowId ?? 0)?.Name.ExtractText())
            .Where(name => !string.IsNullOrWhiteSpace(name)).Distinct().ToArray();
        var status = finished == held.Length
            ? new ActivityStatus(ActivityState.ToDo, Evidence.Detected, Loc.F("{0} contrat(s) terminé(s) : à rendre", held.Length))
            : new ActivityStatus(ActivityState.InProgress, Evidence.Detected, Loc.F("{0} contrat(s) en cours sur {1}", held.Length - finished, held.Length));
        return status with { Progress = names.Length == 0 ? status.Progress : $"{status.Progress} ({string.Join(", ", names)})", Counter = (finished, held.Length) };
    }

    private static ActivityStatus? MapGathering(ActivityContext context)
    {
        if (!context.Snapshot.MapTimerRead)
            return null;
        return context.Snapshot.NextMapAllowance is { } next && next > context.Now
            ? new ActivityStatus(ActivityState.Waiting, Evidence.Detected, Loc.F("prochaine carte récoltable {0}", ResetClock.Format(next, context.Now, context.Zone)))
            : new ActivityStatus(ActivityState.ToDo, Evidence.Detected, Loc.T("aucun délai en cours : une carte peut tomber en récolte"));
    }

    private static ActivityStatus? MapsHeld(ActivityContext context)
    {
        var ranks = context.Data.Sheet<TreasureHuntRank>().Where(row => row.ItemName.RowId > 0).ToArray();
        var items = context.Data.Sheet<Item>();
        var maps = ranks.Select(row => row.ItemName.RowId).Distinct()
            .Select(id => (Name: items.GetRowOrDefault(id)?.Name.ExtractText() ?? $"#{id}", Count: context.Character.InventoryCount(id)))
            .Where(entry => entry.Count > 0).ToArray();
        var deciphered = ranks.Select(row => row.KeyItemName.RowId).Distinct().Sum(id => context.Character.InventoryCount(id));
        if (maps.Length == 0 && deciphered == 0)
            return new ActivityStatus(ActivityState.Waiting, Evidence.Detected, Loc.T("aucune carte dans les sacs"));
        var text = string.Join(", ", maps.Select(entry => $"{entry.Name} ×{entry.Count}"));
        var first = deciphered > 0 ? Loc.T("1 carte déchiffrée à ouvrir") : Loc.T("aucune carte déchiffrée");
        return new ActivityStatus(ActivityState.ToDo, Evidence.Detected, maps.Length > 0 ? Loc.F("{0} · à déchiffrer : {1}", first, text) : first);
    }

    private static ActivityStatus? NextGate(ActivityContext context)
    {
        var now = context.Now.ToUniversalTime();
        var next = new DateTimeOffset(now.Year, now.Month, now.Day, now.Hour, now.Minute / 20 * 20, 0, TimeSpan.Zero).AddMinutes(20);
        return new ActivityStatus(ActivityState.Repeatable, Evidence.Computed, Loc.F("prochain GATE {0}", ResetClock.Format(next, context.Now, context.Zone)));
    }

    private static ActivityStatus? Retainers(ActivityContext context)
    {
        if (context.Snapshot.Retainers is not { } retainers)
            return null;
        if (retainers.Count == 0)
            return new ActivityStatus(ActivityState.Locked, Evidence.Detected, Loc.T("aucun servant"));
        var back = retainers.Count(retainer => retainer.VentureId > 0 && retainer.VentureDone <= context.Now);
        var idle = retainers.Count(retainer => retainer.VentureId == 0);
        var expiring = retainers.Count(retainer => retainer.MarketItems > 0 && retainer.MarketExpires < context.Now.AddHours(24));
        var notes = new List<string>();
        if (back > 0) notes.Add(Loc.F("{0} tâche(s) terminée(s)", back));
        if (idle > 0) notes.Add(Loc.F("{0} servant(s) sans tâche", idle));
        if (expiring > 0) notes.Add(Loc.F("{0} vente(s) expirent sous 24 h", expiring));
        if (notes.Count > 0)
            return new ActivityStatus(ActivityState.ToDo, Evidence.Detected, string.Join(" · ", notes)) with { Counter = (retainers.Count - back - idle, retainers.Count) };
        var next = retainers.Where(retainer => retainer.VentureDone is not null).Min(retainer => retainer.VentureDone);
        return new ActivityStatus(ActivityState.Waiting, Evidence.Detected,
            next is { } when ? Loc.F("prochain retour {0}", ResetClock.Format(when, context.Now, context.Zone)) : Loc.T("toutes les tâches tournent"));
    }

    private static Unlock? KhloeUnlock(ActivityContext context)
    {
        if (context.Snapshot.HasWondrousTails is true)
            return new Unlock(true, Loc.T("carnet en main"));
        var entry = context.Data.Sheet<ContentsNote>().FirstOrDefault(row => QuestGraph.Normalize(row.Name.ExtractText()).Contains("khloe", StringComparison.Ordinal));
        return entry.RowId > 0 && entry.ReqUnlock.RowId > 0 ? context.Quest(entry.ReqUnlock.RowId, "carnet de Khloé") : null;
    }

    private static ActivityStatus? WondrousTails(ActivityContext context)
    {
        var snapshot = context.Snapshot;
        var renewal = ResetClock.Period(ResetKind.Weekly, context.Now)!.Value.End;
        var nextJournal = Loc.F("nouveau carnet : {0}", ResetClock.Format(renewal, context.Now, context.Zone));
        if (snapshot.HasWondrousTails is not true)
            return null;
        var stickers = snapshot.WondrousTailsStickers ?? 0;
        if (snapshot.WondrousTailsExpires is { } expired && expired <= context.Now)
            return new ActivityStatus(ActivityState.ToDo, Evidence.Detected,
                Loc.F("carnet expiré le {0} : échange-le contre un nouveau auprès de Khloé", ResetClock.Local(expired, context.Zone))) with { Reward = nextJournal, Counter = (stickers, 9) };
        var expiry = snapshot.WondrousTailsExpires is { } until ? Loc.F(" · à rendre avant {0}", ResetClock.Format(until, context.Now, context.Zone)) : "";
        return (stickers >= 9
            ? new ActivityStatus(ActivityState.ToDo, Evidence.Detected, Loc.F("9 vignettes : rends le carnet à Khloé{0}", expiry))
            : new ActivityStatus(ActivityState.InProgress, Evidence.Detected,
                Loc.F("{0}/9 vignettes · {1} seconde(s) chance(s){2}", stickers, snapshot.WondrousTailsSecondChances ?? 0, expiry)))
            with { Reward = nextJournal, Counter = (stickers, 9) };
    }

    private static Unlock? DeliveriesUnlock(ActivityContext context)
    {
        var clients = context.Data.Sheet<SatisfactionNpc>().Where(row => row.Npc.RowId > 0 && row.QuestRequired.RowId > 0).ToArray();
        var open = clients.Where(row => context.Character.Completed(row.QuestRequired.RowId)).ToArray();
        if (open.Length > 0)
            return new Unlock(true, Loc.F("{0}/{1} clients débloqués", open.Length, clients.Length));
        return clients.Length == 0 ? null : new Unlock(false, Loc.F("aucun client débloqué — premier client : {0}", context.Where.Quest(clients[0].QuestRequired.RowId)));
    }

    private static ActivityStatus? Deliveries(ActivityContext context)
    {
        if (context.Snapshot.CustomDeliveryAllowances is not { } left)
            return null;
        var names = context.Data.Sheet<SatisfactionNpc>()
            .Where(row => row.QuestRequired.RowId > 0 && context.Character.Completed(row.QuestRequired.RowId))
            .Select(row => context.Data.Sheet<ENpcResident>().GetRowOrDefault(row.Npc.RowId)?.Singular.ExtractText())
            .Where(name => !string.IsNullOrWhiteSpace(name)).ToArray();
        var clients = names.Length == 0 ? "" : Loc.F(" · clients : {0}", string.Join(", ", names));
        return (left == 0
            ? new ActivityStatus(ActivityState.Done, Evidence.Detected, Loc.F("les 12 livraisons de la semaine sont faites{0}", clients))
            : new ActivityStatus(ActivityState.ToDo, Evidence.Detected, Loc.F("{0} livraison(s) restante(s) cette semaine{1}", left, clients)))
            with { Counter = (12 - left, 12) };
    }

    private static ActivityStatus? Tomestones(ActivityContext context)
    {
        if (context.Snapshot.WeeklyTomestones is not { } count || context.Snapshot.WeeklyTomestoneLimit is not { } limit || limit <= 0)
            return null;
        var name = context.Snapshot.LimitedTomestoneItem is { } item ? context.Data.Sheet<Item>().GetRowOrDefault(item)?.Name.ExtractText() : null;
        var label = $"{count}/{limit}{(name is null ? "" : $" {name}")}";
        return (count >= limit
            ? new ActivityStatus(ActivityState.Done, Evidence.Detected, Loc.F("plafond atteint ({0})", label))
            : new ActivityStatus(ActivityState.InProgress, Evidence.Detected, Loc.F("{0} cette semaine", label))) with { Counter = (count, limit) };
    }

    private static ActivityStatus? ChallengeLog(ActivityContext context)
    {
        if (context.Snapshot.ChallengeLogDone is not { } done)
            return context.Snapshot.NextChallengeLogReset is { } reset
                ? new ActivityStatus(ActivityState.InProgress, Evidence.Computed, Loc.F("nouvelle semaine {0}", ResetClock.Format(reset, context.Now, context.Zone)))
                : null;
        var entries = context.Data.Sheet<ContentsNote>().Where(row => !row.Name.IsEmpty
            && (row.ReqUnlock.RowId == 0 || context.Character.Completed(row.ReqUnlock.RowId))).ToArray();
        var count = entries.Count(row => done.Contains(row.RowId));
        return new ActivityStatus(count >= entries.Length ? ActivityState.Done : ActivityState.InProgress, Evidence.Detected,
            Loc.F("{0}/{1} défis validés cette semaine", count, entries.Length)) with { Counter = (count, entries.Length) };
    }

    private static Unlock? SquadronUnlock(ActivityContext context) => context.Snapshot.SquadronMembers switch
    {
        > 0 and var members => new Unlock(true, Loc.F("escadron formé ({0} membre(s))", members)),
        0 => new Unlock(false, context.Character.GrandCompanyId == 0
            ? Loc.T("aucune Grande Compagnie rejointe")
            : Loc.T("escadron non formé : quête de la caserne de ta Grande Compagnie (grade de compagnie requis)")),
        _ => null,
    };

    private static Unlock? UnrealUnlock(ActivityContext context)
    {
        var unreal = context.Data.Sheet<ContentFinderCondition>()
            .Where(duty => duty.ContentType.RowId == 4 && duty.Name.ExtractText().Contains("irréel", StringComparison.Ordinal))
            .ToArray();
        if (unreal.Length == 0 || context.Snapshot.Duties.Count == 0)
            return null;
        var open = unreal.Where(duty => context.Snapshot.Duties.TryGetValue(duty.RowId, out var state) && state.Unlocked).ToArray();
        return open.Length > 0
            ? new Unlock(true, Loc.F("{0} débloqué", string.Join(", ", open.Select(duty => duty.Name.ExtractText()))))
            : new Unlock(false, Loc.F("{0} non débloqué (niveau {1}, niveau d’objet {2})", unreal[0].Name.ExtractText(), unreal[0].ClassJobLevelRequired, unreal[0].ItemLevelRequired));
    }
}
