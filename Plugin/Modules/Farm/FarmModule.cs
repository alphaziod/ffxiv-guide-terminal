// `farm PLAN | farm stop | farm etat`: a farm session driven by a FarmPlan (see FarmPlan.cs): dungeon gear for the Grand
// Company expert delivery ("Sceaux +N") or a gil method ("Gils +N").
//
// Start: remembers the bags, the armoury and the gils as the start point (saved on disk), does the plan's opening on the game
// thread (duty finder + its "unrestricted party / level sync" boxes, crafting or gathering log, map flag: FarmReader.cs). The
// player always starts by hand: nothing here ever presses "Register". Obtained items (now - start) are valued like `nettoyage`
// does and coloured in the inventory and in the Grand Company expert delivery window. The bar entry is in FarmReader.cs.

using System.Runtime.CompilerServices;
using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

/// <summary>A duty found by name.</summary>
internal sealed record FarmDuty(uint Id, string Name, int Level, uint ContentType, bool Unrestricted);

internal sealed partial class FarmModule : IGuideModule
{
    private const uint DungeonType = 2;
    private const uint GilItem = 1;
    private static readonly string[] StopWords = ["stop", "arret", "arrete", "arreter", "fin", "off"];
    private static readonly string[] StateWords = ["etat", "statut", "status"];

    /// <summary>Choice made in Prepare (background thread) for ReadGame (game thread), keyed by the request object.</summary>
    private static readonly ConditionalWeakTable<GuideRequest, FarmChoice> Choices = new();

    /// <param name="Plan">The plan to start (a duty found by name becomes a seal plan).</param>
    /// <param name="Duty">The duty of a Mission plan.</param>
    /// <param name="RecipeId">Recipe row of a Recette plan (found in Prepare, off the game thread).</param>
    /// <param name="Others">Candidates when a duty name is ambiguous.</param>
    private sealed record FarmChoice(FarmPlan? Plan, FarmDuty? Duty, uint RecipeId, FarmDuty[] Others);

    public IReadOnlyCollection<string> Modes => ["farmdonjon"];

    internal enum Action { State, Stop, Start }

    internal static Action Parse(string query)
    {
        var word = QuestGraph.Normalize(query);
        return word.Length == 0 || StateWords.Contains(word) ? Action.State : StopWords.Contains(word) ? Action.Stop : Action.Start;
    }

    /// <summary>Seals held and the cap come from the Grand Company (Activities); stopping needs nothing from the game.</summary>
    public ModuleNeeds Needs(GuideRequest request) => Parse(request.Query) == Action.Stop ? ModuleNeeds.None : ModuleNeeds.Activities;

    public void Prepare(GameCatalog data, GuideRequest request)
    {
        if (Parse(request.Query) != Action.Start)
            return;
        Choices.AddOrUpdate(request, Resolve(data, request.Query));
    }

    /// <summary>A plan by id or name, else a duty by name (four languages) turned into a seal plan.</summary>
    private static FarmChoice Resolve(GameCatalog data, string query)
    {
        var plan = FarmPlans.Find(data, query);
        FarmDuty[] others = [];
        if (plan is null)
        {
            var picked = Pick(FindDuties(data, query));
            others = picked.Others;
            if (picked.Duty is { } duty)
                plan = new FarmPlan("", duty.Name, FarmCompteur.Sceaux, Ouvrir.Mission(duty.Id), null, FarmPlans.Doma.Etapes);
        }
        if (plan is null)
            return new(null, null, 0, others);
        FarmDuty? mission = null;
        if (plan.Ouverture.Type == FarmOuvertureType.Mission && data.Sheet<ContentFinderCondition>().GetRowOrDefault(plan.Ouverture.Id) is { } row)
            mission = new FarmDuty(row.RowId, row.Name.ExtractText(), row.ClassJobLevelRequired, row.ContentType.RowId, row.AllowUndersized);
        var recipe = plan.Ouverture.Type == FarmOuvertureType.Recette ? FarmPlans.RecipeFor(data, plan.Ouverture.Id) : 0;
        return new(plan, mission, recipe, []);
    }

    /// <summary>Duties whose name (French, English, German or Japanese) contains the query, best first.</summary>
    internal static FarmDuty[] FindDuties(GameCatalog data, string query)
    {
        var key = QuestGraph.Normalize(query);
        if (key.Length == 0)
            return [];
        var answer = data.Sheet<ContentFinderCondition>();
        var hits = new Dictionary<uint, (int Rank, ContentFinderCondition Duty)>();
        foreach (var language in new[] { Lumina.Data.Language.French, Lumina.Data.Language.English, Lumina.Data.Language.German, Lumina.Data.Language.Japanese })
        {
            if (data.SheetIn<ContentFinderCondition>(language) is not { } sheet)
                continue;
            foreach (var row in sheet)
            {
                if (row.RowId == 0 || row.Name.IsEmpty)
                    continue;
                var name = QuestGraph.Normalize(row.Name.ExtractText());
                if (!name.Contains(key, StringComparison.Ordinal))
                    continue;
                var rank = name == key ? 0 : name.StartsWith(key, StringComparison.Ordinal) ? 1 : 2;
                if (!hits.TryGetValue(row.RowId, out var known) || rank < known.Rank)
                    hits[row.RowId] = (rank, row);
            }
        }
        return hits.OrderBy(entry => entry.Value.Rank).ThenBy(entry => entry.Value.Duty.ContentType.RowId != DungeonType)
            .ThenBy(entry => entry.Key)
            .Select(entry => answer.GetRowOrDefault(entry.Key) is { } row
                ? new FarmDuty(row.RowId, row.Name.ExtractText(), row.ClassJobLevelRequired, row.ContentType.RowId, row.AllowUndersized)
                : null)
            .OfType<FarmDuty>().ToArray();
    }

    /// <summary>The duty to farm: the single match, else the only dungeon, else none (the answer lists the candidates).</summary>
    private static (FarmDuty? Duty, FarmDuty[] Others) Pick(FarmDuty[] found)
    {
        if (found.Length == 0)
            return (null, []);
        if (found.Length == 1)
            return (found[0], []);
        var dungeons = found.Where(duty => duty.ContentType == DungeonType).ToArray();
        return dungeons.Length == 1 ? (dungeons[0], []) : (null, found);
    }

    internal static FarmDuty? Choose(GameCatalog data, string query) => Pick(FindDuties(data, query)).Duty;

    /// <summary>The plan `farm QUERY` would start (null when nothing matches), for tests and tooling.</summary>
    internal static FarmPlan? PlanFor(GameCatalog data, string query) => Resolve(data, query).Plan;

    public GuideReply Run(ModuleContext context, GuideRequest request)
    {
        var key = context.Character.CharacterKey;
        if (key.Length == 0)
            return GuideReply.Error(Loc.T("Personnage non lu : attends qu’il soit chargé."));
        var directory = context.StorageDirectory;
        return Parse(request.Query) switch
        {
            Action.Stop => Stop(context, key, directory),
            Action.State => State(context, key, directory),
            _ => Start(context, request, key, directory),
        };
    }

    private GuideReply Start(ModuleContext context, GuideRequest request, string key, string? directory)
    {
        if (!Choices.TryGetValue(request, out var choice))
            choice = Resolve(context.Data, request.Query);
        if (choice.Plan is not { } plan)
        {
            if (choice.Others.Length == 0)
                return GuideReply.Error(Loc.F("Aucun plan de farm ni donjon ne correspond à « {0} » (essaie `farm doma`).", request.Query));
            var lines = new List<string> { Loc.F("Plusieurs missions correspondent à « {0} » : précise le nom.", request.Query) };
            lines.AddRange(choice.Others.Take(8).Select(other => Loc.F("  - {0} · niv. {1}", other.Name, other.Level)));
            return new GuideReply(false, lines);
        }
        var held = FarmCalc.Held(context.Character.Stacks);
        if (held.Length == 0)
            return GuideReply.Error(Loc.T("Inventaire non lu : attends que le personnage soit chargé."));

        var name = choice.Duty?.Name ?? Loc.T(plan.Nom);
        var known = FarmStore.GetActive(key, directory, context.Now, out _);
        var resumed = known is not null && known.PlanId == plan.Id && known.DutyId == (choice.Duty?.Id ?? 0);
        var (sealItem, cap) = Company(context);
        var session = resumed ? known! with { SealItem = sealItem, Cap = cap }
            : new FarmSession(choice.Duty?.Id ?? 0, name, context.Now, Loc.Lang, held, sealItem, cap, plan.Id, plan.Compteur,
                context.Character.InventoryCount(GilItem), plan.ObjetsCibles?.ToArray(),
                SealStart: sealItem == 0 ? -1 : context.Character.InventoryCount(sealItem),
                SealLast: sealItem == 0 ? -1 : context.Character.InventoryCount(sealItem),   // les sceaux gagnés = les hausses du solde
                LastChanged: context.Now, DayStart: FarmCalc.DayStart(context.Now));
        FarmStore.Put(key, session, directory);

        var lines2 = new List<string>();
        if (resumed)
            lines2.Add(Loc.F("Farm déjà en cours : {0} — point de départ conservé (`farm stop` puis `farm {1}` pour repartir de zéro).", name, plan.Id.Length > 0 ? plan.Id : request.Query));
        else
            lines2.Add(Loc.F("Mode farm : {0} — point de départ enregistré ({1} objet(s) dans les sacs et l’arsenal, {2} gils).", name,
                held.Sum(stack => stack.Quantity), FarmCalc.Number((int)session.GilStart)));
        var snapshot = context.SnapshotAs<FarmSnapshot>();
        lines2.AddRange(Setup(plan, choice, name, snapshot));
        var steps = plan.Etapes ?? [];
        if (steps.Count > 0)
        {
            lines2.Add(Loc.T("Pour aller vite :"));
            lines2.AddRange(steps.Select((step, index) => Loc.F("  {0}. {1}", index + 1, Loc.T(step))));
        }
        lines2.Add(Loc.T("Le plugin ne clique jamais à ta place (ni « S’inscrire », ni vente, ni livraison)."));
        lines2.Add(plan.Compteur == FarmCompteur.Gils
            ? Loc.T("Barre d’info du serveur (en bas à droite) : « Gils +N » = gils gagnés + valeur estimée des objets obtenus ; un clic dessus met l’affichage en pause ou le relance. `farm` = état · `farm stop` = arrêt.")
            : Loc.T("Barre d’info du serveur (en bas à droite) : « Sceaux +N » ; un clic dessus met l’affichage en pause ou le relance. Les objets obtenus se colorent en rouge dans l’inventaire et dans la livraison experte. `farm` = état · `farm stop` = arrêt."));
        var report = Current(context, session);
        HighlightPlan.Farm = report.Plan();
        return new GuideReply(true, lines2) { Data = Data(context, session, report, choice.Duty, snapshot) };
    }

    /// <summary>What was done in the game, and what the player must do by hand.</summary>
    private static IEnumerable<string> Setup(FarmPlan plan, FarmChoice choice, string name, FarmSnapshot? snapshot)
    {
        if (plan.Ouverture.Type == FarmOuvertureType.Aucune)
            yield break;
        var what = plan.Ouverture.Type switch
        {
            FarmOuvertureType.Mission => Loc.F("la fenêtre de mission sur {0}", name),
            FarmOuvertureType.Recette => Loc.T("le carnet de fabrication sur la recette"),
            FarmOuvertureType.Recolte => Loc.T("le carnet de récolte sur l’objet"),
            _ => Loc.T("la carte avec un drapeau sur le lieu"),
        };
        if (snapshot is null)
            yield return Loc.F("Pas ouvert (plugin sans accès au jeu) : ouvre toi-même {0}.", what);
        else if (snapshot.Opened)
            yield return Loc.F("Ouvert : {0}.", what);
        else
            yield return Loc.F("Pas ouvert ({0}) : ouvre toi-même {1}.", Loc.T(snapshot.Problem ?? "raison inconnue"), what);
        if (plan.Ouverture.Type != FarmOuvertureType.Mission || choice.Duty is not { } duty)
            yield break;
        if (!duty.Unrestricted)
        {
            yield return Loc.T("Ce donjon n’accepte pas « Groupe sans restriction » : pas de niveau 100 complet possible ici.");
            yield break;
        }
        if (snapshot is { Unrestricted: true, LevelSync: false })
            yield return Loc.T("Cases réglées par le plugin : « Groupe sans restriction » coché, « Synchronisation de niveau » décoché. Vérifie-les à l’écran avant de t’inscrire.");
        else
            yield return Loc.T("Cases à régler toi-même : coche « Groupe sans restriction » et décoche « Synchronisation de niveau » (mode niveau 100 complet).");
    }

    /// <summary>Every farm that can be started from the app menu: id, name, counter and quick steps.</summary>
    private static object[] Menu(ModuleContext context) => [.. FarmPlans.All(context.Data).Where(plan => plan.Illimite).Select(plan => (object)new
    {
        id = plan.Id,
        nom = Loc.T(plan.Nom),
        compteur = plan.Compteur == FarmCompteur.Sceaux ? "sceaux" : "gils",
        illimite = plan.Illimite,
        etapes = plan.Etapes?.Select(Loc.T).ToArray() ?? [],
    })];

    private GuideReply State(ModuleContext context, string key, string? directory)
    {
        if (FarmStore.GetActive(key, directory, context.Now, out var expired) is not { } session)
        {
            HighlightPlan.Farm = null;
            return new GuideReply(true, [expired
                ? Loc.T("Le farm précédent est terminé (plus de 6 h sans changement d’inventaire, ou nouveau jour de jeu) : barre d’info et surbrillance retirées.")
                : Loc.T("Aucun farm en cours. Lance `farm doma` (Château de Doma) pour mémoriser ton inventaire et ouvrir la mission.")])
            { Data = new { actif = false, expire = expired, plans = Menu(context) } };
        }
        var (sealItem, cap) = Company(context);
        if (sealItem != session.SealItem || cap != session.Cap)
            session = FarmStore.Update(key, directory, current => current with { SealItem = sealItem, Cap = cap }) ?? session;
        if (session.SealItem != 0)
        {
            var balance = context.Character.InventoryCount(session.SealItem);
            session = FarmStore.Update(key, directory, current => FarmCalc.AdvanceSeals(current, balance)) ?? session;
        }
        var report = Current(context, session);
        HighlightPlan.Farm = FarmStore.IsPaused(key) ? null : report.Plan();
        return new GuideReply(true, Summary(context, session, report, stopped: false)) { Data = Data(context, session, report, null, null) };
    }

    private GuideReply Stop(ModuleContext context, string key, string? directory)
    {
        if (FarmStore.Get(key, directory) is not { } session)
            return new GuideReply(true, [Loc.T("Aucun farm en cours.")]) { Data = new { actif = false, plans = Menu(context) } };
        var report = Current(context, session);
        FarmStore.Put(key, null, directory);
        HighlightPlan.Farm = null;
        var lines = Summary(context, session, report, stopped: true);
        lines.Add(Loc.T("Barre d’info et surbrillance du farm retirées."));
        return new GuideReply(true, lines) { Data = new { actif = false, arrete = true, total = Totals(report), plans = Menu(context) } };
    }

    private static (uint SealItem, int? Cap) Company(ModuleContext context)
    {
        var character = context.Character;
        if (character.GrandCompanyId is not ({ } company and >= 1 and <= 3) || character.GrandCompanyRank(company) is not { } rank)
            return (0, null);
        return (19 + company, CompagnieModule.SealStatus(context.Data, character, company, rank).Cap);
    }

    /// <summary>The obtained items since the start, valued; worn items are not counted. For a gil plan the market net prices
    /// are fetched here (background thread, cached by the market client) and kept for the bar, which never waits for them.</summary>
    private static FarmReport Current(ModuleContext context, FarmSession session)
    {
        var items = context.Data.Sheet<Item>();
        var sealsByLevel = NettoyageModule.SealsByLevel(context.Data.Sheet<GCSupplyDutyReward>());
        var gained = FarmCalc.Candidates(session, FarmCalc.Held(context.Character.Stacks), context.Character.EquippedItems.ToHashSet(),
            id => items.GetRowOrDefault(id), sealsByLevel, FarmCalc.DutyLevel(context.Data, session), context.SnapshotAs<FarmSnapshot>()?.GearsetItems);
        if (session.Counter == FarmCompteur.Gils)
            RefreshPrices(context, items, gained);
        return FarmCalc.Report(gained, id => items.GetRowOrDefault(id), sealsByLevel, FarmStore.Price);
    }

    private static void RefreshPrices(ModuleContext context, Lumina.Excel.ExcelSheet<Item> items, FarmStack[] gained)
    {
        var tradable = gained.Select(stack => stack.Item).Where(id => items.GetRowOrDefault(id) is { } row && TradeGuide.IsTradable(row)).Distinct().ToArray();
        if (context.Market is not { } market || tradable.Length == 0)
            return;
        try
        {
            var tax = market.TaxRate(context.Character.HomeWorldId).Rate;
            var net = new Dictionary<(uint Item, bool Hq), double>();
            foreach (var (item, price) in market.Prices(tradable, context.Character.HomeWorldId))
                if (price.Reliable && price.SellPrice is { } unit)
                    net[item] = unit * (1 - tax);
            FarmStore.SetPrices(net);
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or InvalidOperationException or System.Text.Json.JsonException)
        {
            // Universalis unreachable: the NPC prices are used.
        }
    }

    /// <summary>Gils gained since the start: gils held now minus at the start, plus the worth of what was obtained.</summary>
    internal static long GilsSince(FarmSession session, long gilsNow, FarmReport report) => gilsNow - session.GilStart + (long)Math.Round(report.Worth);

    private static object Totals(FarmReport report) => new
    {
        objets = report.Items, sceaux = report.Seals, objetsSceaux = report.SealItems, objetsPnj = report.SellItems, gilsPnj = Math.Round(report.Vendor),
        valeur = Math.Round(report.Worth),
    };

    private static List<string> Summary(ModuleContext context, FarmSession session, FarmReport report, bool stopped)
    {
        var minutes = Math.Max(0, (int)(context.Now - session.Started).TotalMinutes);
        var lines = new List<string> { Loc.F(stopped ? "Farm terminé : {0} · {1} min." : "Farm en cours : {0} · depuis {1} min.", session.DutyName, minutes) };
        if (session.Counter == FarmCompteur.Gils)
        {
            var now = context.Character.InventoryCount(GilItem);
            lines.Add(Loc.F("Gils depuis le départ : {0} (poche {1} + objets obtenus ≈ {2}).",
                FarmCalc.Signed(GilsSince(session, now, report)), FarmCalc.Signed(now - session.GilStart), Gil.Format(report.Worth)));
        }
        else
        {
            if (session.SealItem != 0)
                lines.Add(Loc.F("Sceaux gagnés pendant le farm : {0}.", FarmCalc.Signed(session.SealEarned)));
            lines.Add(Loc.F("Encore à livrer : {0} pièce(s) ≈ {1} sceaux (tout le set livrable du donjon, sacs et arsenal) · {2} objet(s) à vendre au PNJ ≈ {3}.",
                report.SealItems, FarmCalc.Number(report.Seals), report.SellItems, Gil.Format(report.Vendor)));
        }
        foreach (var line in report.Lines.Take(20))
            lines.Add(line.Target == "sceaux" ? Loc.F("  - {0}{1} ×{2} · ≈ {3} sceaux", line.Name, line.Hq ? " HQ" : "", line.Quantity, FarmCalc.Number(line.Seals))
                : line.Target == "vendre" ? Loc.F("  - {0}{1} ×{2} · ≈ {3}", line.Name, line.Hq ? " HQ" : "", line.Quantity, Gil.Format(line.Value))
                : Loc.F("  - {0}{1} ×{2} · ni livrable ni vendable (à vérifier)", line.Name, line.Hq ? " HQ" : "", line.Quantity));
        if (report.Lines.Count > 20)
            lines.Add(Loc.F("  … et {0} autres lignes.", report.Lines.Count - 20));
        if (CapText(context, session, report) is { } cap)
            lines.Add(cap);
        if (!stopped)
            lines.Add(Loc.T("Rouge en jeu : à livrer (livraison experte) ou à vendre. Le plugin ne livre et ne vend jamais : clique toi-même, ligne par ligne."));
        return lines;
    }
    /// <summary>Seals still allowed by the rank (cap minus held), when the Grand Company module knows both.</summary>
    private static string? CapText(ModuleContext context, FarmSession session, FarmReport report)
    {
        if (session.Counter != FarmCompteur.Sceaux || session.SealItem == 0 || session.Cap is not { } cap || context.Character.GrandCompanyId is not { } company
            || context.Character.GrandCompanyRank(company) is not { } rank
            || CompagnieModule.SealStatus(context.Data, context.Character, company, rank).Held is not { } held)
            return null;
        var left = Math.Max(0, cap - held);
        return report.Seals > left
            ? Loc.F("Plafond de sceaux : {0} / {1}, il en reste {2} de libres : {3} de ce farm seraient perdus tant que tu ne les dépenses pas.", FarmCalc.Number(held), FarmCalc.Number(cap), FarmCalc.Number(left), FarmCalc.Number(report.Seals - left))
            : Loc.F("Plafond de sceaux : {0} / {1}, il en reste {2} de libres.", FarmCalc.Number(held), FarmCalc.Number(cap), FarmCalc.Number(left));
    }

    private static object Data(ModuleContext context, FarmSession session, FarmReport report, FarmDuty? duty, FarmSnapshot? snapshot) => new
    {
        actif = true,
        plan = session.PlanId,
        compteur = session.Counter == FarmCompteur.Gils ? "gils" : "sceaux",
        donjon = new { id = session.DutyId, nom = session.DutyName },
        depuisMinutes = Math.Max(0, (int)(context.Now - session.Started).TotalMinutes),
        pause = FarmStore.IsPaused(context.Character.CharacterKey),
        sceauxGagnes = session.SealItem == 0 ? 0 : session.SealEarned,
        objets = report.Lines.Select(line => new
        {
            id = line.Id, nom = line.Name, hq = line.Hq, quantite = line.Quantity, sceaux = line.Seals, gilsPnj = Math.Round(line.Vendor), valeur = Math.Round(line.Value),
            cible = line.Target, rarete = line.Rarity,
        }).ToArray(),
        totaux = Totals(report),
        gils = session.Counter == FarmCompteur.Gils
            ? new { depart = session.GilStart, actuel = (long)context.Character.InventoryCount(GilItem), gagnes = GilsSince(session, context.Character.InventoryCount(GilItem), report) }
            : null,
        plafond = session.Cap,
        cases = snapshot is null ? null : new { ouvert = snapshot.Opened, sansRestriction = snapshot.Unrestricted, synchronisation = snapshot.LevelSync },
        sansRestrictionPossible = duty?.Unrestricted,
    };
}
