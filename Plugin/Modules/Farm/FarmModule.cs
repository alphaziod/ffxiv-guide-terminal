// `farm DONJON | farm stop | farm etat`: farm a duty's gear and hand it in at the Grand Company expert delivery.
//
// Start: remembers the bags and armoury as the start point (saved on disk), opens the duty finder on the duty and sets its
// "unrestricted party / level sync" boxes when the game exposes them (game thread: FarmReader.cs). The player always
// registers by hand: nothing here ever presses "Register". Obtained items (now - start) are valued like `nettoyage` does
// and coloured in the inventory and in the Grand Company expert delivery window. The bar entry is in FarmReader.cs.

using System.Runtime.CompilerServices;
using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

/// <summary>A duty found by name.</summary>
internal sealed record FarmDuty(uint Id, string Name, int Level, uint ContentType, bool Unrestricted);

internal sealed partial class FarmModule : IGuideModule
{
    private const uint DungeonType = 2;
    private static readonly string[] StopWords = ["stop", "arret", "arrete", "arreter", "fin", "off"];
    private static readonly string[] StateWords = ["etat", "statut", "status"];

    /// <summary>Duty chosen in Prepare (background thread) for ReadGame (game thread), keyed by the request object.</summary>
    private static readonly ConditionalWeakTable<GuideRequest, FarmChoice> Choices = new();

    private sealed record FarmChoice(FarmDuty? Duty, FarmDuty[] Others);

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
        var found = FindDuties(data, request.Query);
        Choices.AddOrUpdate(request, Pick(found, request.Query));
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
    private static FarmChoice Pick(FarmDuty[] found, string query)
    {
        if (found.Length == 0)
            return new(null, []);
        if (found.Length == 1)
            return new(found[0], []);
        var dungeons = found.Where(duty => duty.ContentType == DungeonType).ToArray();
        return dungeons.Length == 1 ? new(dungeons[0], []) : new(null, found);
    }

    internal static FarmDuty? Choose(GameCatalog data, string query) => Pick(FindDuties(data, query), query).Duty;

    public GuideReply Run(ModuleContext context, GuideRequest request)
    {
        var character = context.Character;
        var key = character.CharacterKey;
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
            choice = Pick(FindDuties(context.Data, request.Query), request.Query);
        if (choice.Duty is not { } duty)
        {
            if (choice.Others.Length == 0)
                return GuideReply.Error(Loc.F("Aucun donjon ne correspond à « {0} » (essaie `farm doma`).", request.Query));
            var lines = new List<string> { Loc.F("Plusieurs missions correspondent à « {0} » : précise le nom.", request.Query) };
            lines.AddRange(choice.Others.Take(8).Select(other => Loc.F("  - {0} · niv. {1}", other.Name, other.Level)));
            return new GuideReply(false, lines);
        }
        var held = FarmCalc.Held(context.Character.Stacks);
        if (held.Length == 0)
            return GuideReply.Error(Loc.T("Inventaire non lu : attends que le personnage soit chargé."));

        var known = FarmStore.Get(key, context.StorageDirectory);
        var resumed = known is not null && known.DutyId == duty.Id;
        var (sealItem, cap) = Company(context);
        var session = resumed ? known! with { SealItem = sealItem, Cap = cap }
            : new FarmSession(duty.Id, duty.Name, context.Now, Loc.Lang, held, sealItem, cap);
        FarmStore.Put(key, session, directory);

        var lines2 = new List<string>();
        if (resumed)
            lines2.Add(Loc.F("Farm déjà en cours sur {0} : point de départ conservé (`farm stop` puis `farm {0}` pour repartir de zéro).", duty.Name));
        else
            lines2.Add(Loc.F("Mode farm : {0} — point de départ enregistré ({1} objet(s) dans les sacs et l’arsenal).", duty.Name, held.Sum(stack => stack.Quantity)));
        var snapshot = context.SnapshotAs<FarmSnapshot>();
        lines2.AddRange(Setup(duty, snapshot));
        lines2.Add(Loc.T("Le plugin ne clique jamais sur « S’inscrire » : c’est à toi de lancer la recherche."));
        lines2.Add(Loc.T("Barre d’info du serveur (en bas à droite) : « Sceaux +N » ; un clic dessus met l’affichage en pause ou le relance. Les objets obtenus se colorent en rouge dans l’inventaire et dans la livraison experte. `farm` = état · `farm stop` = arrêt."));
        var report = Current(context, session);
        HighlightPlan.Farm = report.Plan();
        return new GuideReply(true, lines2) { Data = Data(context, session, report, duty, snapshot) };
    }

    /// <summary>What was done in the duty finder, and what the player must tick by hand.</summary>
    private static IEnumerable<string> Setup(FarmDuty duty, FarmSnapshot? snapshot)
    {
        if (snapshot is null)
            yield return Loc.F("Fenêtre de mission non ouverte (plugin sans accès au jeu) : ouvre l’outil de recherche de mission sur {0}.", duty.Name);
        else if (snapshot.Opened)
            yield return Loc.F("Fenêtre de mission ouverte sur {0}.", duty.Name);
        else
            yield return Loc.F("Fenêtre de mission non ouverte ({0}) : ouvre-la toi-même sur {1}.", snapshot.Problem ?? Loc.T("raison inconnue"), duty.Name);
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

    private GuideReply State(ModuleContext context, string key, string? directory)
    {
        if (FarmStore.Get(key, directory) is not { } session)
        {
            HighlightPlan.Farm = null;
            return new GuideReply(true, [Loc.T("Aucun farm en cours. Lance `farm doma` (Château de Doma) pour mémoriser ton inventaire et ouvrir la mission.")])
            { Data = new { actif = false } };
        }
        var (sealItem, cap) = Company(context);
        if (sealItem != session.SealItem || cap != session.Cap)
            FarmStore.Put(key, session = session with { SealItem = sealItem, Cap = cap }, directory);
        var report = Current(context, session);
        HighlightPlan.Farm = FarmStore.IsPaused(key) ? null : report.Plan();
        return new GuideReply(true, Summary(context, session, report, stopped: false)) { Data = Data(context, session, report, null, null) };
    }

    private GuideReply Stop(ModuleContext context, string key, string? directory)
    {
        if (FarmStore.Get(key, directory) is not { } session)
            return new GuideReply(true, [Loc.T("Aucun farm en cours.")]) { Data = new { actif = false } };
        var report = Current(context, session);
        FarmStore.Put(key, null, directory);
        HighlightPlan.Farm = null;
        var lines = Summary(context, session, report, stopped: true);
        lines.Add(Loc.T("Barre d’info et surbrillance du farm retirées."));
        return new GuideReply(true, lines) { Data = new { actif = false, arrete = true, total = Totals(report) } };
    }

    private static (uint SealItem, int? Cap) Company(ModuleContext context)
    {
        var character = context.Character;
        if (character.GrandCompanyId is not ({ } company and >= 1 and <= 3) || character.GrandCompanyRank(company) is not { } rank)
            return (0, null);
        return (19 + company, CompagnieModule.SealStatus(context.Data, character, company, rank).Cap);
    }

    /// <summary>The obtained items since the start, valued; worn items are not counted.</summary>
    private static FarmReport Current(ModuleContext context, FarmSession session)
    {
        var items = context.Data.Sheet<Item>();
        var gained = FarmCalc.Gained(session.Baseline, FarmCalc.Held(context.Character.Stacks), context.Character.EquippedItems.ToHashSet());
        return FarmCalc.Report(gained, id => items.GetRowOrDefault(id), NettoyageModule.SealsByLevel(context.Data.Sheet<GCSupplyDutyReward>()));
    }

    private static object Totals(FarmReport report) => new
    {
        objets = report.Items, sceaux = report.Seals, objetsSceaux = report.SealItems, objetsPnj = report.SellItems, gilsPnj = Math.Round(report.Vendor),
    };

    private static List<string> Summary(ModuleContext context, FarmSession session, FarmReport report, bool stopped)
    {
        var minutes = Math.Max(0, (int)(context.Now - session.Started).TotalMinutes);
        var lines = new List<string>
        {
            Loc.F(stopped ? "Farm terminé : {0} · {1} min." : "Farm en cours : {0} · depuis {1} min.", session.DutyName, minutes),
            Loc.F("Obtenu depuis le départ : {0} objet(s) · ≈ {1} sceaux de livraison experte ({2} objet(s)) · {3} objet(s) à vendre au PNJ ≈ {4}.",
                report.Items, FarmCalc.Number(report.Seals), report.SealItems, report.SellItems, Gil.Format(report.Vendor)),
        };
        foreach (var line in report.Lines.Take(20))
            lines.Add(line.Target == "sceaux" ? Loc.F("  - {0}{1} ×{2} · ≈ {3} sceaux", line.Name, line.Hq ? " HQ" : "", line.Quantity, FarmCalc.Number(line.Seals))
                : line.Target == "vendre" ? Loc.F("  - {0}{1} ×{2} · PNJ ≈ {3}", line.Name, line.Hq ? " HQ" : "", line.Quantity, Gil.Format(line.Vendor))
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
        if (session.SealItem == 0 || session.Cap is not { } cap || context.Character.GrandCompanyId is not { } company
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
        donjon = new { id = session.DutyId, nom = session.DutyName },
        depuisMinutes = Math.Max(0, (int)(context.Now - session.Started).TotalMinutes),
        pause = FarmStore.IsPaused(context.Character.CharacterKey),
        objets = report.Lines.Select(line => new
        {
            id = line.Id, nom = line.Name, hq = line.Hq, quantite = line.Quantity, sceaux = line.Seals, gilsPnj = Math.Round(line.Vendor), cible = line.Target, rarete = line.Rarity,
        }).ToArray(),
        totaux = Totals(report),
        plafond = session.Cap,
        cases = snapshot is null ? null : new { fenetre = snapshot.Opened, sansRestriction = snapshot.Unrestricted, synchronisation = snapshot.LevelSync },
        sansRestrictionPossible = duty?.Unrestricted,
    };
}
