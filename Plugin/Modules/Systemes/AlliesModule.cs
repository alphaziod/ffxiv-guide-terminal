// `allies [peuple]`: allied societies (beast tribes). Rank and points are read by the existing
// character reader (ICharacter.Reputation); quests, ranks, currencies and vendors come from the sheets.

using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

internal sealed class AlliesModule : IGuideModule
{
    /// <summary>The game lets a character take at most this many allied society quests per day (hypothesis shown to the player).</summary>
    private const int DailyQuestLimit = 12;

    public IReadOnlyCollection<string> Modes => ["allies"];

    public ModuleNeeds Needs(GuideRequest request) => ModuleNeeds.Quests | ModuleNeeds.Activities;

    public GuideReply Run(ModuleContext context, GuideRequest request)
    {
        var data = context.Data;
        var tribes = data.Sheet<BeastTribe>().Where(tribe => tribe.RowId > 0 && !tribe.Name.IsEmpty).OrderBy(tribe => tribe.DisplayOrder).ThenBy(tribe => tribe.RowId).ToArray();
        var query = QuestGraph.Normalize(request.Query);
        if (query.Length == 0)
            return Table(context, tribes);
        var matches = tribes.Where(tribe => QuestGraph.Normalize(tribe.Name.ExtractText()).Contains(query, StringComparison.Ordinal)
            || QuestGraph.Normalize(tribe.Plural.ExtractText()).Contains(query, StringComparison.Ordinal)).ToArray();
        if (matches.Length == 0)
            return GuideReply.Error(Loc.F("Aucun peuple allié ne correspond à « {0} ». Peuples : {1}.", request.Query, string.Join(", ", tribes.Select(tribe => tribe.Name.ExtractText()))));
        if (matches.Length > 1)
            return GuideReply.Error([Loc.T("Plusieurs peuples correspondent. Précise :"), .. matches.Select(tribe => $"  - {tribe.Name.ExtractText()}")]);
        return Detail(context, matches[0]);
    }

    private static string RankName(GameCatalog data, uint rank) =>
        data.Sheet<BeastReputationRank>().GetRowOrDefault(rank) is { } row && !row.Name.IsEmpty ? row.Name.ExtractText() : Loc.F("rang {0}", rank);

    private static int NeededForNext(GameCatalog data, BeastTribe tribe, int rank) =>
        rank >= tribe.MaxRank ? 0 : data.Sheet<BeastReputationRank>().GetRowOrDefault((uint)rank)?.RequiredReputation ?? 0;

    private GuideReply Table(ModuleContext context, BeastTribe[] tribes)
    {
        var data = context.Data;
        var snapshot = context.Character.Activities;
        var rows = new List<object>();
        var lines = new List<string>();
        var unlocked = 0;
        var maxed = 0;
        foreach (var tribe in tribes)
        {
            var reputation = context.Character.Reputation(tribe.RowId);
            var name = tribe.Name.ExtractText();
            if (reputation is not { } value)
            {
                lines.Add(Loc.F("  {0} — réputation non lue", name));
                rows.Add(new { id = tribe.RowId, nom = name, etat = "non lu" });
                continue;
            }
            if (value.Rank <= 0)
            {
                lines.Add(Loc.F("  {0} — pas encore débloqué (introduction : {1}) · détecté", name, IntroQuest(data, tribe)));
                rows.Add(new { id = tribe.RowId, nom = name, etat = "non débloqué" });
                continue;
            }
            unlocked++;
            var needed = NeededForNext(data, tribe, value.Rank);
            if (value.Rank >= tribe.MaxRank)
                maxed++;
            var progress = value.Rank >= tribe.MaxRank ? Loc.T("rang maximum") : Loc.F("{0}/{1} pts", value.Points, needed);
            var currency = tribe.CurrencyItem.RowId;
            var balance = snapshot is null ? Loc.T("monnaie non lue") : $"{SystemeText.ItemName(data, currency)} {Gil.Number(snapshot.Currencies.GetValueOrDefault(currency))}";
            lines.Add(Loc.F("  {0} — rang {1}/{2} ({3}) · {4} · {5} · détecté", name, value.Rank, tribe.MaxRank, RankName(data, (uint)value.Rank), progress, balance));
            rows.Add(new { id = tribe.RowId, nom = name, etat = value.Rank >= tribe.MaxRank ? "maximum" : "en cours", rang = value.Rank, rangMax = (int)tribe.MaxRank,
                points = value.Points, pointsRequis = needed, monnaie = SystemeText.ItemName(data, currency), solde = snapshot?.Currencies.GetValueOrDefault(currency) });
        }
        var header = new List<string>
        {
            Loc.F("Peuples alliés — {0} débloqués sur {1}, {2} au rang maximum.", unlocked, tribes.Length, maxed) +
            (snapshot?.TribeAllowances is { } left ? Loc.F(" Quêtes encore possibles aujourd’hui : {0} (tous peuples confondus, détecté).", left) : Loc.T(" Quêtes restantes du jour : non lues.")),
        };
        lines.Add(Loc.T("Détail d’un peuple : `ffxiv-guide allies NOM` (quêtes, estimation en jours, vendeurs)."));
        return new GuideReply(true, [.. header, .. lines]) { Data = new { peuples = rows, allocationsRestantes = snapshot?.TribeAllowances } };
    }

    private static string IntroQuest(GameCatalog data, BeastTribe tribe)
    {
        var quest = data.Sheet<Quest>().Where(row => row.BeastTribe.RowId == tribe.RowId && !row.IsRepeatable && row.BeastReputationRank.RowId == 0)
            .OrderBy(row => row.RowId).FirstOrDefault();
        return quest.RowId == 0 ? Loc.T("quête introuvable") : $"« {SystemeText.Clean(quest.Name.ExtractText())} » [#{quest.RowId}]";
    }

    private GuideReply Detail(ModuleContext context, BeastTribe tribe)
    {
        var data = context.Data;
        var character = context.Character;
        var name = tribe.Name.ExtractText();
        var lines = new List<string>();
        var quests = data.Sheet<Quest>().Where(row => row.BeastTribe.RowId == tribe.RowId && row.RowId >= 65_536).ToArray();
        var story = quests.Where(row => !row.IsRepeatable).OrderBy(row => row.BeastReputationRank.RowId).ThenBy(row => row.RowId).ToArray();
        var daily = quests.Where(row => row.IsRepeatable).ToArray();
        var doneStory = story.Count(row => character.Completed(row.RowId));
        var reputation = character.Reputation(tribe.RowId);

        object? estimate = null;
        if (reputation is not { } value)
            lines.Add(Loc.F("{0} — réputation non lue (rang et points indisponibles).", name));
        else if (value.Rank <= 0)
            lines.Add(Loc.F("{0} — pas encore débloqué · introduction : {1} · détecté.", name, new Locator(data).Quest(story.FirstOrDefault(row => row.BeastReputationRank.RowId == 0).RowId)));
        else
        {
            var maxRank = value.Rank >= tribe.MaxRank;
            var needed = NeededForNext(data, tribe, value.Rank);
            lines.Add(Loc.F("{0} — rang {1}/{2} ({3})", name, value.Rank, tribe.MaxRank, RankName(data, (uint)value.Rank)) +
                (maxRank ? Loc.T(" : rang maximum atteint.") : Loc.F(" · {0}/{1} points · prochain rang : {2}.", value.Points, needed, RankName(data, (uint)value.Rank + 1))) + Loc.T(" (détecté)"));
            if (!maxRank)
            {
                var missing = Math.Max(0, needed - value.Points);
                lines.Add(Loc.F("Points requis pour le rang suivant : {0} (il manque {1}) · calculé.", needed, missing));
                var rankUp = story.FirstOrDefault(row => row.BeastReputationRank.RowId == (uint)value.Rank && !character.Completed(row.RowId));
                if (rankUp.RowId != 0)
                    lines.Add(Loc.F("Quête de changement de rang : {0} (à faire une fois la jauge pleine).", new Locator(data).Quest(rankUp.RowId)));
                estimate = Estimate(lines, daily, value.Rank, missing, tribe);
            }
        }

        lines.Add(Loc.F("Quêtes uniques (introduction et changements de rang) : {0}/{1} faites · détecté.", doneStory, story.Length));
        var remaining = story.Where(row => !character.Completed(row.RowId)).ToArray();
        foreach (var quest in remaining.Take(8))
            lines.Add(Loc.F("  à faire : « {0} » [#{1}] · rang {2}", SystemeText.Clean(quest.Name.ExtractText()), quest.RowId, quest.BeastReputationRank.RowId));
        if (remaining.Length > 8)
            lines.Add("  " + SystemeText.More(remaining.Length - 8, Loc.F("`quete NOM` ou `suite \"{0}\"`", name)));
        lines.Add(Loc.F("Quêtes quotidiennes : {0} dans le jeu (répétables, jamais « faites » ; le jeu ne dit pas lesquelles ont été prises aujourd’hui).", daily.Length));
        lines.Add(character.Activities?.TribeAllowances is { } left
            ? Loc.F("Allocation du jour : {0} quête(s) encore possible(s), tous peuples alliés confondus · détecté.", left)
            : Loc.T("Allocation du jour : non lue."));

        var currency = tribe.CurrencyItem.RowId;
        var currencyName = SystemeText.ItemName(data, currency);
        int? balance = character.Activities is { } activities ? activities.Currencies.GetValueOrDefault(currency) : null;
        lines.Add(Loc.F("Monnaie : {0} — {1}.", currencyName, balance is { } held ? Loc.F("{0} en poche · détecté", Gil.Number(held)) : Loc.T("solde non lu")));
        var vendorRows = VendorLines(context, tribe, balance, out var vendors);
        lines.AddRange(vendorRows);

        return new GuideReply(true, lines)
        {
            Data = new
            {
                id = tribe.RowId, nom = name, rang = reputation?.Rank, rangMax = (int)tribe.MaxRank, points = reputation?.Points,
                pointsRequis = reputation is { } r ? NeededForNext(data, tribe, r.Rank) : (int?)null,
                quetesUniques = new { faites = doneStory, total = story.Length }, quetesQuotidiennes = daily.Length,
                allocationsRestantes = character.Activities?.TribeAllowances, estimation = estimate,
                monnaie = new { objet = currency, nom = currencyName, solde = balance }, vendeurs = vendors,
            },
        };
    }

    /// <summary>Days before the next rank, from the average points of the daily quests of the current rank.</summary>
    private static object? Estimate(List<string> lines, Quest[] daily, int rank, int missing, BeastTribe tribe)
    {
        var pool = daily.Where(row => row.BeastReputationRank.RowId == (uint)rank && row.ReputationReward > 0).ToArray();
        if (pool.Length == 0)
        {
            lines.Add(Loc.T("Estimation : impossible, aucune quête quotidienne de ce rang n’expose ses points dans les données."));
            return null;
        }
        var average = pool.Average(row => (double)row.ReputationReward);
        var perDay = Math.Min(DailyQuestLimit, pool.Length);
        var days = missing == 0 ? 0 : (int)Math.Ceiling(missing / (average * perDay));
        lines.Add(missing == 0
            ? Loc.T("Estimation : jauge pleine, il reste la quête de changement de rang · estimé.")
            : Loc.F("≈ {0} jour(s) avant le rang suivant · estimé. Hypothèse : {1} quêtes par jour ({2} quêtes de ce rang, plafond du jeu {3}), {4} points par quête (valeur de la feuille de quête, bonus éventuels non comptés).",
                days, perDay, pool.Length, DailyQuestLimit, Gil.Rate(average)));
        return new { jours = days, pointsParQuete = Math.Round(average, 1), quetesParJour = perDay, nature = "estimé" };
    }

    private static IEnumerable<string> VendorLines(ModuleContext context, BeastTribe tribe, int? balance, out List<object> vendors)
    {
        var data = context.Data;
        vendors = [];
        var lines = new List<string>();
        var npcs = NpcIndex.For(data);
        var currency = tribe.CurrencyItem.RowId;
        var shops = data.Sheet<SpecialShop>().Where(shop => shop.Item.Any(entry => entry.ItemCosts.Any(cost => cost.ItemCost.RowId == currency))).ToArray();
        foreach (var shop in shops)
        {
            var holders = npcs.NpcsOfShop(shop.RowId).Select(npcs.Describe).ToArray();
            var where = holders.Length == 0 ? Loc.T("vendeur non localisé dans les données") : string.Join(" ; ", holders.Select(h => h.Where ?? h.Name));
            lines.Add(Loc.F("Vendeur « {0} » : {1} · calculé.", shop.Name.ExtractText(), where));
            vendors.Add(new { boutique = shop.Name.ExtractText(), pnj = holders.Select(h => new { nom = h.Name, lieu = h.Where }) });
        }
        if (shops.Length == 0)
            lines.Add(Loc.T("Vendeur : aucune boutique trouvée pour cette monnaie."));
        var offers = EconomyGuide.Exchanges(data).ByCurrency[currency].ToArray();
        if (offers.Length > 0)
        {
            lines.Add(Loc.F("Achats possibles ({0}) :", offers.Length));
            foreach (var offer in offers.OrderByDescending(offer => offer.Cost).ThenBy(offer => offer.ItemId).Take(8))
                lines.Add($"  {SystemeText.ItemName(data, offer.ItemId)}{(offer.Quantity > 1 ? $" ×{offer.Quantity}" : "")} — {Gil.Number(offer.Cost)}" +
                    (balance is { } held ? held >= offer.Cost ? Loc.T(" · abordable") : Loc.F(" · il manque {0}", Gil.Number(offer.Cost - held)) : ""));
            if (offers.Length > 8)
                lines.Add("  " + SystemeText.More(offers.Length - 8, Loc.T("`objet NOM` pour une source précise")));
        }
        return lines;
    }
}
