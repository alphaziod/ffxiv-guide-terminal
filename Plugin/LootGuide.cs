// `butin` command: loot per boss or per duty, from Allagan Tools' community tables.

using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

internal sealed class LootGuide(GameCatalog data, ICharacter character)
{
    private const int MaxMatches = 12;

    internal GuideReply Run(GuideRequest request)
    {
        var catalog = data.Supplemental;
        if (!catalog.HasDutyLoot)
            return GuideReply.Error(Loc.T("Les tables locales de butin par boss sont indisponibles. Elles sont fournies par Allagan Tools."));

        var duties = data.Sheet<ContentFinderCondition>();
        if (request.Mission is { } mission && QuestGraph.Normalize(mission).Length == 0)
            return GuideReply.Error(Loc.T("Indique le nom de la mission pour préciser le boss."));
        var dutyMatches = Guide.Matches(duties, Name, request.Mission ?? request.Query).Take(MaxMatches + 1).ToArray();
        if (request.Mission is not null && dutyMatches.Length != 1)
            return DutyError(request.Mission, dutyMatches);

        var bosses = catalog.Encounters.Select(row => (row.Duty, row.Fight, Name: SupplementalCatalog.Monster(data, row.MonsterId)))
            .Where(row => row.Name is not null).ToArray();
        if (request.Mission is null && dutyMatches.Length == 1 &&
            QuestGraph.Normalize(Name(dutyMatches[0])) == QuestGraph.Normalize(request.Query))
            return ShowDuty(dutyMatches[0]);

        var candidates = request.Mission is null ? bosses : bosses.Where(row => row.Duty == dutyMatches[0].RowId);
        var matches = Guide.Matches(candidates, row => row.Name!, request.Query)
            .Where(row => duties.HasRow(row.Duty)).Take(MaxMatches + 1).ToArray();
        if (matches.Length > MaxMatches)
            return GuideReply.Error([Loc.T("Plusieurs boss correspondent. Précise le nom ou ajoute --mission."),
                .. matches.Take(MaxMatches).Select(row => Loc.F("  - {0} · {1}", row.Name!, Name(duties.GetRow(row.Duty))))]);
        if (matches.Length > 0)
        {
            var lines = new List<string>();
            foreach (var group in matches.GroupBy(row => row.Duty))
                lines.AddRange(ShowDuty(duties.GetRow(group.Key), group.Select(row => row.Fight).ToHashSet()).Lines);
            return new GuideReply(true, lines);
        }

        if (request.Mission is not null)
            return GuideReply.Error(Loc.F("Boss « {0} » non répertorié pour {1}.", request.Query, Name(dutyMatches[0])));
        return dutyMatches.Length == 1 ? ShowDuty(dutyMatches[0]) : DutyError(request.Query, dutyMatches);

        GuideReply ShowDuty(ContentFinderCondition duty, HashSet<uint>? selected = null)
        {
            var unlocked = character.DutyUnlocked(duty) switch { true => Loc.T("débloquée"), false => Loc.T("à débloquer"), _ => Loc.T("déblocage à vérifier") };
            var mode = duty.AllowUndersized ? Loc.T("désync autorisé en Sans restriction") : Loc.T("désync indisponible");
            var lines = new List<string> { Loc.F("{0} — {1} · niv. {2} · {3}.", Name(duty), unlocked, duty.ClassJobLevelRequired, mode) };
            var loot = catalog.LootFor(duty.RowId).ToLookup(row => row.Fight);
            var names = bosses.Where(boss => boss.Duty == duty.RowId).ToDictionary(boss => boss.Fight, boss => boss.Name!);
            var fights = selected is null ? names.Keys.Union(loot.Select(group => group.Key).OfType<uint>()) : selected;
            foreach (var fight in fights.Order())
            {
                lines.Add(Loc.F("Boss {0} — {1}", fight + 1, names.GetValueOrDefault(fight, Loc.T("nom non répertorié"))));
                AppendItems(lines, duty, loot[fight]);
            }

            if (loot[null].Any())
            {
                lines.Add(Loc.T("Autres récompenses de la mission · boss non identifié"));
                AppendItems(lines, duty, loot[null]);
            }
            if (lines.Count == 1)
                lines.Add(Loc.T("Aucun butin répertorié pour cette mission dans les tables locales."));
            return new GuideReply(true, lines);
        }
    }

    private void AppendItems(List<string> lines, ContentFinderCondition duty, IEnumerable<DutyLoot> loot)
    {
        var items = data.Sheet<Item>();
        var entries = loot.GroupBy(row => row.Item).Select(group => (
            Id: group.Key, Name: items.GetRowOrDefault(group.Key)?.Name.ExtractText(),
            Sources: group.Select(row => row.Type).Distinct().ToArray())).Where(row => !string.IsNullOrWhiteSpace(row.Name))
            .OrderBy(row => row.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        if (entries.Length == 0)
            lines.Add(Loc.T("  Aucun objet répertorié pour ce combat."));
        foreach (var entry in entries)
        {
            var sync = !duty.AllowUndersized ? Loc.T("sync requis") : entry.Sources.Contains(SupplementalCatalog.BossCoffer)
                ? Loc.T("sync ou désync possible") : Loc.T("sync · désync à confirmer");
            lines.Add(Loc.F("  - {0} [#{1}] · {2} · {3}", entry.Name!, entry.Id, string.Join(" + ", entry.Sources.Select(source => Loc.T(source))), sync));
        }
    }

    private static string Name(ContentFinderCondition duty) => duty.Name.ExtractText();

    private static GuideReply DutyError(string query, ContentFinderCondition[] matches) => matches.Length == 0
        ? GuideReply.Error(Loc.F("Aucun boss ni mission du catalogue ne correspond à « {0} ».", query))
        : GuideReply.Error([Loc.T("Plusieurs missions correspondent. Précise le nom."),
            .. matches.Take(MaxMatches).Select(duty => $"  - {Name(duty)}")]);
}
