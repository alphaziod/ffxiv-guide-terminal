// `historique` and `progression`: local progress records and what changed between two of them.
//
// Each command first takes a record of the character as it is now (quests, jobs, reputations,
// flight, aetherytes, collections, currencies, duties), saves it, then compares it with an older
// record. Everything is read from the game (détecté); the differences are calculé.

using System.Globalization;
using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

internal sealed class HistoryModule : IGuideModule
{
    private static CultureInfo Culture => CultureInfo.GetCultureInfo(Loc.Lang switch
    {
        "en" => "en-US",
        "de" => "de-DE",
        "ja" => "ja-JP",
        _ => "fr-FR",
    });

    public IReadOnlyCollection<string> Modes => ["historique", "progression"];

    public ModuleNeeds Needs(GuideRequest request) =>
        ModuleNeeds.Quests | ModuleNeeds.Teleports | ModuleNeeds.Flight | ModuleNeeds.Activities;

    public GuideReply Run(ModuleContext context, GuideRequest request)
    {
        if (context.Character.CharacterKey.Length == 0)
            return GuideReply.Error(Loc.T("Personnage non lu : attends qu’il soit chargé."));
        var store = new ProgressStore(context.StorageDirectory, context.Character.CharacterKey);
        var previous = store.All();
        var now = Take(context);
        store.Save(now, context.Zone);
        return request.Mode == "historique" ? History(context, store.All()) : Compare(context, previous, now, QuestGraph.Normalize(request.Query));
    }

    /// <summary>The character as it is now. Parts the game did not give are listed in Missing.</summary>
    internal static ProgressRecord Take(ModuleContext context)
    {
        var character = context.Character;
        var data = context.Data;
        var missing = new List<string>();
        var activities = character.Activities;
        if (activities is null)
            missing.Add("collections, monnaies et contenus");
        if (character.JobLevels.Count == 0)
            missing.Add("jobs");
        var reputations = new Dictionary<uint, int[]>();
        foreach (var tribe in data.Sheet<BeastTribe>().Where(row => row.RowId > 0 && !row.Name.IsEmpty))
            if (character.Reputation(tribe.RowId) is { } value)
                reputations[tribe.RowId] = [value.Rank, value.Points];
        return new ProgressRecord
        {
            Time = context.Now,
            Quests = data.QuestIds.Where(character.Completed).Order().ToArray(),
            Jobs = character.JobLevels.Where(pair => pair.Value > 0).ToDictionary(pair => pair.Key, pair => pair.Value),
            Reputations = reputations,
            FlyingZones = character.FlyingZones.Order().ToArray(),
            Currents = character.AttunedCurrents.Order().ToArray(),
            Aetherytes = character.UnlockedAetherytes.Order().ToArray(),
            Collections = activities?.Collections.ToDictionary(pair => pair.Key, pair => new[] { pair.Value.Owned, pair.Value.Total }) ?? [],
            Currencies = activities?.Currencies.Where(pair => pair.Value != 0).ToDictionary(pair => pair.Key, pair => pair.Value) ?? [],
            UnlockedDuties = activities?.Duties.Values.Where(duty => duty.Unlocked).Select(duty => duty.DutyId).Order().ToArray() ?? [],
            CompletedDuties = activities?.Duties.Values.Where(duty => duty.Completed).Select(duty => duty.DutyId).Order().ToArray() ?? [],
            Missing = missing.ToArray(),
        };
    }

    private static GuideReply History(ModuleContext context, IReadOnlyList<ProgressRecord> records)
    {
        var lines = new List<string>
        {
            Loc.F("Historique — {0} relevé(s) enregistré(s) sur ce PC, pour ce personnage uniquement · détecté.", records.Count),
        };
        foreach (var record in records.Reverse().Take(15))
            lines.Add(Loc.F("  {0} — {1} quêtes · niveaux cumulés {2}", context.Local(record.Time), record.Quests.Length, record.Jobs.Values.Sum())
                + (record.Collections.TryGetValue("Montures", out var mounts) ? Loc.F(" · montures {0}", mounts[0]) : ""));
        if (records.Count > 15)
            lines.Add(Loc.F("  … et {0} relevé(s) plus ancien(s).", records.Count - 15));
        lines.Add(Loc.T("Un relevé est pris à chaque `historique` ou `progression` (au plus un toutes les 30 min, le premier du jour est gardé)."));
        lines.Add(Loc.T("Comparer : `progression` (dernier relevé), `progression aujourd'hui`, `progression semaine`, `progression mois`."));
        return new GuideReply(true, lines)
        {
            Data = records.Select(record => new { record.Time, quetes = record.Quests.Length, niveaux = record.Jobs.Values.Sum() }).ToArray(),
        };
    }

    /// <summary>Record to compare with, and the French label of the period.</summary>
    internal static (ProgressRecord? Base, string Label) Baseline(IReadOnlyList<ProgressRecord> records, DateTimeOffset now, TimeZoneInfo zone, string period)
    {
        if (records.Count == 0)
            return (null, "");
        ProgressRecord? AtOrBefore(DateTimeOffset limit) => records.LastOrDefault(record => record.Time <= limit);
        switch (period)
        {
            case "aujourd hui" or "aujourdhui" or "jour" or "today":
            {
                var local = TimeZoneInfo.ConvertTime(now, zone);
                var midnight = new DateTimeOffset(local.Date, local.Offset);
                return (AtOrBefore(midnight) ?? records.FirstOrDefault(record => record.Time >= midnight), Loc.T("aujourd’hui"));
            }
            case "semaine" or "7 jours":
                return (AtOrBefore(now.AddDays(-7)) ?? records[0], Loc.T("cette semaine (7 jours)"));
            case "mois" or "30 jours":
                return (AtOrBefore(now.AddDays(-30)) ?? records[0], Loc.T("ce mois-ci (30 jours)"));
            default:
                // "Since the last record": the latest one at least 30 minutes old, so a quick re-run still shows something.
                return (AtOrBefore(now.AddMinutes(-30)) ?? records[^1], Loc.T("depuis le dernier relevé"));
        }
    }

    private static GuideReply Compare(ModuleContext context, IReadOnlyList<ProgressRecord> previous, ProgressRecord now, string period)
    {
        var (baseline, label) = Baseline(previous, now.Time, context.Zone, period);
        if (baseline is null)
            return new GuideReply(true, [
                Loc.T("Premier relevé enregistré : rien à comparer pour l’instant · détecté."),
                Loc.T("Relance `progression` plus tard (ou demain avec `progression aujourd'hui`) pour voir ce qui a changé."),
            ]);

        var data = context.Data;
        var lines = new List<string>();
        var since = $"{context.Local(baseline.Time)} ({ResetClock.Duration(now.Time - baseline.Time)})";
        var changes = Changes(data, baseline, now);
        lines.Add(changes.Count == 0
            ? Loc.F("Progression {0} : rien n’a changé depuis le relevé du {1} · calculé.", label, since)
            : Loc.F("Progression {0} — comparé au relevé du {1} · calculé.", label, since));
        lines.AddRange(changes.SelectMany(change => change.Lines));
        var oldest = previous[0];
        if (period is "semaine" or "mois" && baseline == oldest && now.Time - oldest.Time < TimeSpan.FromDays(period == "semaine" ? 7 : 30))
            lines.Add(Loc.F("Le plus ancien relevé date du {0} : la période est plus courte que demandé.", context.Local(oldest.Time)));
        foreach (var gap in baseline.Missing.Union(now.Missing))
            lines.Add(Loc.F("Non comparé : {0} (non lu lors d’un des relevés).", Loc.T(gap)));
        return new GuideReply(true, lines)
        {
            Data = new
            {
                depuis = baseline.Time,
                maintenant = now.Time,
                changements = changes.Select(change => new { change.Kind, change.Count, details = change.Lines.Skip(1).Select(line => line.Trim()).ToArray() }).ToArray(),
            },
        };
    }

    internal sealed record Change(string Kind, int Count, List<string> Lines);

    /// <summary>Every difference between two records, already worded in French.</summary>
    internal static List<Change> Changes(GameCatalog data, ProgressRecord before, ProgressRecord after)
    {
        var changes = new List<Change>();

        var quests = after.Quests.Except(before.Quests).ToArray();
        if (quests.Length > 0)
        {
            var rows = quests.Select(id => data.Sheet<Quest>().GetRowOrDefault(id)).OfType<Quest>().ToArray();
            var byExpansion = rows.GroupBy(row => data.Sheet<ExVersion>().GetRowOrDefault(row.Expansion.RowId)?.Name.ExtractText() ?? "?")
                .Select(group => $"{group.Key} {group.Count()}");
            var lines = new List<string> { Loc.F("Quêtes : +{0} terminée(s) ({1})", quests.Length, string.Join(", ", byExpansion)) };
            lines.AddRange(rows.Take(12).Select(row => $"  - {row.Name.ExtractText()}" + (data.Place(row.PlaceName.RowId) is { } place ? $" · {place}" : "")));
            if (rows.Length > 12)
                lines.Add(Loc.F("  … et {0} autre(s).", rows.Length - 12));
            changes.Add(new("quetes", quests.Length, lines));
        }

        var jobs = after.Jobs.Where(pair => pair.Value > before.Jobs.GetValueOrDefault(pair.Key))
            .Select(pair => (Name: data.Sheet<ClassJob>().GetRowOrDefault(pair.Key)?.Name.ExtractText() ?? Loc.F("job #{0}", pair.Key),
                From: before.Jobs.GetValueOrDefault(pair.Key), To: pair.Value))
            .OrderByDescending(job => job.To - job.From).ToArray();
        if (jobs.Length > 0 && before.Jobs.Count > 0)
            changes.Add(new("jobs", jobs.Length,
                [Loc.F("Jobs : {0} en progression", jobs.Length), .. jobs.Select(job => $"  - {job.Name} {job.From} → {job.To} (+{job.To - job.From})")]));

        var collections = after.Collections.Where(pair => before.Collections.TryGetValue(pair.Key, out var old) && pair.Value[0] != old[0])
            .Select(pair => $"  - {Loc.T(pair.Key)} : {before.Collections[pair.Key][0]} → {pair.Value[0]} ({Signed(pair.Value[0] - before.Collections[pair.Key][0])})").ToArray();
        if (collections.Length > 0)
            changes.Add(new("collections", collections.Length, [Loc.T("Collections et hauts faits :"), .. collections]));

        var tribes = after.Reputations.Where(pair => before.Reputations.TryGetValue(pair.Key, out var old) && (old[0] != pair.Value[0] || old[1] != pair.Value[1]))
            .Select(pair =>
            {
                var old = before.Reputations[pair.Key];
                var name = data.Sheet<BeastTribe>().GetRowOrDefault(pair.Key)?.Name.ExtractText() ?? Loc.F("peuple #{0}", pair.Key);
                return old[0] != pair.Value[0]
                    ? Loc.F("  - {0} : rang {1} → {2}", Culture.TextInfo.ToTitleCase(name), old[0], pair.Value[0])
                    : Loc.F("  - {0} : rang {1}, {2} → {3} points", Culture.TextInfo.ToTitleCase(name), pair.Value[0], old[1], pair.Value[1]);
            }).ToArray();
        if (tribes.Length > 0)
            changes.Add(new("reputations", tribes.Length, [Loc.T("Réputations :"), .. tribes]));

        var flying = after.FlyingZones.Except(before.FlyingZones).ToArray();
        var currents = after.Currents.Except(before.Currents).Count();
        if (flying.Length > 0 || currents > 0)
        {
            var lines = new List<string> { Loc.T("Vol :") };
            if (currents > 0)
                lines.Add(Loc.F("  - +{0} vent(s) éthéré(s) harmonisé(s)", currents));
            foreach (var set in flying)
                lines.Add(Loc.F("  - vol débloqué : {0}", data.Zone(data.Sheet<AetherCurrentCompFlgSet>().GetRowOrDefault(set)?.Territory.RowId ?? 0) ?? Loc.F("région #{0}", set)));
            changes.Add(new("vol", flying.Length + currents, lines));
        }

        var aetherytes = after.Aetherytes.Except(before.Aetherytes)
            .Select(id => data.Place(data.Sheet<Aetheryte>().GetRowOrDefault(id)?.PlaceName.RowId ?? 0)).OfType<string>().ToArray();
        if (aetherytes.Length > 0)
            changes.Add(new("etherites", aetherytes.Length, [Loc.F("Éthérites : +{0} ({1})", aetherytes.Length, string.Join(", ", aetherytes.Take(8)))]));

        string Duty(uint id) => data.Sheet<ContentFinderCondition>().GetRowOrDefault(id)?.Name.ExtractText() is { Length: > 0 } name ? name : Loc.F("mission #{0}", id);
        var unlocked = after.UnlockedDuties.Except(before.UnlockedDuties).ToArray();
        if (unlocked.Length > 0 && before.UnlockedDuties.Length > 0)
            changes.Add(new("contenus-debloques", unlocked.Length, [Loc.F("Contenus débloqués : +{0}", unlocked.Length), .. unlocked.Take(10).Select(id => $"  - {Duty(id)}")]));
        var completed = after.CompletedDuties.Except(before.CompletedDuties).ToArray();
        if (completed.Length > 0 && before.UnlockedDuties.Length > 0)
            changes.Add(new("contenus-termines", completed.Length, [Loc.F("Contenus terminés pour la première fois : +{0}", completed.Length), .. completed.Take(10).Select(id => $"  - {Duty(id)}")]));

        if (before.Currencies.Count > 0 && after.Currencies.Count > 0)
        {
            var money = after.Currencies.Keys.Union(before.Currencies.Keys)
                .Select(id => (Id: id, Delta: after.Currencies.GetValueOrDefault(id) - before.Currencies.GetValueOrDefault(id)))
                .Where(entry => entry.Delta != 0)
                .OrderBy(entry => entry.Id == 1 ? 0 : 1).ThenByDescending(entry => Math.Abs(entry.Delta)).Take(8)
                .Select(entry => $"  - {data.Sheet<Item>().GetRowOrDefault(entry.Id)?.Name.ExtractText() ?? Loc.F("monnaie #{0}", entry.Id)} : {Signed(entry.Delta)}")
                .ToArray();
            if (money.Length > 0)
                changes.Add(new("monnaies", money.Length, [Loc.T("Monnaies :"), .. money]));
        }
        return changes;
    }

    private static string Signed(int value) => (value > 0 ? "+" : "−") + Math.Abs(value).ToString("N0", Culture).Replace(' ', ' ');
}
