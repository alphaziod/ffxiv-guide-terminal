// The recurring activities the tracker knows, with how to tell whether each one is done.
//
// Reliability is explicit: a status is "détecté" (read from the game), "calculé" (derived from a
// timer or a reset), "confirmé à la main" (marked by the player) or "non lisible". An activity is
// never reported as done without one of the first three.

using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

internal enum ActivityState { Done, ToDo, InProgress, Waiting, Locked, Unknown }

internal enum Evidence { Detected, Computed, Manual, Unavailable }

internal sealed record ActivityStatus(ActivityState State, Evidence Evidence, string Progress);

/// <summary>Everything a detector may look at, for one request.</summary>
internal sealed record ActivityContext(GameCatalog Data, ICharacter Character, ActivitySnapshot Snapshot, DateTimeOffset Now, TimeZoneInfo Zone);

/// <summary>One activity of the dashboard.</summary>
/// <param name="Key">Short id used by `activite` (lowercase, no accents).</param>
/// <param name="Category">quotidien, hebdo or farm.</param>
/// <param name="Value">Interest from 1 to 5, used to rank `priorites`.</param>
/// <param name="Minutes">Rough time needed.</param>
/// <param name="Detect">Reads the game; returns null when the game gives nothing usable.</param>
/// <param name="Unread">What to tell the player when <paramref name="Detect"/> has nothing.</param>
internal sealed record Activity(string Key, string Name, string Category, ResetKind Reset, int Value, int Minutes,
    string Gain, string HowTo, Func<ActivityContext, ActivityStatus?>? Detect = null, string[]? Aliases = null, string? Unread = null);

internal static class ActivityCatalog
{
    internal const string Daily = "quotidien";
    internal const string Weekly = "hebdo";
    internal const string Farm = "farm";

    internal static string Label(ActivityState state) => state switch
    {
        ActivityState.Done => "fait",
        ActivityState.ToDo => "à faire",
        ActivityState.InProgress => "en cours",
        ActivityState.Waiting => "en attente",
        ActivityState.Locked => "pas encore disponible",
        _ => "à vérifier",
    };

    internal static string Label(Evidence evidence) => evidence switch
    {
        Evidence.Detected => "détecté",
        Evidence.Computed => "calculé",
        Evidence.Manual => "confirmé à la main",
        _ => "non lisible",
    };

    /// <summary>All activities: one per duty roulette, then the fixed list.</summary>
    internal static IReadOnlyList<Activity> All(GameCatalog data) => [.. Roulettes(data), .. Fixed];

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
                "Outil de mission (Ctrl+U puis onglet missions aléatoires).",
                context => Roulette(context, row), ["roulette"]);
        }
    }

    private static ActivityStatus? Roulette(ActivityContext context, ContentRoulette row)
    {
        var cap = MaxLevel(context.Character);
        var best = context.Character.JobLevels.Values.DefaultIfEmpty(context.Character.CurrentJobLevel).Max();
        if ((context.Character.MaxExpansion >= 0 && row.RequiredExVersion.RowId > (uint)context.Character.MaxExpansion) || best < row.RequiredLevel)
            return new ActivityStatus(ActivityState.Locked, Evidence.Computed, $"niveau {row.RequiredLevel} requis (meilleur job : {best}, maximum du compte : {cap})");
        if (!context.Snapshot.Roulettes.TryGetValue(row.RowId, out var done))
            return null;
        return done
            ? new ActivityStatus(ActivityState.Done, Evidence.Detected, "bonus quotidien obtenu")
            : new ActivityStatus(ActivityState.ToDo, Evidence.Detected, "bonus quotidien disponible");
    }

    /// <summary>Level cap of the owned expansions (50 for A Realm Reborn, +10 per expansion).</summary>
    internal static int MaxLevel(ICharacter character) =>
        character.MaxExpansion >= 0 ? 50 + 10 * character.MaxExpansion : character.JobLevels.Values.DefaultIfEmpty(0).Max();

    private static readonly Activity[] Fixed =
    [
        // ── Daily ────────────────────────────────────────────────────────────
        new("tribus", "Quêtes des peuples alliés", Daily, ResetKind.Daily, 3, 30,
            "réputation (montures, mobilier), matériaux, gils",
            "12 quêtes par jour au total, chez les peuples alliés débloqués.",
            context => context.Snapshot.TribeAllowances is not { } left ? null
                : left == 0 ? new(ActivityState.Done, Evidence.Detected, "les 12 quêtes du jour sont prises")
                : new(ActivityState.ToDo, Evidence.Detected, $"{left} quête(s) encore possible(s) aujourd’hui"),
            ["peuples allies", "tribales", "beast tribes"]),
        new("chasse", "Contrats de chasse quotidiens", Daily, ResetKind.Daily, 3, 25,
            "sceaux alliés, centurio ou noix, expérience",
            "Prends les contrats auprès des responsables de chasse des cités, puis `ffxiv-guide chasse`.",
            context => Bills(context, elite: false), ["contrats", "hunt"],
            "aucun contrat en main : déjà rendu ou pas encore pris"),
        new("mini-cactpot", "Mini Cactpot", Daily, ResetKind.Daily, 2, 3,
            "PGS (jusqu’à 10 000 par ticket)",
            "3 tickets par jour au Gold Saucer (guichet du Cactpot). Le jeu ne laisse pas lire les tickets : note-le avec `activite mini-cactpot fait`.",
            Aliases: ["cactpot", "mini cactpot"]),
        new("role-recherche", "Rôle recherché", Daily, ResetKind.Daily, 2, 25,
            "bonus de gils, d’expérience et parfois une monture ou un mini-familier",
            "Dans l’outil de mission, les rôles en manque affichent un bonus. Non lisible : note-le à la main.",
            Aliases: ["role recherche", "adventurer in need"]),
        new("approvisionnement", "Approvisionnement de la Grande Compagnie", Daily, ResetKind.GrandCompany, 3, 15,
            "expérience d’artisan et de récolteur, sceaux de compagnie",
            "Missions d’approvisionnement et de ravitaillement au bureau du personnel de ta compagnie (remise à zéro à part, en soirée).",
            context => context.Character.GrandCompanyId == 0
                ? new(ActivityState.Locked, Evidence.Detected, "aucune Grande Compagnie rejointe") : null,
            ["gc", "grande compagnie", "ravitaillement"]),
        new("carte-tresor", "Carte au trésor", Daily, ResetKind.None, 3, 15,
            "gils, matériaux, accès aux donjons de trésor",
            "Récolte ou déchiffre une carte (une toutes les 18 h), puis ouvre-la en groupe ou seul.",
            context => context.Snapshot.NextMapAllowance is not { } next ? null
                : next <= context.Now ? new(ActivityState.ToDo, Evidence.Detected, "une carte peut être récoltée ou déchiffrée")
                : new(ActivityState.Waiting, Evidence.Detected, $"prochaine carte {ResetClock.Format(next, context.Now, context.Zone)}"),
            ["carte", "tresor", "map"]),
        new("servants", "Servants (tâches et ventes)", Daily, ResetKind.None, 4, 5,
            "gils, matériaux, objets rares des tâches",
            "Sonnette d’appel : relance les tâches terminées et vérifie les ventes.",
            Retainers, ["servant", "retainers", "taches"],
            "liste des servants pas encore chargée par le jeu : passe à une sonnette d’appel"),
        new("mandats", "Mandats", Daily, ResetKind.None, 1, 20,
            "expérience (surtout artisans et récolteurs), gils",
            "+3 mandats toutes les 12 h (maximum 100). Bureau des mandats de chaque zone.",
            context => context.Snapshot.LeveAllowances is not { } left ? null
                : left == 0 ? new(ActivityState.Waiting, Evidence.Detected, "aucun mandat disponible")
                : new(ActivityState.ToDo, Evidence.Detected, $"{left} mandat(s) disponible(s){(left >= 90 ? " — presque au maximum" : "")}"),
            ["leves"]),

        // ── Weekly ───────────────────────────────────────────────────────────
        new("carnet-khloe", "Carnet de vignettes de Khloé", Weekly, ResetKind.Weekly, 5, 120,
            "expérience, objets au choix, PGS",
            "Prends le carnet auprès de Khloé (Idyllée), complète 9 vignettes puis rends-le avant la remise à zéro.",
            WondrousTails, ["khloe", "vignettes", "wondrous tails"],
            "pas de carnet en main : déjà rendu cette semaine ou pas encore pris"),
        new("livraisons", "Livraisons spéciales", Weekly, ResetKind.Weekly, 4, 30,
            "gils, expérience, écus d’artisan et de récolteur",
            "12 livraisons par semaine au total auprès des clients débloqués.",
            context => context.Snapshot.CustomDeliveryAllowances is not { } left ? null
                : left == 0 ? new(ActivityState.Done, Evidence.Detected, "les 12 livraisons de la semaine sont faites")
                : new(ActivityState.ToDo, Evidence.Detected, $"{left} livraison(s) restante(s) cette semaine"),
            ["custom deliveries", "livraisons speciales"]),
        new("memoquartz", "Mémoquartz plafonnés", Weekly, ResetKind.Weekly, 5, 120,
            "équipement de la saison",
            "Missions aléatoires et contenus de fin de jeu jusqu’au plafond hebdomadaire.",
            Tomestones, ["tomestones", "cap"]),
        new("chasse-elite", "Contrat de chasse d’élite", Weekly, ResetKind.Weekly, 3, 20,
            "sceaux alliés, centurio ou noix",
            "Un contrat d’élite (rang B) par semaine et par extension, chez les responsables de chasse.",
            context => Bills(context, elite: true), ["elite", "chasse elite"],
            "aucun contrat d’élite en main : déjà rendu ou pas encore pris"),
        new("revue-de-mode", "Revue de mode", Weekly, ResetKind.FashionReport, 3, 10,
            "60 000 PGS (80 points ou plus)",
            "Masque de la Rosée au Gold Saucer, du vendredi à la remise à zéro du mardi. Non lisible : note-le à la main.",
            context => ResetClock.Period(ResetKind.FashionReport, context.Now) is { IsOpen: false } period
                ? new(ActivityState.Locked, Evidence.Computed, $"ouvre {ResetClock.Format(period.End.AddDays(-4), context.Now, context.Zone)}") : null,
            ["fashion report", "revue"]),
        new("jumbo-cactpot", "Jumbo Cactpot", Weekly, ResetKind.JumboCactpot, 2, 3,
            "PGS (gros lot cumulatif)",
            "3 billets par semaine au Gold Saucer, tirage le samedi soir. Non lisible : note-le à la main.",
            Aliases: ["jumbo"]),
        new("raids", "Butin des raids de la saison", Weekly, ResetKind.Weekly, 4, 60,
            "équipement et jetons de la saison",
            "Un butin par semaine et par étage. Le verrouillage n’est pas lisible : note chaque semaine avec `activite raids fait`.",
            Aliases: ["raid", "lockout"]),
        new("journal-defis", "Journal des défis", Weekly, ResetKind.Weekly, 2, 0,
            "expérience, gils, PGS",
            "Se remplit en jouant (menu Journal des défis). À consulter avant la remise à zéro.",
            context => context.Snapshot.NextChallengeLogReset is { } reset
                ? new(ActivityState.InProgress, Evidence.Computed, $"nouvelle semaine {ResetClock.Format(reset, context.Now, context.Zone)}") : null,
            ["defis", "challenge log"]),
        new("jcj", "JcJ hebdomadaire (Front)", Weekly, ResetKind.Weekly, 2, 20,
            "expérience de série JcJ, marques de loup",
            "Le défi quotidien de Front est suivi avec les missions aléatoires ; ici, le nombre de parties de Front de la semaine.",
            context => context.Snapshot.FrontlineWeeklyMatches is not { } matches ? null
                : matches == 0 ? new(ActivityState.ToDo, Evidence.Detected, "aucune partie de Front cette semaine")
                : new(ActivityState.InProgress, Evidence.Detected, $"{matches} partie(s) de Front cette semaine"),
            ["pvp", "front", "frontline"]),
        new("escadron", "Mission prioritaire de l’escadron", Weekly, ResetKind.Weekly, 2, 30,
            "sceaux de compagnie, expérience",
            "Bureau de l’escadron de ta Grande Compagnie. Non lisible : note-le à la main.",
            context => context.Character.GrandCompanyId == 0
                ? new(ActivityState.Locked, Evidence.Detected, "aucune Grande Compagnie rejointe") : null,
            ["squadron", "escadron"]),
    ];

    private static ActivityStatus? Bills(ActivityContext context, bool elite)
    {
        var types = context.Data.Sheet<MobHuntOrderType>();
        var held = context.Character.HuntBills.Where(bill => (types.GetRowOrDefault(bill.OrderType)?.Type == 2) == elite).ToArray();
        if (held.Length == 0)
            return null; // Turned in already, or not taken yet: the game does not say which.
        var orders = context.Data.Subrows<MobHuntOrder>().ToLookup(row => row.RowId);
        var finished = held.Count(bill => orders[bill.OrderRow]
            .Select((target, index) => index < bill.Kills.Length && bill.Kills[index] >= target.NeededKills).All(done => done));
        return finished == held.Length
            ? new ActivityStatus(ActivityState.ToDo, Evidence.Detected, $"{held.Length} contrat(s) terminé(s) : à rendre")
            : new ActivityStatus(ActivityState.InProgress, Evidence.Detected, $"{held.Length - finished} contrat(s) en cours sur {held.Length}");
    }

    private static ActivityStatus? Retainers(ActivityContext context)
    {
        if (context.Snapshot.Retainers is not { } retainers)
            return null;
        if (retainers.Count == 0)
            return new ActivityStatus(ActivityState.Locked, Evidence.Detected, "aucun servant");
        var back = retainers.Count(retainer => retainer.VentureId > 0 && retainer.VentureDone <= context.Now);
        var idle = retainers.Count(retainer => retainer.VentureId == 0);
        var expiring = retainers.Count(retainer => retainer.MarketItems > 0 && retainer.MarketExpires < context.Now.AddHours(24));
        var notes = new List<string>();
        if (back > 0) notes.Add($"{back} tâche(s) terminée(s)");
        if (idle > 0) notes.Add($"{idle} servant(s) sans tâche");
        if (expiring > 0) notes.Add($"{expiring} vente(s) expirent sous 24 h");
        if (notes.Count > 0)
            return new ActivityStatus(ActivityState.ToDo, Evidence.Detected, string.Join(" · ", notes));
        var next = retainers.Where(retainer => retainer.VentureDone is not null).Min(retainer => retainer.VentureDone);
        return new ActivityStatus(ActivityState.Waiting, Evidence.Detected,
            next is { } when ? $"prochain retour {ResetClock.Format(when, context.Now, context.Zone)}" : "toutes les tâches tournent");
    }

    private static ActivityStatus? WondrousTails(ActivityContext context)
    {
        var snapshot = context.Snapshot;
        if (snapshot.HasWondrousTails is not true)
            return null; // No journal in hand: turned in already or not taken yet.
        var stickers = snapshot.WondrousTailsStickers ?? 0;
        if (snapshot.WondrousTailsExpires is { } expires && expires <= context.Now)
            return new ActivityStatus(ActivityState.ToDo, Evidence.Detected, "carnet expiré : prends le nouveau carnet");
        return stickers >= 9
            ? new ActivityStatus(ActivityState.ToDo, Evidence.Detected, "9 vignettes : rends le carnet à Khloé")
            : new ActivityStatus(ActivityState.InProgress, Evidence.Detected,
                $"{stickers}/9 vignettes · {snapshot.WondrousTailsSecondChances ?? 0} seconde(s) chance(s)");
    }

    private static ActivityStatus? Tomestones(ActivityContext context)
    {
        if (context.Snapshot.WeeklyTomestones is not { } count || context.Snapshot.WeeklyTomestoneLimit is not { } limit || limit <= 0)
            return null;
        var name = context.Snapshot.LimitedTomestoneItem is { } item ? context.Data.Sheet<Item>().GetRowOrDefault(item)?.Name.ExtractText() : null;
        var label = $"{count}/{limit}{(name is null ? "" : $" {name}")}";
        return count >= limit
            ? new ActivityStatus(ActivityState.Done, Evidence.Detected, $"plafond atteint ({label})")
            : new ActivityStatus(ActivityState.InProgress, Evidence.Detected, $"{label} cette semaine");
    }
}
