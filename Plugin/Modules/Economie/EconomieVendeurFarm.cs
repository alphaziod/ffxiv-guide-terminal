// `vendeur` (NPC gil shop vs market) and `farmgils` (filtered gil-making methods).

using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

internal sealed partial class EconomieModule
{
    private const int MaxVendors = 8;

    // ── vendeur ──────────────────────────────────────────────────────────────

    private GuideReply Vendor(ModuleContext context, GuideRequest request)
    {
        var (item, problem) = FindItem(context.Data, request.Query, "Indique un objet : `ffxiv-guide vendeur NOM`.");
        if (problem is not null)
            return problem;
        var row = item!.Value;
        var name = row.Name.ExtractText();
        var index = context.Data.Sources;
        var rows = index.ShopItems[row.RowId].ToArray();
        if (rows.Length == 0)
            return new GuideReply(true, [$"{name} [#{row.RowId}] n’est vendu contre des gils par aucun PNJ (tables du jeu) : pas de comparaison possible avec le marché.",
                "Il peut s’échanger contre une autre monnaie : `ffxiv-guide objet " + name + "`."]) { Data = new { objet = row.RowId, nom = name, vendeurs = Array.Empty<object>() } };

        var npcPrice = (double)row.PriceMid;
        var lines = new List<string>();
        // Market side: lowest listing at home and on the data center, plus what it really sold for.
        double? homeMin = null, dcMin = null, sold = null;
        var marketNote = "marché non consulté (Universalis indisponible dans cette session ou monde inconnu)";
        if (context.Market is { } market && context.Character.HomeWorldId != 0 && TradeGuide.IsTradable(row))
        {
            var prices = market.Prices([row.RowId], context.Character.HomeWorldId);
            if (prices.TryGetValue((row.RowId, false), out var price))
            {
                homeMin = price.WorldListing;
                dcMin = price.DcListing;
                sold = price.WorldAverage ?? price.WorldRecent;
                marketNote = "prix du marché : Universalis";
            }
            else
                marketNote = "aucun prix Universalis pour cet objet";
        }
        else if (!TradeGuide.IsTradable(row))
            marketNote = "objet non échangeable au tableau des ventes : seul le PNJ le propose";

        string verdict;
        if (npcPrice <= 0)
            verdict = "prix PNJ inconnu dans les tables";
        else if (homeMin is not { } listing && sold is not { })
            verdict = "pas de prix de marché exploitable pour comparer";
        else
        {
            var reference = homeMin ?? sold!.Value;
            verdict = npcPrice < reference
                ? $"moins cher chez le PNJ : {Gil.Format(npcPrice)} contre {Gil.Format(reference)} sur le marché (économie ≈ {Gil.Format(reference - npcPrice)} l’unité)"
                : $"pas plus cher au marché : {Gil.Format(reference)} contre {Gil.Format(npcPrice)} chez le PNJ";
            if (npcPrice < reference && sold is { } real && npcPrice < real)
                verdict += $" — revendre l’achat PNJ au marché rapporterait ≈ {Gil.Format(real * (1 - IMarket.DefaultTax) - npcPrice)} net l’unité (estimé, taxe {Gil.Rate(IMarket.DefaultTax * 100)} % par défaut)";
        }
        lines.Add($"Vendeur de {name} [#{row.RowId}] : prix PNJ {(npcPrice > 0 ? Gil.Format(npcPrice) : "inconnu")} (calculé, tables du jeu) · {verdict}.");
        lines.Add($"Marché : plus bas sur {WorldName(context)} {(homeMin is { } min ? Gil.Format(min) : "—")} · plus bas sur le centre {(dcMin is { } dc ? Gil.Format(dc) : "—")} · dernier prix de vente moyen {(sold is { } s ? Gil.Format(s) : "—")} ({marketNote}).");

        var locator = new Locator(context.Data);
        var names = context.Data.Sheet<ENpcResident>();
        var quests = context.Data.Sheet<Quest>();
        var shown = new List<object>();
        var seen = new HashSet<string>();
        lines.Add("Vendeurs (PNJ) :");
        foreach (var shopRow in rows)
        {
            var conditions = new List<string>();
            foreach (var quest in shopRow.QuestRequired.Where(quest => quest.RowId > 0))
                conditions.Add($"quête « {quests.GetRowOrDefault(quest.RowId)?.Name.ExtractText() ?? "#" + quest.RowId} » ({(context.Character.Completed(quest.RowId) ? "terminée" : "à terminer")})");
            if (shopRow.AchievementRequired.RowId > 0)
                conditions.Add($"haut fait #{shopRow.AchievementRequired.RowId} (non vérifié)");
            if (shopRow.StateRequired > 0)
                conditions.Add($"condition de boutique #{shopRow.StateRequired} (non vérifiée)");
            foreach (var npc in index.NpcsByShop[shopRow.RowId].Distinct())
            {
                var person = names.GetRowOrDefault(npc)?.Singular.ExtractText();
                if (string.IsNullOrWhiteSpace(person))
                    continue;
                var level = index.NpcLevels[npc].FirstOrDefault();
                var where = level.RowId > 0 ? locator.Describe(level, person) : $"{person} — position non trouvée";
                if (!seen.Add(where ?? person) || shown.Count >= MaxVendors)
                    continue;
                lines.Add($"  {where}{(conditions.Count > 0 ? $" · conditions : {string.Join(", ", conditions)}" : " · aucune condition indiquée par les tables")}");
                shown.Add(new { pnj = person, lieu = where, conditions });
            }
        }
        if (shown.Count == 0)
            lines.Add("  aucun PNJ positionné trouvé dans les tables pour cette boutique.");
        var total = rows.SelectMany(shopRow => index.NpcsByShop[shopRow.RowId]).Distinct().Count();
        if (total > MaxVendors)
            lines.Add($"  … {total - MaxVendors} autres vendeurs : `ffxiv-guide objet {name}`.");
        lines.Add("Prix PNJ en qualité normale. Pour poser les vendeurs sur la carte du jeu : `ffxiv-guide carte objet " + name + "`.");
        return new GuideReply(true, lines)
        {
            Data = new { objet = row.RowId, nom = name, prixPnj = npcPrice, plusBasMonde = homeMin, plusBasCentre = dcMin, prixVenteMoyen = sold, verdict, vendeurs = shown },
        };
    }

    private static string WorldName(ModuleContext context) =>
        context.Data.Sheet<World>().GetRowOrDefault(context.Character.HomeWorldId)?.Name.ExtractText() ?? "ton monde";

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
            return GuideReply.Error("Les activités du personnage ne sont pas lisibles pour l’instant : attends que le personnage soit chargé.");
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
                locked.Add($"{activity.Name} ({status.Unlock ?? status.Progress})");
                continue;
            }
            var perHour = 0.0;
            var yield = $"non chiffré ({activity.Gain})";
            if (guaranteed.TryGetValue(activity.Key, out var fixedGain))
            {
                perHour = fixedGain.PerHour;
                yield = fixedGain.PerHour > 0 ? $"≈ {Gil.Format(fixedGain.PerHour)}/h — hypothèse : {fixedGain.Hypothesis}" : fixedGain.Text.Split(" : ", 2).Last();
            }
            var prerequisite = status.Unlock is { } unlock ? unlock : status.Eligibility ?? "aucun prérequis lu";
            methods.Add((activity.Name, traits, ActivityCatalog.Label(status.State), ActivityCatalog.Label(status.Evidence), prerequisite, yield, activity.HowTo, perHour));
        }
        if (roulettes.Count > 0)
            methods.Add(($"Missions aléatoires ({roulettes.Count} disponibles)", new FarmTraits("garanti", "aucun", 2, false, false, false, false), "à faire", "calculé",
                "déblocage vérifié pour chaque roulette", "bonus de gils fixe par roulette et par jour (montant non publié par le client)", "Outil de mission, onglet missions aléatoires.", 0));
        foreach (var extra in ExtraMethods)
            methods.Add((extra.Name, extra.Traits, "à lancer", "calculé", "niveau de job et déblocage non vérifiés ici", extra.Yield, extra.How, 0));

        var kept = methods.Where(method => !(noCraft && method.Traits.Craft) && !(solo && !method.Traits.Solo) && !(noLuck && method.Traits.Luck) && !(desync && !method.Traits.Desync))
            .OrderBy(method => method.Traits.Nature == "garanti" ? 0 : method.Traits.Nature == "marché" ? 1 : 2).ThenByDescending(method => method.PerHour).ThenBy(method => method.Traits.Difficulty).ToArray();
        var filters = string.Join(" ", new[] { noCraft ? "--sans-craft" : null, solo ? "--solo" : null, noLuck ? "--sans-luck" : null, desync ? "--desync" : null }.OfType<string>());
        var lines = new List<string>
        {
            $"Gils · {kept.Length} piste(s){(filters.Length > 0 ? $" avec {filters}" : "")} sur {methods.Count} (garanti = montant fixe du jeu, marché = dépend des prix, hasard = butin aléatoire).",
        };
        foreach (var method in kept.Take(25))
            lines.Add($"  [{method.State}] {method.Name} · {method.Traits.Nature} · investissement : {method.Traits.Investment} · difficulté {Difficulty(method.Traits.Difficulty)} · rendement {method.Yield} · prérequis : {method.Prerequisite} ({method.Evidence}) · {method.How}");
        if (kept.Length > 25)
            lines.Add($"  … {kept.Length - 25} autres pistes.");
        if (kept.Length == 0)
            lines.Add("  aucune piste ne correspond à ces filtres.");
        if (locked.Count > 0)
            lines.Add($"Pas encore disponibles ({locked.Count}) : {string.Join(" ; ", locked.Take(6))}{(locked.Count > 6 ? " …" : "")}");
        lines.Add("Rendements estimés : seuls les montants fixes du jeu sont chiffrés ; pour le reste, `economie` et `arbitrage` donnent les chiffres du moment.");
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

    private static string Difficulty(int level) => level switch { 1 => "facile", 2 => "moyenne", _ => "élevée" };
}
