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
            return GuideReply.Error("Alertes : les activités ne sont pas lisibles pour l’instant (personnage en cours de chargement).");
        var lines = new List<string> { alerts.Count == 0 ? "Aucune alerte en ce moment · détecté." : $"Alertes — {alerts.Count} · détecté :" };
        lines.AddRange(alerts.Select(alert => $"  [{alert.Kind}] {alert.Title} — {alert.Text}"));
        return new GuideReply(true, lines) { Data = alerts };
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
                alerts.Add(new($"servant:{first.ToUnixTimeSeconds()}:{done.Length}", "servant", "Servants",
                    $"{done.Length} tâche(s) de servant terminée(s) depuis {context.Local(first)}."));
            }
        }

        // Currencies close to their cap (cap = the item's stack size in the sheets).
        foreach (var (itemId, amount) in activities.Currencies)
        {
            if (itemId == 1 || data.Sheet<Item>().GetRowOrDefault(itemId) is not { } item || item.StackSize <= 1 || amount < 0.9 * item.StackSize)
                continue;
            var full = amount >= item.StackSize;
            alerts.Add(new($"plafond:{itemId}:{(full ? "plein" : "90")}", "plafond", item.Name.ExtractText(),
                $"{Gil.Number(amount)}/{Gil.Number(item.StackSize)} — {(full ? "au plafond : les gains suivants sont perdus" : "presque au plafond")}, à dépenser."));
        }
        if (activities.WeeklyTomestones is { } weekly && activities.WeeklyTomestoneLimit is > 0 and var limit
            && ResetClock.Period(ResetKind.Weekly, now) is { } week && week.End - now < TimeSpan.FromHours(24) && weekly < limit)
            alerts.Add(new($"reset:hebdo-memoquartz:{week.End.ToUnixTimeSeconds()}", "reset", "Remise à zéro hebdomadaire",
                $"dans {ResetClock.Duration(week.End - now)} : {weekly}/{limit} mémoquartz plafonnés cette semaine."));

        // Daily reset close with daily bonuses still open.
        if (ResetClock.Period(ResetKind.Daily, now) is { } day && day.End - now < TimeSpan.FromHours(1))
        {
            var open = activities.Roulettes.Count(roulette => !roulette.Value);
            if (open > 0)
                alerts.Add(new($"reset:quotidien:{day.End.ToUnixTimeSeconds()}", "reset", "Remise à zéro quotidienne",
                    $"dans {ResetClock.Duration(day.End - now)} : {open} bonus de mission aléatoire encore disponible(s) (`quotidien`)."));
        }

        // Goals reached.
        foreach (var goal in GoalsModule.Load(context))
        {
            var progress = GoalsModule.Evaluate(context, goal);
            if (progress.Reached == true)
                alerts.Add(new($"objectif:{goal.Kind}:{goal.Id}:{goal.Text}:{goal.Target}", "objectif", "Objectif atteint", progress.Label));
        }
        return alerts;
    }
}
