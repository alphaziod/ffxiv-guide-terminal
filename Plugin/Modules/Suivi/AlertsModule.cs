// `alertes`: what deserves a notification right now, from data the game really gives.
//
// Each alert has a stable id (kind + what + when), so the notifier (`ff14 --veille`) shows it
// once and never repeats it. Nothing is guessed: an alert only exists when its data was read.

using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

/// <summary>One alert. Kind: servant, plafond, reset, objectif, carte.</summary>
internal sealed record Alert(string Id, string Kind, string Title, string Text);

internal sealed class AlertsModule : IGuideModule
{
    public IReadOnlyCollection<string> Modes => ["alertes"];

    public ModuleNeeds Needs(GuideRequest request) => ModuleNeeds.Quests | ModuleNeeds.Activities;

    public GuideReply Run(ModuleContext context, GuideRequest request)
    {
        var alerts = Collect(context);
        if (context.Character.Activities is null)
            return GuideReply.Error(Loc.T("Alertes : les activités ne sont pas lisibles pour l’instant (personnage en cours de chargement)."));
        var lines = new List<string> { alerts.Count == 0 ? Loc.T("Aucune alerte en ce moment · détecté.") : Loc.F("Alertes — {0} · détecté :", alerts.Count) };
        lines.AddRange(alerts.Select(alert => Loc.F("  [{0}] {1} — {2}", Loc.T(alert.Kind), alert.Title, alert.Text)));
        return new GuideReply(true, lines) { Data = alerts };
    }

    // The notifier shows an id once: a new episode number per currency makes a cap reached again alert again.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<uint, int> Episodes = new();
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<uint, bool> Armed = new();

    private static int Episode(uint item)
    {
        Armed[item] = true;
        return Episodes.GetOrAdd(item, 0);
    }

    private static void Rearm(uint item)
    {
        if (Armed.TryRemove(item, out _))
            Episodes.AddOrUpdate(item, 1, (_, value) => value + 1);
    }

    internal static List<Alert> Collect(ModuleContext context)
    {
        var alerts = new List<Alert>();
        var activities = context.Character.Activities;
        if (activities is null)
            return alerts;
        var data = context.Data;
        var now = context.Now;

        // Retainer ventures that are finished.
        if (activities.Retainers is { } retainers)
        {
            var done = retainers.Where(retainer => retainer.VentureDone is { } end && end <= now).ToArray();
            if (done.Length > 0)
            {
                var first = done.Min(retainer => retainer.VentureDone!.Value);
                alerts.Add(new($"servant:{first.ToUnixTimeSeconds()}:{done.Length}", "servant", Loc.T("Servants"),
                    Loc.F("{0} tâche(s) de servant terminée(s) depuis {1}.", done.Length, context.Local(first))));
            }
        }

        // Currencies close to their cap (cap = the item's stack size, or the rank cap for Grand Company seals).
        foreach (var (itemId, amount) in activities.Currencies)
        {
            if (itemId == 1 || data.Sheet<Item>().GetRowOrDefault(itemId) is not { } item)
                continue;
            var cap = (double)item.StackSize;
            if (itemId is >= 20 and <= 22)
            {
                // Seals: the cap is the one of the rank in that company; a company the player is not in has no alert.
                var company = itemId - 19;
                if (context.Character.GrandCompanyId != company || context.Character.GrandCompanyRank(company) is not { } rank
                    || CompagnieModule.SealStatus(data, context.Character, company, rank).Cap is not { } sealCap)
                    continue;
                cap = sealCap;
            }
            if (cap <= 1 || amount < 0.9 * cap)
            {
                Rearm(itemId);   // back under the threshold: the next time it fills up is a new alert
                continue;
            }
            var full = amount >= cap;
            alerts.Add(new($"plafond:{itemId}:{(full ? "plein" : "90")}:{Episode(itemId)}", "plafond", item.Name.ExtractText(),
                full ? Loc.F("{0}/{1} — au plafond : les gains suivants sont perdus, à dépenser.", Gil.Number(amount), Gil.Number(cap))
                    : Loc.F("{0}/{1} — presque au plafond, à dépenser.", Gil.Number(amount), Gil.Number(cap))));
        }
        if (activities.WeeklyTomestones is { } weekly && activities.WeeklyTomestoneLimit is > 0 and var limit
            && ResetClock.Period(ResetKind.Weekly, now) is { } week && week.End - now < TimeSpan.FromHours(24) && weekly < limit)
            alerts.Add(new($"reset:hebdo-memoquartz:{week.End.ToUnixTimeSeconds()}", "reset", Loc.T("Remise à zéro hebdomadaire"),
                Loc.F("dans {0} : {1}/{2} mémoquartz plafonnés cette semaine.", ResetClock.Duration(week.End - now), weekly, limit)));

        // Daily reset close with daily bonuses still open.
        if (ResetClock.Period(ResetKind.Daily, now) is { } day && day.End - now < TimeSpan.FromHours(1))
        {
            var open = activities.Roulettes.Count(roulette => !roulette.Value);
            if (open > 0)
                alerts.Add(new($"reset:quotidien:{day.End.ToUnixTimeSeconds()}", "reset", Loc.T("Remise à zéro quotidienne"),
                    Loc.F("dans {0} : {1} bonus de mission aléatoire encore disponible(s) (`quotidien`).", ResetClock.Duration(day.End - now), open)));
        }

        // Goals reached.
        foreach (var goal in GoalsModule.Load(context))
        {
            var progress = GoalsModule.Evaluate(context, goal);
            if (progress.Reached == true)
                alerts.Add(new($"objectif:{goal.Kind}:{goal.Id}:{goal.Text}:{goal.Target}", "objectif", Loc.T("Objectif atteint"), progress.Label));
        }
        return alerts;
    }
}
