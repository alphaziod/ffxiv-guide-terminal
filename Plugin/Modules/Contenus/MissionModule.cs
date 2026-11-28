// `mission NOM|ID`: the sheet of one duty (ContentFinderCondition): size, NPC support, unlock, rewards, roulettes.
//
// Everything comes from the game sheets, the activity snapshot (unlocked / completed duties) and, for the
// rewards, the community loot tables of Allagan Tools. A value the data does not give stays null and says why.

using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

internal sealed record MissionSize(int? Total, int? Tanks, int? Soigneurs, int? Dps);

internal sealed record QuestRef(uint Id, string Nom);

/// <summary>Unlock quest of a duty and where it starts; <paramref name="AutresQuetes"/> lists alternative quests the data also links.</summary>
internal sealed record MissionUnlock(QuestRef Quete, string? Pnj, string? Zone, double? X, double? Y, string? Etherite, QuestPlace[]? AutresQuetes)
{
    internal static MissionUnlock From(QuestPlace[] quests) => new(new QuestRef(quests[0].Id, quests[0].Nom), quests[0].Pnj, quests[0].Zone,
        quests[0].X, quests[0].Y, quests[0].Etherite, quests.Length > 1 ? quests[1..] : null);

    internal QuestPlace First => new(Quete.Id, Quete.Nom, Pnj, Zone, X, Y, Etherite);
}

internal sealed record MissionRestrictions(int? NiveauSynchronise, int? NiveauObjetSynchronise, bool DesyncAutorisee,
    bool ModeExplorateur, string? Jobs);

internal sealed record RewardItem(uint Id, string Nom, string? Objet = null, int? NiveauObjet = null);
internal sealed record RewardGroup(int Nombre, RewardItem[] Objets);
internal sealed record RewardGear(int Nombre, int? NiveauObjetMin, int? NiveauObjetMax, RewardItem[] Objets);

/// <param name="Disponible">False when the loot tables are not installed (Allagan Tools): every list is then null.</param>
internal sealed record MissionRewards(bool Disponible, string? Source, string? Raison, RewardItem[]? Montures, RewardItem[]? Mascottes,
    RewardItem[]? Orchestrions, RewardGear? Equipement, RewardGroup? Autres);

/// <param name="Renforts">True when a NPC support exists, false when the duty could have one and has none, null when not applicable.</param>
/// <param name="RenfortsMode">"compagnons" (story companions) or "renforts" (duty support), null without support.</param>
internal sealed record MissionCard(uint Id, string Nom, string Type, uint TypeId, string? Extension, string? Zone, int Niveau, int? NiveauObjet,
    MissionSize Taille, bool? Renforts, string? RenfortsMode, bool? Debloque, bool? Termine, MissionUnlock? Deblocage, string? DeblocageRaison,
    MissionRewards Recompenses, string[] Roulettes, MissionRestrictions Restrictions, Dictionary<string, string> Provenances);

internal sealed class MissionModule : IGuideModule
{
    private const int MaxMatches = 12;
    private const int MaxRewards = 40;
    private const uint MountAction = 1322, MinionAction = 853, OrchestrionRollCategory = 94;

    public IReadOnlyCollection<string> Modes => ["mission"];

    // Unlocked and completed duties come from the activity snapshot.
    public ModuleNeeds Needs(GuideRequest request) => ModuleNeeds.Activities;

    public GuideReply Run(ModuleContext context, GuideRequest request)
    {
        var query = request.Query.Trim();
        if (QuestGraph.Normalize(query).Length == 0)
            return GuideReply.Error("Indique le nom ou l’identifiant d’une mission : `mission Sastasha`, `mission 4`.");
        var index = MissionIndex.For(context.Data);
        var matches = FindMatches(index, query).ToArray();
        if (matches.Length == 0)
            return GuideReply.Error($"Aucune mission ne correspond à « {query} ».");
        if (matches.Length > 1)
        {
            var shown = matches.Take(MaxMatches).Select(duty => new { id = duty.RowId, nom = duty.Name.ExtractText(),
                type = context.Data.Sheet<ContentType>().GetRowOrDefault(duty.ContentType.RowId)?.Name.ExtractText(), niveau = (int)duty.ClassJobLevelRequired }).ToArray();
            var lines = new List<string> { $"Plusieurs missions correspondent ({matches.Length}). Choisis un ID :" };
            lines.AddRange(shown.Select(row => $"  - {row.nom} [#{row.id}] · {row.type} · niv. {row.niveau}"));
            if (matches.Length > MaxMatches)
                lines.Add($"  … et {matches.Length - MaxMatches} autres : précise le nom.");
            return new GuideReply(false, lines) { Data = new { correspondances = shown, total = matches.Length } };
        }

        var card = Build(context, index, matches[0]);
        return new GuideReply(true, Text(card)) { Data = card };
    }

    private static IEnumerable<ContentFinderCondition> FindMatches(MissionIndex index, string query)
    {
        if (uint.TryParse(query.TrimStart('#'), out var id))
            return index.Duty(id) is { } duty ? [duty] : [];
        return Guide.Matches(index.Duties, duty => duty.Name.ExtractText(), query).Take(MaxMatches + 1);
    }

    private MissionCard Build(ModuleContext context, MissionIndex index, ContentFinderCondition duty)
    {
        var data = context.Data;
        var provenances = new Dictionary<string, string>();
        var type = data.Sheet<ContentType>().GetRowOrDefault(duty.ContentType.RowId)?.Name.ExtractText();
        var extension = data.Sheet<ExVersion>().GetRowOrDefault(duty.RequiredExVersion.RowId)?.Name.ExtractText();
        var territory = duty.TerritoryType.RowId > 0 ? data.Zone(duty.TerritoryType.RowId) : null;

        var size = Size(data, duty);
        provenances["taille"] = "calculé";

        var support = index.Support(duty.RowId);
        bool? renforts = support != NpcSupport.None ? true : MissionIndex.CanHaveSupport(duty) ? false : null;
        var mode = support switch { NpcSupport.Companions => "compagnons", NpcSupport.DutySupport => "renforts", _ => null };
        provenances["renforts"] = "calculé";

        var unlocked = context.Character.DutyUnlocked(duty);
        var snapshot = context.Character.Activities?.Duties;
        DutyState? state = snapshot is not null && snapshot.TryGetValue(duty.RowId, out var read) ? read : null;
        unlocked ??= state?.Unlocked;
        bool? completed = state?.Completed;
        provenances["debloque"] = unlocked is null ? "non lu" : "détecté";
        provenances["termine"] = completed is null ? "non lu" : "détecté";

        var quests = index.UnlockQuests(duty.RowId).Select(id => Locate.OfQuest(data, id)).OfType<QuestPlace>().ToArray();
        MissionUnlock? unlock = quests.Length == 0 ? null : MissionUnlock.From(quests);
        string? unlockReason = null;
        if (unlock is null)
            unlockReason = duty.UnlockType switch
            {
                0 => "quête de déblocage non répertoriée dans les données du jeu pour cette mission (aucun lien quête → mission dans les feuilles)",
                _ => $"type de déblocage {duty.UnlockType} non interprété par le guide",
            };
        provenances["deblocage"] = unlock is null ? "non lu" : "calculé";

        var rewards = Rewards(data, duty);
        provenances["recompenses"] = rewards.Disponible ? "calculé (tables communautaires Allagan Tools)" : "non lu";

        var jobs = duty.AcceptClassJobCategory.RowId > 0 ? data.Sheet<ClassJobCategory>().GetRowOrDefault(duty.AcceptClassJobCategory.RowId)?.Name.ExtractText() : null;
        var restrictions = new MissionRestrictions(duty.ClassJobLevelSync > 0 ? duty.ClassJobLevelSync : null,
            duty.ItemLevelSync > 0 ? duty.ItemLevelSync : null, duty.AllowUndersized, duty.AllowExplorerMode, string.IsNullOrWhiteSpace(jobs) ? null : jobs);
        provenances["restrictions"] = "calculé";

        var roulettes = index.Roulettes(duty.RowId);
        provenances["roulettes"] = "calculé";

        return new MissionCard(duty.RowId, duty.Name.ExtractText(), type ?? "type inconnu", duty.ContentType.RowId,
            string.IsNullOrWhiteSpace(extension) ? null : extension, string.IsNullOrWhiteSpace(territory) ? null : territory,
            duty.ClassJobLevelRequired, duty.ItemLevelRequired > 0 ? duty.ItemLevelRequired : null, size, renforts, mode, unlocked, completed, unlock, unlockReason,
            rewards, roulettes, restrictions, provenances);
    }

    private static MissionSize Size(GameCatalog data, ContentFinderCondition duty)
    {
        if (data.Sheet<ContentMemberType>().GetRowOrDefault(duty.ContentMemberType.RowId) is not { MembersPerParty: > 0 } row)
            return new MissionSize(duty.QueueMaxPlayers > 0 ? duty.QueueMaxPlayers : null, null, null, null);
        var parties = Math.Max(1, (int)row.PartyCount);
        var total = row.MembersPerParty * parties;
        var composed = row.TanksPerParty + row.HealersPerParty + row.MeleesPerParty + row.RangedPerParty > 0;
        // Without a composition (role independent duties) only the total is known.
        return composed
            ? new MissionSize(total, row.TanksPerParty * parties, row.HealersPerParty * parties, (row.MeleesPerParty + row.RangedPerParty) * parties)
            : new MissionSize(total, null, null, null);
    }

    private static MissionRewards Rewards(GameCatalog data, ContentFinderCondition duty)
    {
        const string Source = "Allagan Tools (LuminaSupplemental)";
        var catalog = data.Supplemental;
        if (!catalog.HasDutyLoot)
            return new MissionRewards(false, null, "non disponible : les tables de butin d’Allagan Tools ne sont pas installées", null, null, null, null, null);

        var items = data.Sheet<Item>();
        var mounts = data.Sheet<Mount>();
        var minions = data.Sheet<Companion>();
        var found = catalog.LootFor(duty.RowId).Select(row => row.Item).Distinct()
            .Select(id => items.GetRowOrDefault(id)).Where(item => item is { Name.IsEmpty: false }).Select(item => item!.Value).ToArray();

        var mountRewards = new List<RewardItem>();
        var minionRewards = new List<RewardItem>();
        var orchestrions = new List<RewardItem>();
        var gear = new List<RewardItem>();
        var others = new List<RewardItem>();
        foreach (var item in found.OrderBy(item => item.Name.ExtractText(), StringComparer.OrdinalIgnoreCase))
        {
            var name = item.Name.ExtractText();
            var action = item.ItemAction.RowId > 0 ? item.ItemAction.ValueNullable : null;
            if (action is { Action.RowId: MountAction } mountAction)
                mountRewards.Add(new RewardItem(item.RowId, mounts.GetRowOrDefault(mountAction.Data[0])?.Singular.ExtractText() is { Length: > 0 } mount ? mount : name, name));
            else if (action is { Action.RowId: MinionAction } minionAction)
                minionRewards.Add(new RewardItem(item.RowId, minions.GetRowOrDefault(minionAction.Data[0])?.Singular.ExtractText() is { Length: > 0 } minion ? minion : name, name));
            else if (item.ItemUICategory.RowId == OrchestrionRollCategory)
                orchestrions.Add(new RewardItem(item.RowId, name));
            else if (item.EquipSlotCategory.RowId > 0)
                gear.Add(new RewardItem(item.RowId, name, null, (int)item.LevelItem.RowId));
            else
                others.Add(new RewardItem(item.RowId, name));
        }

        var levels = gear.Select(row => row.NiveauObjet).OfType<int>().Where(level => level > 0).ToArray();
        return new MissionRewards(true, Source, found.Length == 0 ? "aucun butin répertorié pour cette mission dans les tables" : null,
            [.. mountRewards], [.. minionRewards], [.. orchestrions],
            new RewardGear(gear.Count, levels.Length > 0 ? levels.Min() : null, levels.Length > 0 ? levels.Max() : null, [.. gear.Take(MaxRewards)]),
            new RewardGroup(others.Count, [.. others.Take(MaxRewards)]));
    }

    private static List<string> Text(MissionCard card)
    {
        string Tag(string key) => card.Provenances.GetValueOrDefault(key, "non lu");
        string Flag(bool? value) => value switch { true => "oui", false => "non", _ => "non lu" };
        var lines = new List<string>();
        var size = card.Taille.Total is { } total
            ? $"{total} joueur{(total > 1 ? "s" : "")}{(card.Taille.Tanks is { } t ? $" ({Plural(t, "tank")}, {Plural(card.Taille.Soigneurs ?? 0, "soigneur")}, {card.Taille.Dps} DPS)" : "")}"
            : "taille non lue";
        lines.Add($"{card.Nom} [#{card.Id}] — {card.Type.ToLowerInvariant()} · niv. {card.Niveau}{(card.NiveauObjet > 0 ? $" · niveau d’objet {card.NiveauObjet}" : "")} · {size} (calculé).");
        if (card.Extension is not null || card.Zone is not null)
            lines.Add($"Lieu : {string.Join(" · ", new[] { card.Extension, card.Zone }.OfType<string>())} (calculé).");
        lines.Add($"Débloquée : {Flag(card.Debloque)} ({Tag("debloque")}) · terminée : {Flag(card.Termine)} ({Tag("termine")}).");
        lines.Add(card.Renforts switch
        {
            true => $"Renforts PNJ : oui, {(card.RenfortsMode == "compagnons" ? "avec les compagnons de l’histoire" : "avec les renforts de mission")} (calculé).",
            false => "Renforts PNJ : non (calculé).",
            _ => "Renforts PNJ : sans objet pour ce type de contenu.",
        });
        if (card.Deblocage is { } unlock)
        {
            lines.Add($"Déblocage : {unlock.First.Text()} (calculé).");
            if (unlock.AutresQuetes is { Length: > 0 } others)
                lines.AddRange(others.Select(quest => $"  ou {quest.Text()}"));
        }
        else
            lines.Add($"Déblocage : non lu — {card.DeblocageRaison}.");
        lines.Add(card.Roulettes.Length > 0 ? $"Roulettes : {string.Join(" · ", card.Roulettes)} (calculé)." : "Roulettes : aucune (calculé).");
        var restrictions = card.Restrictions;
        var parts = new List<string>();
        if (restrictions.NiveauSynchronise is { } level)
            parts.Add($"niveau synchronisé à {level}");
        if (restrictions.NiveauObjetSynchronise is { } itemLevel)
            parts.Add($"niveau d’objet synchronisé à {itemLevel}");
        parts.Add(restrictions.DesyncAutorisee ? "désynchronisation autorisée en Sans restriction" : "désynchronisation indisponible");
        if (restrictions.ModeExplorateur)
            parts.Add("mode explorateur autorisé");
        if (restrictions.Jobs is { } jobs)
            parts.Add($"jobs : {jobs}");
        lines.Add($"Restrictions : {string.Join(" · ", parts)} (calculé).");

        var rewards = card.Recompenses;
        if (!rewards.Disponible)
        {
            lines.Add($"Récompenses : {rewards.Raison}.");
            return lines;
        }
        lines.Add($"Récompenses connues ({rewards.Source}) :");
        if (rewards.Raison is not null)
            lines.Add($"  {rewards.Raison}.");
        void Group(string label, RewardItem[]? items)
        {
            if (items is { Length: > 0 })
                lines.Add($"  {label} : {string.Join(", ", items.Select(item => item.Objet is null || item.Objet == item.Nom ? item.Nom : $"{item.Nom} ({item.Objet})"))}.");
        }
        Group("Montures", rewards.Montures);
        Group("Mascottes", rewards.Mascottes);
        Group("Orchestrions", rewards.Orchestrions);
        if (rewards.Equipement is { Nombre: > 0 } gear)
        {
            var span = gear.NiveauObjetMin is { } min && gear.NiveauObjetMax is { } max ? $", niveau d’objet {(min == max ? min : $"{min}-{max}")}" : "";
            lines.Add($"  Équipement : {gear.Nombre} pièce{(gear.Nombre > 1 ? "s" : "")}{span} :");
            lines.AddRange(gear.Objets.Take(8).Select(item => $"    - {item.Nom}{(item.NiveauObjet > 0 ? $" (niv. objet {item.NiveauObjet})" : "")}"));
            if (gear.Nombre > 8)
                lines.Add($"    … et {gear.Nombre - 8} autres : `--json`.");
        }
        if (rewards.Autres is { Nombre: > 0 } more)
            lines.Add($"  Autres : {more.Nombre} objet{(more.Nombre > 1 ? "s" : "")} — {string.Join(", ", more.Objets.Take(6).Select(item => item.Nom))}{(more.Nombre > 6 ? ", …" : "")}.");
        return lines;
    }

    private static string Plural(int count, string word) => $"{count} {word}{(count > 1 ? "s" : "")}";
}
