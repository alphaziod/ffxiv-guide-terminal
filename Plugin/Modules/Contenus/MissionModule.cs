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
            return GuideReply.Error(Loc.T("Indique le nom ou l’identifiant d’une mission : `mission Sastasha`, `mission 4`."));
        var index = MissionIndex.For(context.Data);
        var matches = FindMatches(index, query).ToArray();
        if (matches.Length == 0)
            return GuideReply.Error(Loc.F("Aucune mission ne correspond à « {0} ».", query));
        if (matches.Length > 1)
        {
            var shown = matches.Take(MaxMatches).Select(duty => new { id = duty.RowId, nom = duty.Name.ExtractText(),
                type = context.Data.Sheet<ContentType>().GetRowOrDefault(duty.ContentType.RowId)?.Name.ExtractText(), niveau = (int)duty.ClassJobLevelRequired }).ToArray();
            var lines = new List<string> { Loc.F("Plusieurs missions correspondent ({0}). Choisis un ID :", matches.Length) };
            lines.AddRange(shown.Select(row => Loc.F("  - {0} [#{1}] · {2} · niv. {3}", row.nom, row.id, row.type, row.niveau)));
            if (matches.Length > MaxMatches)
                lines.Add(Loc.F("  … et {0} autres : précise le nom.", matches.Length - MaxMatches));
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
                0 => Loc.T("quête de déblocage non répertoriée dans les données du jeu pour cette mission (aucun lien quête → mission dans les feuilles)"),
                _ => Loc.F("type de déblocage {0} non interprété par le guide", duty.UnlockType),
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

        return new MissionCard(duty.RowId, duty.Name.ExtractText(), type ?? Loc.T("type inconnu"), duty.ContentType.RowId,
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
            return new MissionRewards(false, null, Loc.T("non disponible : les tables de butin d’Allagan Tools ne sont pas installées"), null, null, null, null, null);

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
        return new MissionRewards(true, Source, found.Length == 0 ? Loc.T("aucun butin répertorié pour cette mission dans les tables") : null,
            [.. mountRewards], [.. minionRewards], [.. orchestrions],
            new RewardGear(gear.Count, levels.Length > 0 ? levels.Min() : null, levels.Length > 0 ? levels.Max() : null, [.. gear.Take(MaxRewards)]),
            new RewardGroup(others.Count, [.. others.Take(MaxRewards)]));
    }

    private static List<string> Text(MissionCard card)
    {
        string Tag(string key) => card.Provenances.GetValueOrDefault(key, "non lu");
        string Flag(bool? value) => value switch { true => Loc.T("oui"), false => Loc.T("non"), _ => Loc.T("non lu") };
        var lines = new List<string>();
        var size = card.Taille.Total is { } total
            ? (total > 1 ? Loc.F("{0} joueurs", total) : Loc.F("{0} joueur", total))
                + (card.Taille.Tanks is { } t ? Loc.F(" ({0}, {1}, {2} DPS)", Tanks(t), Healers(card.Taille.Soigneurs ?? 0), card.Taille.Dps) : "")
            : Loc.T("taille non lue");
        lines.Add(Loc.F("{0} [#{1}] — {2} · niv. {3}{4} · {5} (calculé).", card.Nom, card.Id, card.Type.ToLowerInvariant(), card.Niveau,
            card.NiveauObjet > 0 ? Loc.F(" · niveau d’objet {0}", card.NiveauObjet) : "", size));
        if (card.Extension is not null || card.Zone is not null)
            lines.Add(Loc.F("Lieu : {0} (calculé).", string.Join(" · ", new[] { card.Extension, card.Zone }.OfType<string>())));
        lines.Add(Loc.F("Débloquée : {0} ({1}) · terminée : {2} ({3}).", Flag(card.Debloque), Loc.T(Tag("debloque")), Flag(card.Termine), Loc.T(Tag("termine"))));
        lines.Add(card.Renforts switch
        {
            true => Loc.F("Renforts PNJ : oui, {0} (calculé).", card.RenfortsMode == "compagnons" ? Loc.T("avec les compagnons de l’histoire") : Loc.T("avec les renforts de mission")),
            false => Loc.T("Renforts PNJ : non (calculé)."),
            _ => Loc.T("Renforts PNJ : sans objet pour ce type de contenu."),
        });
        if (card.Deblocage is { } unlock)
        {
            lines.Add(Loc.F("Déblocage : {0} (calculé).", unlock.First.Text()));
            if (unlock.AutresQuetes is { Length: > 0 } others)
                lines.AddRange(others.Select(quest => Loc.F("  ou {0}", quest.Text())));
        }
        else
            lines.Add(Loc.F("Déblocage : non lu — {0}.", card.DeblocageRaison));
        lines.Add(card.Roulettes.Length > 0 ? Loc.F("Roulettes : {0} (calculé).", string.Join(" · ", card.Roulettes)) : Loc.T("Roulettes : aucune (calculé)."));
        var restrictions = card.Restrictions;
        var parts = new List<string>();
        if (restrictions.NiveauSynchronise is { } level)
            parts.Add(Loc.F("niveau synchronisé à {0}", level));
        if (restrictions.NiveauObjetSynchronise is { } itemLevel)
            parts.Add(Loc.F("niveau d’objet synchronisé à {0}", itemLevel));
        parts.Add(restrictions.DesyncAutorisee ? Loc.T("désynchronisation autorisée en Sans restriction") : Loc.T("désynchronisation indisponible"));
        if (restrictions.ModeExplorateur)
            parts.Add(Loc.T("mode explorateur autorisé"));
        if (restrictions.Jobs is { } jobs)
            parts.Add(Loc.F("jobs : {0}", jobs));
        lines.Add(Loc.F("Restrictions : {0} (calculé).", string.Join(" · ", parts)));

        var rewards = card.Recompenses;
        if (!rewards.Disponible)
        {
            lines.Add(Loc.F("Récompenses : {0}.", rewards.Raison));
            return lines;
        }
        lines.Add(Loc.F("Récompenses connues ({0}) :", rewards.Source));
        if (rewards.Raison is not null)
            lines.Add(Loc.F("  {0}.", rewards.Raison));
        void Group(string label, RewardItem[]? items)
        {
            if (items is { Length: > 0 })
                lines.Add(Loc.F("  {0} : {1}.", label, string.Join(", ", items.Select(item => item.Objet is null || item.Objet == item.Nom ? item.Nom : Loc.F("{0} ({1})", item.Nom, item.Objet)))));
        }
        Group(Loc.T("Montures"), rewards.Montures);
        Group(Loc.T("Mascottes"), rewards.Mascottes);
        Group(Loc.T("Orchestrions"), rewards.Orchestrions);
        if (rewards.Equipement is { Nombre: > 0 } gear)
        {
            var span = gear.NiveauObjetMin is { } min && gear.NiveauObjetMax is { } max
                ? Loc.F(", niveau d’objet {0}", min == max ? min.ToString() : $"{min}-{max}") : "";
            lines.Add(gear.Nombre > 1 ? Loc.F("  Équipement : {0} pièces{1} :", gear.Nombre, span) : Loc.F("  Équipement : {0} pièce{1} :", gear.Nombre, span));
            lines.AddRange(gear.Objets.Take(8).Select(item => Loc.F("    - {0}{1}", item.Nom, item.NiveauObjet > 0 ? Loc.F(" (niv. objet {0})", item.NiveauObjet) : "")));
            if (gear.Nombre > 8)
                lines.Add(Loc.F("    … et {0} autres : `--json`.", gear.Nombre - 8));
        }
        if (rewards.Autres is { Nombre: > 0 } more)
        {
            var names = string.Join(", ", more.Objets.Take(6).Select(item => item.Nom));
            var tail = more.Nombre > 6 ? ", …" : "";
            lines.Add(more.Nombre > 1 ? Loc.F("  Autres : {0} objets — {1}{2}.", more.Nombre, names, tail) : Loc.F("  Autres : {0} objet — {1}{2}.", more.Nombre, names, tail));
        }
        return lines;
    }

    private static string Tanks(int count) => count > 1 ? Loc.F("{0} tanks", count) : Loc.F("{0} tank", count);

    private static string Healers(int count) => count > 1 ? Loc.F("{0} soigneurs", count) : Loc.F("{0} soigneur", count);
}
