// `vendeur` (NPC gil shop vs market) and `farmgils` (filtered gil-making methods).

using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

internal sealed partial class EconomieModule
{
    private const int MaxVendors = 8;

    // ── vendeur ──────────────────────────────────────────────────────────────

    private GuideReply Vendor(ModuleContext context, GuideRequest request)
    {
        var (item, problem) = FindItem(context.Data, request.Query, Loc.T("Indique un objet : `ffxiv-guide vendeur NOM`."));
        if (problem is not null)
            return problem;
        var row = item!.Value;
        var name = row.Name.ExtractText();
        var index = context.Data.Sources;
        var rows = index.ShopItems[row.RowId].ToArray();
        if (rows.Length == 0)
            return new GuideReply(true, [Loc.F("{0} [#{1}] n’est vendu contre des gils par aucun PNJ (tables du jeu) : pas de comparaison possible avec le marché.", name, row.RowId),
                Loc.F("Il peut s’échanger contre une autre monnaie : `ffxiv-guide objet {0}`.", name)]) { Data = new { objet = row.RowId, nom = name, vendeurs = Array.Empty<object>() } };

        var npcPrice = (double)row.PriceMid;
        var lines = new List<string>();
        // Market side: lowest listing at home and on the data center, plus what it really sold for.
        double? homeMin = null, dcMin = null, sold = null;
        var marketNote = Loc.T("marché non consulté (Universalis indisponible dans cette session ou monde inconnu)");
        if (context.Market is { } market && context.Character.HomeWorldId != 0 && TradeGuide.IsTradable(row))
        {
            var prices = market.Prices([row.RowId], context.Character.HomeWorldId);
            if (prices.TryGetValue((row.RowId, false), out var price))
            {
                homeMin = price.WorldListing;
                dcMin = price.DcListing;
                sold = price.WorldAverage ?? price.WorldRecent;
                marketNote = Loc.T("prix du marché : Universalis");
            }
            else
                marketNote = Loc.T("aucun prix Universalis pour cet objet");
        }
        else if (!TradeGuide.IsTradable(row))
            marketNote = Loc.T("objet non échangeable au tableau des ventes : seul le PNJ le propose");

        string verdict;
        if (npcPrice <= 0)
            verdict = Loc.T("prix PNJ inconnu dans les tables");
        else if (homeMin is not { } listing && sold is not { })
            verdict = Loc.T("pas de prix de marché exploitable pour comparer");
        else
        {
            var reference = homeMin ?? sold!.Value;
            verdict = npcPrice < reference
                ? Loc.F("moins cher chez le PNJ : {0} contre {1} sur le marché (économie ≈ {2} l’unité)", Gil.Format(npcPrice), Gil.Format(reference), Gil.Format(reference - npcPrice))
                : Loc.F("pas plus cher au marché : {0} contre {1} chez le PNJ", Gil.Format(reference), Gil.Format(npcPrice));
            if (npcPrice < reference && sold is { } real && npcPrice < real)
                verdict += Loc.F(" — revendre l’achat PNJ au marché rapporterait ≈ {0} net l’unité (estimé, taxe {1} % par défaut)", Gil.Format(real * (1 - IMarket.DefaultTax) - npcPrice), Gil.Rate(IMarket.DefaultTax * 100));
        }
        lines.Add(Loc.F("Vendeur de {0} [#{1}] : prix PNJ {2} (calculé, tables du jeu) · {3}.", name, row.RowId, npcPrice > 0 ? Gil.Format(npcPrice) : Loc.T("inconnu"), verdict));
        lines.Add(Loc.F("Marché : plus bas sur {0} {1} · plus bas sur le centre {2} · dernier prix de vente moyen {3} ({4}).", WorldName(context), homeMin is { } min ? Gil.Format(min) : "—", dcMin is { } dc ? Gil.Format(dc) : "—", sold is { } s ? Gil.Format(s) : "—", marketNote));

        var locator = new Locator(context.Data);
        var names = context.Data.Sheet<ENpcResident>();
        var quests = context.Data.Sheet<Quest>();
        var shown = new List<object>();
        var seen = new HashSet<string>();
        lines.Add(Loc.T("Vendeurs (PNJ) :"));
        foreach (var shopRow in rows)
        {
            var conditions = new List<string>();
            foreach (var quest in shopRow.QuestRequired.Where(quest => quest.RowId > 0))
                conditions.Add(Loc.F("quête « {0} » ({1})", quests.GetRowOrDefault(quest.RowId)?.Name.ExtractText() ?? "#" + quest.RowId, context.Character.Completed(quest.RowId) ? Loc.T("terminée") : Loc.T("à terminer")));
            if (shopRow.AchievementRequired.RowId > 0)
                conditions.Add(Loc.F("haut fait #{0} (non vérifié)", shopRow.AchievementRequired.RowId));
            if (shopRow.StateRequired > 0)
                conditions.Add(Loc.F("condition de boutique #{0} (non vérifiée)", shopRow.StateRequired));
            foreach (var npc in index.NpcsByShop[shopRow.RowId].Distinct())
            {
                var person = names.GetRowOrDefault(npc)?.Singular.ExtractText();
                if (string.IsNullOrWhiteSpace(person))
                    continue;
                var level = index.NpcLevels[npc].FirstOrDefault();
                var where = level.RowId > 0 ? locator.Describe(level, person) : Loc.F("{0} — position non trouvée", person);
                if (!seen.Add(where ?? person) || shown.Count >= MaxVendors)
                    continue;
                lines.Add(Loc.F("  {0}{1}", where, conditions.Count > 0 ? Loc.F(" · conditions : {0}", string.Join(", ", conditions)) : Loc.T(" · aucune condition indiquée par les tables")));
                shown.Add(new { pnj = person, lieu = where, conditions });
            }
        }
        if (shown.Count == 0)
            lines.Add(Loc.T("  aucun PNJ positionné trouvé dans les tables pour cette boutique."));
        var total = rows.SelectMany(shopRow => index.NpcsByShop[shopRow.RowId]).Distinct().Count();
        if (total > MaxVendors)
            lines.Add(Loc.F("  … {0} autres vendeurs : `ffxiv-guide objet {1}`.", total - MaxVendors, name));
        lines.Add(Loc.F("Prix PNJ en qualité normale. Pour poser les vendeurs sur la carte du jeu : `ffxiv-guide carte objet {0}`.", name));
        return new GuideReply(true, lines)
        {
            Data = new { objet = row.RowId, nom = name, prixPnj = npcPrice, plusBasMonde = homeMin, plusBasCentre = dcMin, prixVenteMoyen = sold, verdict, vendeurs = shown },
        };
    }

    private static string WorldName(ModuleContext context) =>
        context.Data.Sheet<World>().GetRowOrDefault(context.Character.HomeWorldId)?.Name.ExtractText() ?? Loc.T("ton monde");

    // ── farmgils ─────────────────────────────────────────────────────────────

    /// <summary>How a gil method behaves; fixed facts about the game content, never about a character.</summary>
    private sealed record FarmTraits(string Nature, string Investment, int Difficulty, bool Craft, bool Solo, bool Luck, bool Desync);

    private static readonly Dictionary<string, FarmTraits> Traits = new()
    {
        ["chasse"] = new("garanti", "aucun", 2, false, true, false, false),
        ["approvisionnement"] = new("garanti", "objets à fabriquer ou récolter", 1, true, true, false, false),
        ["carte-recolte"] = new("hasard", "récolteur niveau requis", 1, false, true, true, false),
        ["servants"] = new("hasard", "servants et fonds pour les tâches", 1, false, true, true, false),
        ["mandats"] = new("garanti", "aucun", 1, false, true, false, false),
        ["livraisons"] = new("garanti", "objets à fabriquer ou récolter", 2, true, true, false, false),
        ["chasse-elite"] = new("garanti", "aucun", 3, false, false, false, false),
        ["journal-defis"] = new("garanti", "aucun", 2, false, false, false, false),
        ["escadron-prioritaire"] = new("garanti", "aucun", 1, false, true, false, false),
        ["role-recherche"] = new("garanti", "aucun", 2, false, false, false, false),
        ["cartes-possedees"] = new("hasard", "cartes au trésor en main, souvent un groupe", 3, false, false, true, false),
        ["alea"] = new("marché", "aucun", 2, false, true, false, false),
    };

    /// <summary>Methods that are not tracked activities; none has a figure the plugin could compute without guessing.</summary>
    private static readonly (string Name, FarmTraits Traits, string How, string Yield)[] ExtraMethods =
    [
        ("Arbitrage entre mondes", new("marché", "capital de départ (budget à choisir)", 2, false, true, false, false), "`ffxiv-guide arbitrage --budget MONTANT`", "chiffré par `arbitrage`, selon les prix du moment"),
        ("Revente de matériaux de récolte", new("marché", "récolteur niveau requis", 2, false, true, false, false), "`ffxiv-guide prix NOM` pour comparer, `liquidite NOM` pour la demande", "non chiffré : dépend de l’objet et de la demande"),
        ("Fabrication d’objets très demandés", new("marché", "matériaux (achetés ou récoltés)", 3, true, true, false, false), "`ffxiv-guide transfo NOM`", "chiffré par `transfo` selon les prix du moment"),
        ("Butin de donjons et de raids anciens en désynchronisé", new("hasard", "aucun", 2, false, true, true, true), "`ffxiv-guide butin BOSS` puis `liquidite NOM` pour vérifier la demande", "non chiffré : butin aléatoire"),
        ("Cartes au trésor et donjons de trésor déchiffrés en désynchronisé", new("hasard", "cartes au trésor", 3, false, false, true, true), "`ffxiv-guide activite cartes-possedees`", "non chiffré : butin aléatoire"),
    ];

    private GuideReply FarmGils(ModuleContext context, GuideRequest request)
    {
        if (context.Character.Activities is null)
            return GuideReply.Error(Loc.T("Les activités du personnage ne sont pas lisibles pour l’instant : attends que le personnage soit chargé."));
        var noCraft = request.Flag("sans-craft");
        var solo = request.Flag("solo");
        var noLuck = request.Flag("sans-luck");
        var desync = request.Flag("desync");

        var economy = new EconomyGuide(context.Data, context.Character, context.Market, context.Now, context.Zone);
        var guaranteed = economy.Guaranteed().ToDictionary(entry => entry.Key);
        var guide = new ActivityGuide(context.Data, context.Character, context.ActivityLog, context.Now, context.Zone);
        var catalog = ActivityCatalog.All(context.Data).Where(activity => activity.Goals.Contains("gils")).ToArray();

        var methods = new List<(string Name, FarmTraits Traits, string State, string Evidence, string Prerequisite, string Yield, string How, double PerHour)>();
        var locked = new List<string>();
        var roulettes = new List<Activity>();
        foreach (var activity in catalog)
        {
            var status = guide.Resolve(activity);
            if (activity.Key.StartsWith("roulette-", StringComparison.Ordinal))
            {
                if (status.State != ActivityState.Locked)
                    roulettes.Add(activity);
                continue;
            }
            if (!Traits.TryGetValue(activity.Key, out var traits))
                traits = new FarmTraits("garanti", "aucun", 2, false, true, false, false);
            if (status.State == ActivityState.Locked)
            {
                locked.Add(Loc.F("{0} ({1})", activity.Name, status.Unlock ?? status.Progress));
                continue;
            }
            var perHour = 0.0;
            var yield = Loc.F("non chiffré ({0})", activity.Gain);
            if (guaranteed.TryGetValue(activity.Key, out var fixedGain))
            {
                perHour = fixedGain.PerHour;
                yield = fixedGain.PerHour > 0 ? Loc.F("≈ {0}/h — hypothèse : {1}", Gil.Format(fixedGain.PerHour), fixedGain.Hypothesis) : fixedGain.Text.Split(" : ", 2).Last();
            }
            var prerequisite = status.Unlock is { } unlock ? unlock : status.Eligibility ?? Loc.T("aucun prérequis lu");
            methods.Add((activity.Name, traits, ActivityCatalog.Label(status.State), ActivityCatalog.Label(status.Evidence), prerequisite, yield, activity.HowTo, perHour));
        }
        if (roulettes.Count > 0)
            methods.Add((Loc.F("Missions aléatoires ({0} disponibles)", roulettes.Count), new FarmTraits("garanti", "aucun", 2, false, false, false, false), "à faire", "calculé",
                Loc.T("déblocage vérifié pour chaque roulette"), Loc.T("bonus de gils fixe par roulette et par jour (montant non publié par le client)"), Loc.T("Outil de mission, onglet missions aléatoires."), 0));
        foreach (var extra in ExtraMethods)
            methods.Add((Loc.T(extra.Name), extra.Traits, "à lancer", "calculé", Loc.T("niveau de job et déblocage non vérifiés ici"), Loc.T(extra.Yield), Loc.T(extra.How), 0));

        var kept = methods.Where(method => !(noCraft && method.Traits.Craft) && !(solo && !method.Traits.Solo) && !(noLuck && method.Traits.Luck) && !(desync && !method.Traits.Desync))
            .OrderBy(method => method.Traits.Nature == "garanti" ? 0 : method.Traits.Nature == "marché" ? 1 : 2).ThenByDescending(method => method.PerHour).ThenBy(method => method.Traits.Difficulty).ToArray();
        var filters = string.Join(" ", new[] { noCraft ? "--sans-craft" : null, solo ? "--solo" : null, noLuck ? "--sans-luck" : null, desync ? "--desync" : null }.OfType<string>());
        var lines = new List<string>
        {
            Loc.F("Gils · {0} piste(s){1} sur {2} (garanti = montant fixe du jeu, marché = dépend des prix, hasard = butin aléatoire).", kept.Length, filters.Length > 0 ? Loc.F(" avec {0}", filters) : "", methods.Count),
        };
        foreach (var method in kept.Take(25))
            lines.Add(Loc.F("  [{0}] {1} · {2} · investissement : {3} · difficulté {4} · rendement {5} · prérequis : {6} ({7}) · {8}", Loc.T(method.State), method.Name, Loc.T(method.Traits.Nature), Loc.T(method.Traits.Investment), Difficulty(method.Traits.Difficulty), method.Yield, method.Prerequisite, Loc.T(method.Evidence), method.How));
        if (kept.Length > 25)
            lines.Add(Loc.F("  … {0} autres pistes.", kept.Length - 25));
        if (kept.Length == 0)
            lines.Add(Loc.T("  aucune piste ne correspond à ces filtres."));
        if (locked.Count > 0)
            lines.Add(Loc.F("Pas encore disponibles ({0}) : {1}{2}", locked.Count, string.Join(" ; ", locked.Take(6)), locked.Count > 6 ? " …" : ""));
        lines.Add(Loc.T("Rendements estimés : seuls les montants fixes du jeu sont chiffrés ; pour le reste, `economie` et `arbitrage` donnent les chiffres du moment."));
        return new GuideReply(true, lines)
        {
            Data = new
            {
                filtres = new { sansCraft = noCraft, solo, sansLuck = noLuck, desync },
                pistes = kept.Select(method => new
                {
                    nom = method.Name, nature = method.Traits.Nature, etat = method.State, investissement = method.Traits.Investment, difficulte = method.Traits.Difficulty,
                    rendement = method.Yield, gilsParHeure = Math.Round(method.PerHour), prerequis = method.Prerequisite, fiabilite = method.Evidence,
                }),
                bloquees = locked,
            },
        };
    }

    private static string Difficulty(int level) => level switch { 1 => Loc.T("facile"), 2 => Loc.T("moyenne"), _ => Loc.T("élevée") };
}
