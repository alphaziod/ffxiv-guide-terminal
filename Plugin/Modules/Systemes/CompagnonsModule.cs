// `compagnons`: Trust members (levels, when the Trust window data is loaded) and the Trust duties
// unlocked, from the duty unlock flags. Duty unlocks come from the sheets + the game; member levels
// are only readable after the player opened the Trust window once, then they come from a local cache.

using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

internal sealed partial class CompagnonsModule : IGuideModule
{
    private const int Cap = 25;

    public IReadOnlyCollection<string> Modes => ["compagnons"];

    public GuideReply Run(ModuleContext context, GuideRequest request)
    {
        var data = context.Data;
        var snapshot = context.SnapshotAs<CompagnonsSnapshot>();
        var cache = new LocalCache<CompagnonsCacheFile>(context.StorageDirectory, "compagnons", context.Character.CharacterKey, "membres.json");
        var file = cache.Load() ?? new CompagnonsCacheFile();
        var live = false;
        if (snapshot?.Members is { Count: > 0 } members)
        {
            file = new CompagnonsCacheFile { ReadAt = context.Now, Members = [.. members] };
            cache.Save(file);
            live = true;
        }
        var source = RetainerStore.Provenance(live, file.ReadAt, context.Now);
        var lines = new List<string>();
        var duties = data.Sheet<DawnContent>().Where(row => row.Content.RowId > 0)
            .Select(row => (Row: row, Duty: data.Sheet<ContentFinderCondition>().GetRowOrDefault(row.Content.RowId)))
            .Where(pair => pair.Duty is { } duty && !duty.Name.IsEmpty).Select(pair => (pair.Row, Duty: pair.Duty!.Value))
            .Select(pair => (pair.Row, pair.Duty, Unlocked: context.Character.DutyUnlocked(pair.Duty), Expansion: (int)(pair.Duty.TerritoryType.ValueNullable?.ExVersion.RowId ?? 0)))
            .ToArray();
        var known = duties.Count(pair => pair.Unlocked is not null);

        var query = QuestGraph.Normalize(request.Query);
        lines.Add($"Compagnons de mission — {duties.Count(pair => pair.Unlocked == true)}/{duties.Length} missions accompagnables débloquées" +
            (known < duties.Length ? $" ({duties.Length - known} à l’état non lu)" : "") + " · détecté (déblocage des donjons).");

        if (file.Members is { Count: > 0 } saved)
        {
            lines.Add($"Compagnons ({saved.Count}) · niveaux · {source} :");
            foreach (var member in saved.OrderByDescending(member => member.Level).ThenBy(member => member.Name, StringComparer.Ordinal).Take(Cap))
                lines.Add($"  {member.Name} — niveau {member.Level}" + (member.MaxExp > 0 ? $" · {Gil.Number(member.Exp)}/{Gil.Number(member.MaxExp)} px" : " · niveau maximal"));
            if (saved.Count > Cap)
                lines.Add("  " + SystemeText.More(saved.Count - Cap, "`--json`"));
        }
        else
            lines.Add("Niveaux des compagnons : non lu : ouvre la fenêtre « Compagnons de mission » une fois (le jeu ne remplit ces niveaux qu’à l’ouverture).");

        var byExpansion = duties.GroupBy(pair => pair.Expansion).OrderBy(group => group.Key).ToArray();
        var selected = query.Length == 0 ? null : duties.Where(pair => QuestGraph.Normalize(pair.Duty.Name.ExtractText()).Contains(query, StringComparison.Ordinal)
            || QuestGraph.Normalize(data.Sheet<ExVersion>().GetRowOrDefault((uint)pair.Expansion)?.Name.ExtractText() ?? "").Contains(query, StringComparison.Ordinal)).ToArray();
        if (selected is null)
        {
            foreach (var group in byExpansion)
                lines.Add($"  {data.Sheet<ExVersion>().GetRowOrDefault((uint)group.Key)?.Name.ExtractText() ?? $"extension {group.Key}"} : {group.Count(pair => pair.Unlocked == true)}/{group.Count()} débloquées");
            lines.Add("Liste détaillée : `ffxiv-guide compagnons NOM_DE_DONJON` ou `compagnons Heavensward`.");
        }
        else if (selected.Length == 0)
            lines.Add($"Aucune mission accompagnable ne correspond à « {request.Query} ».");
        else
        {
            foreach (var pair in selected.OrderBy(pair => pair.Duty.SortKey).ThenBy(pair => pair.Row.RowId).Take(Cap))
                lines.Add($"  {pair.Duty.Name.ExtractText()} · niv. {pair.Duty.ClassJobLevelRequired} · {(pair.Unlocked switch { true => "débloquée", false => "à débloquer", _ => "état non lu" })}");
            if (selected.Length > Cap)
                lines.Add("  " + SystemeText.More(selected.Length - Cap, "précise le nom ou l’extension"));
        }
        lines.Add("Limite : le niveau de chaque compagnon n’est exposé par le jeu que dans les données de sa fenêtre ; un compagnon sans niveau lu n’est pas listé.");
        return new GuideReply(true, lines)
        {
            Data = new
            {
                missions = new { debloquees = duties.Count(pair => pair.Unlocked == true), total = duties.Length },
                compagnons = file.Members?.Select(member => new { id = member.MemberId, nom = member.Name, niveau = member.Level, experience = member.Exp, experienceMax = member.MaxExp }),
                niveauxSource = source,
                missionsListees = (selected ?? []).Take(Cap).Select(pair => new { mission = pair.Duty.Name.ExtractText(), debloquee = pair.Unlocked }),
            },
        };
    }
}
