// Economy commands: `monnaies` (every currency, zero balances included), `gils` (quick view)
// and `economie` (currency conversions into sellable items, net gains after tax, gil per hour
// with stated assumptions, financial goal). Market figures come from Universalis.

using System.Globalization;
using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

/// <summary>An exchange of a currency for an item at a vendor.</summary>
internal sealed record Exchange(uint Currency, uint ItemId, int Cost, int Quantity, string Vendor)
{
    /// <summary>Quest that opens this trade at the shop (0 = none given by the sheet).</summary>
    internal uint UnlockQuest { get; init; }

    /// <summary>True for a festival shop (seasonal event): not counted as an accessible vendor.</summary>
    internal bool Seasonal { get; init; }

    /// <summary>Grand Company rank needed to buy at the quartermaster (0 for every other shop).</summary>
    internal int RequiredRank { get; init; }
}

/// <summary>
/// One line of a shop with every cost and every item received (multi-item trades included), for the
/// `objet`, `equipement` and `monnaie` relations. <see cref="ShopId"/> is the SpecialShop row, or the
/// GCShop row (1441792 + company) for Grand Company seals.
/// </summary>
internal sealed record ShopTrade(uint ShopId, string Shop, IReadOnlyList<(uint Item, int Quantity)> Costs,
    IReadOnlyList<(uint Item, int Quantity)> Gets, uint UnlockQuest, bool Seasonal);

/// <summary>Every currency → item exchange of the game (special shops and Grand Company seals).</summary>
internal sealed class ExchangeIndex
{
    /// <summary>SpecialShop.UseCurrencyType for which small cost ids are tomestone categories.</summary>
    private const byte TomestoneCurrency = 16;

    /// <summary>GCShop rows are 1441792 + company (1 = Maelstrom, 2 = Twin Adder, 3 = Immortal Flames).</summary>
    internal const uint GrandCompanyShop = 1_441_792;

    internal ILookup<uint, Exchange> ByCurrency { get; }

    /// <summary>All shop lines, whatever the number of costs and items (ByCurrency keeps only the simple ones).</summary>
    internal IReadOnlyList<ShopTrade> Trades { get; }

    /// <summary>Shop lines per item received.</summary>
    internal ILookup<uint, ShopTrade> TradesByGet => tradesByGet ??= Trades.SelectMany(trade => trade.Gets.Select(get => (get.Item, trade))).ToLookup(pair => pair.Item, pair => pair.trade);

    /// <summary>Shop lines per item paid.</summary>
    internal ILookup<uint, ShopTrade> TradesByCost => tradesByCost ??= Trades.SelectMany(trade => trade.Costs.Select(cost => (cost.Item, trade))).ToLookup(pair => pair.Item, pair => pair.trade);

    private ILookup<uint, ShopTrade>? tradesByGet, tradesByCost;

    /// <summary>
    /// Real items paid for a shop line, or null when one cost cannot be resolved (the line is then left out of
    /// <see cref="Trades"/> rather than shown with a wrong price). A raw id of 10 or more is an item. Below 10:
    /// type 16 shops use the current tomestone of that category; in type 2 shops 1 is gil; other small ids are a
    /// tomestone slot of the era, read from the shop name when it is named after a tomestone (plural), else unknown.
    /// </summary>
    private static IReadOnlyList<(uint Item, int Quantity)>? ResolveCosts(SpecialShop shop, IEnumerable<(uint Raw, uint Quantity)> costs,
        Dictionary<uint, uint> tomestoneByCategory, (uint Id, string Name)[] tomestoneNames)
    {
        var resolved = new List<(uint Item, int Quantity)>();
        foreach (var (raw, quantity) in costs)
        {
            uint item;
            if (raw >= 10)
                item = raw;
            else if (shop.UseCurrencyType == TomestoneCurrency)
                item = tomestoneByCategory.GetValueOrDefault(raw);
            else if (raw == 1 && shop.UseCurrencyType == 2)
                item = 1;
            else
            {
                var name = QuestGraph.Normalize(shop.Name.ExtractText());
                var named = tomestoneNames.Where(entry => name.StartsWith(entry.Name + "s", StringComparison.Ordinal)).ToArray();
                item = named.Length == 1 && raw <= 4 && shop.UseCurrencyType is 4 or 2 ? named[0].Id : 0;
            }
            if (item == 0)
                return null;
            resolved.Add((item, (int)quantity));
        }
        return resolved;
    }

    internal ExchangeIndex(GameCatalog data)
    {
        var exchanges = new List<Exchange>();
        var trades = new List<ShopTrade>();
        var tomestoneByCategory = data.Sheet<TomestonesItem>().Where(row => row.Item.RowId > 0 && row.Tomestones.RowId > 0)
            .GroupBy(row => row.Tomestones.RowId).ToDictionary(group => group.Key, group => group.First().Item.RowId);
        // Tomestone items by normalised name, to read old shops named after their tomestone ("Mémoquartz allagois poétiques").
        var tomestoneNames = data.Sheet<TomestonesItem>().Where(row => row.Item.RowId > 0).Select(row => row.Item.RowId).Distinct()
            .Select(id => (Id: id, Name: QuestGraph.Normalize(data.Sheet<Item>().GetRowOrDefault(id)?.Name.ExtractText() ?? ""))).Where(entry => entry.Name.Length > 0).ToArray();
        foreach (var shop in data.Sheet<SpecialShop>())
        {
            var vendor = shop.Name.ExtractText();
            foreach (var entry in shop.Item)
            {
                var costs = entry.ItemCosts.Where(cost => cost.ItemCost.RowId > 0 && cost.CurrencyCost > 0).ToArray();
                var gets = entry.ReceiveItems.Where(get => get.Item.RowId > 0 && get.ReceiveCount > 0).ToArray();
                if (costs.Length > 0 && gets.Length > 0 && ResolveCosts(shop, costs.Select(cost => (cost.ItemCost.RowId, cost.CurrencyCost)), tomestoneByCategory, tomestoneNames) is { } resolved)
                    trades.Add(new ShopTrade(shop.RowId, vendor, resolved,
                        [.. gets.Select(get => (Item: get.Item.RowId, Quantity: (int)get.ReceiveCount))],
                        entry.Quest.RowId >= 65_536 && data.Sheet<Quest>().GetRowOrDefault(entry.Quest.RowId) is { Name.IsEmpty: false } ? entry.Quest.RowId : 0,
                        shop.RequiredFestivalPhase > 0));
                // Only simple trades: one currency for one item.
                if (costs.Length != 1 || gets.Length != 1)
                    continue;
                var cost = costs[0].ItemCost.RowId;
                if (shop.UseCurrencyType == TomestoneCurrency && cost < 10)
                    cost = tomestoneByCategory.GetValueOrDefault(cost);
                if (cost > 0)
                    exchanges.Add(new Exchange(cost, gets[0].Item.RowId, (int)costs[0].CurrencyCost, (int)gets[0].ReceiveCount, vendor)
                    {
                        // Old quest rows (below 65 536) are not tracked by the guide: an unverifiable condition never blocks a shop.
                        UnlockQuest = entry.Quest.RowId >= 65_536 && data.Sheet<Quest>().GetRowOrDefault(entry.Quest.RowId) is { Name.IsEmpty: false } ? entry.Quest.RowId : 0,
                        Seasonal = shop.RequiredFestivalPhase > 0,
                    });
            }
        }
        // Grand Company seals: one row per company and rank tier; the seal item depends on the company.
        foreach (var row in data.Subrows<GCScripShopItem>())
            if (row.Item.RowId > 0 && row.CostGCSeals > 0 && data.Sheet<GCScripShopCategory>().GetRowOrDefault(row.RowId) is { } category
                && category.GrandCompany.RowId is >= 1 and <= 3)
            {
                var quartermaster = Loc.F("intendant de compagnie (grade {0} requis)", row.RequiredGrandCompanyRank.RowId);
                exchanges.Add(new Exchange(19 + category.GrandCompany.RowId, row.Item.RowId, (int)row.CostGCSeals, 1, quartermaster)
                    { RequiredRank = (int)row.RequiredGrandCompanyRank.RowId });
                trades.Add(new ShopTrade(GrandCompanyShop + category.GrandCompany.RowId, quartermaster,
                    [(19 + category.GrandCompany.RowId, (int)row.CostGCSeals)], [(row.Item.RowId, 1)], 0, false));
            }
        ByCurrency = exchanges.Distinct().ToLookup(exchange => exchange.Currency);
        Trades = trades;
    }
}

internal sealed class EconomyGuide(GameCatalog data, ICharacter character, IMarket? market, DateTimeOffset now, TimeZoneInfo zone)
{
    private static readonly CultureInfo French = CultureInfo.GetCultureInfo("fr-FR");
    private static ExchangeIndex? exchanges;
    private static Lumina.Data.Language exchangesLanguage;
    private const double MinimumVelocity = 0.3;
    /// <summary>Safety cap only: candidates are priced on the market before the best ones are kept (the NPC price is no proxy for the market).</summary>
    private const int CandidatesPerCurrency = 500;

    /// <summary>Hypothesis used for the bicolor gem rate (stated to the player).</summary>
    private const int GemsPerHour = 100;

    private ActivitySnapshot Snapshot => character.Activities!;

    /// <summary>The exchange index; rebuilt when the answer language changes (shop names come from the game sheets).</summary>
    internal static ExchangeIndex Exchanges(GameCatalog data)
    {
        if (exchanges is null || exchangesLanguage != Loc.GameLanguage)
        {
            exchangesLanguage = Loc.GameLanguage;
            exchanges = new ExchangeIndex(data);
        }
        return exchanges;
    }

    // ── monnaies ─────────────────────────────────────────────────────────────

    internal GuideReply Currencies(bool includeEmpty)
    {
        if (character.Activities is null)
            return GuideReply.Error(Loc.T("Le portefeuille n’est pas lisible pour l’instant : attends que le personnage soit chargé."));
        var rows = AllCurrencies().ToArray();
        var held = rows.Where(row => row.Amount > 0).ToArray();
        var empty = rows.Where(row => row.Amount == 0).ToArray();
        var lines = new List<string> { Loc.F("Monnaies — {0} avec un solde, {1} à zéro (quantité / plafond) :", held.Length, empty.Length) };
        foreach (var row in held)
            lines.Add($"  {row.Name} : {Gil.Number(row.Amount)}{(row.Cap > 1 ? $" / {Gil.Number(row.Cap)}" : "")}"
                + (row.Cap > 1 && row.Amount >= 0.9 * row.Cap ? Loc.T(" — presque au plafond, à dépenser") : ""));
        if (Snapshot.WeeklyTomestones is { } weekly && Snapshot.WeeklyTomestoneLimit is > 0)
            lines.Add(Loc.F("Plafond hebdomadaire : {0}/{1} {2} (remise à zéro {3}).", weekly, Snapshot.WeeklyTomestoneLimit, Name(Snapshot.LimitedTomestoneItem ?? 0),
                ResetClock.Format(ResetClock.Period(ResetKind.Weekly, now)!.Value.End, now, zone)));
        if (includeEmpty)
            lines.Add(Loc.F("À zéro : {0}.", string.Join(", ", empty.Select(row => row.Name))));
        else if (empty.Length > 0)
            lines.Add(Loc.F("{0} monnaies à zéro : `ffxiv-guide monnaies toutes` pour les lister.", empty.Length));
        return new GuideReply(true, lines)
        {
            Data = rows.Select(row => new { objet = row.Id, nom = row.Name, quantite = row.Amount, plafond = row.Cap }).ToArray(),
        };
    }

    private IEnumerable<(uint Id, string Name, int Amount, int Cap)> AllCurrencies()
    {
        var items = data.Sheet<Item>();
        var known = ActivityCatalog.CurrencyItems(data).Select(item => item.RowId).ToHashSet();
        foreach (var id in known.Union(Snapshot.Currencies.Keys).Distinct())
            if (items.GetRowOrDefault(id) is { } item && !item.Name.IsEmpty)
            {
                var cap = id is 20 or 21 or 22 && Snapshot.GrandCompanySealCap is > 0 ? Snapshot.GrandCompanySealCap!.Value : (int)item.StackSize;
                yield return (id, item.Name.ExtractText(), Snapshot.Currencies.GetValueOrDefault(id), cap);
            }
    }

    private string Name(uint itemId) => data.Sheet<Item>().GetRowOrDefault(itemId)?.Name.ExtractText() ?? $"#{itemId}";

    // ── gils ─────────────────────────────────────────────────────────────────

    internal GuideReply Gils(ActivityGuide activities)
    {
        var gil = Snapshot.Currencies.GetValueOrDefault(1u);
        var lines = new List<string> { Loc.F("Gils : {0}.", Gil.Format(gil)) };
        var ideas = new List<(string Name, string State, string Detail, string Kind)>
        {
            (Loc.T("Vendre l’inventaire au tableau des ventes"), "à lancer", Loc.T("`ffxiv-guide vente` (prix Universalis, taxe déduite)"), "marché"),
            (Loc.T("Convertir des monnaies en objets revendables"), "à lancer", Loc.T("`ffxiv-guide economie` (conversions, gils par heure, objectif)"), "marché"),
            (Loc.T("Transformer un objet en produit plus cher"), "à lancer", Loc.T("`ffxiv-guide transfo` (demande de l’artisanat)"), "marché"),
        };
        foreach (var key in new[] { "livraisons", "mandats", "servants", "carte-recolte", "cartes-possedees", "chasse" })
            if (ActivityCatalog.All(data).FirstOrDefault(activity => activity.Key == key) is { } activity)
            {
                var status = activities.Resolve(activity);
                if (status.State == ActivityState.Locked)
                    continue;
                ideas.Add((activity.Name, ActivityCatalog.Label(status.State), Loc.F("{0} — {1}", status.Progress, activity.Gain),
                    key is "livraisons" or "mandats" ? "garanti" : key is "servants" or "carte-recolte" or "cartes-possedees" ? "hasard" : "garanti"));
            }
        lines.Add(Loc.T("Pistes pour gagner des gils (garanti = montant fixe du jeu, marché = dépend des prix, hasard = butin aléatoire) :"));
        lines.AddRange(ideas.Select(idea => Loc.F("  [{0}] {1} ({2}) — {3}", Loc.T(idea.State), idea.Name, Loc.T(idea.Kind), idea.Detail)));
        return new GuideReply(true, lines) { Data = new { gils = gil, pistes = ideas.Select(idea => new { nom = idea.Name, etat = idea.State, detail = idea.Detail, nature = idea.Kind }) } };
    }

    // ── economie ─────────────────────────────────────────────────────────────

    /// <summary>One way to turn a currency into gil through the market.</summary>
    private sealed record Conversion(uint Currency, string CurrencyName, Exchange Exchange, string ItemName, double NetPerUnit, double PerCurrency,
        double Velocity, DateTimeOffset? Updated, bool Reliable);

    internal GuideReply Economy(string? goal)
    {
        if (character.Activities is null)
            return GuideReply.Error(Loc.T("Le portefeuille n’est pas lisible pour l’instant : attends que le personnage soit chargé."));
        if (market is null || character.HomeWorldId == 0)
            return GuideReply.Error(Loc.T("Prix du marché indisponibles : monde d’origine inconnu ou service hors ligne."));
        long? target = null;
        if (!string.IsNullOrWhiteSpace(goal))
        {
            if (!long.TryParse(new string(goal.Where(char.IsDigit).ToArray()), out var parsed) || parsed <= 0)
                return GuideReply.Error(Loc.T("Objectif financier illisible : indique un montant en gils, par exemple `--objectif 5000000`."));
            target = parsed;
        }

        var index = Exchanges(data);
        var items = data.Sheet<Item>();
        var gil = Snapshot.Currencies.GetValueOrDefault(1u);
        var rank = character.GrandCompanyId is { } company and > 0 ? character.GrandCompanyRank(company) ?? 0 : 0;
        // Currencies held (except gil) and the bicolor gems used for the gil-per-hour estimate.
        var balances = Snapshot.Currencies.Where(entry => entry.Key != 1 && entry.Value > 0).ToDictionary(entry => entry.Key, entry => entry.Value);
        // Real quantities and reachable vendors: only trades the balance can pay now (the gem rate needs none), no festival
        // shops, and no shop whose unlocking quest the character has not completed.
        var blocked = new List<Exchange>();
        var candidates = balances.Keys.Append(26807u).Distinct()
            .SelectMany(currency => index.ByCurrency[currency]
                .Where(exchange => items.GetRowOrDefault(exchange.ItemId) is { } item && TradeGuide.IsTradable(item))
                .Where(exchange => exchange.RequiredRank <= rank)
                .Where(exchange => currency is < 20 or > 22 || currency == 19 + (character.GrandCompanyId ?? 0))
                .Where(exchange => !exchange.Seasonal)
                .Where(exchange => currency == 26807 || exchange.Cost <= balances.GetValueOrDefault(currency))
                .Where(exchange =>
                {
                    if (exchange.UnlockQuest == 0 || character.Completed(exchange.UnlockQuest))
                        return true;
                    blocked.Add(exchange);
                    return false;
                })
                .OrderByDescending(exchange => items.GetRowOrDefault(exchange.ItemId)?.PriceLow ?? 0u)
                .Take(CandidatesPerCurrency))
            .ToArray();
        IReadOnlyDictionary<(uint Item, bool Hq), MarketPrice> prices;
        try
        {
            prices = market.Prices(candidates.Select(exchange => exchange.ItemId).Distinct().ToArray(), character.HomeWorldId);
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException or InvalidOperationException)
        {
            return GuideReply.Error(Loc.T("Universalis ne répond pas : réessaie dans quelques minutes."));
        }
        var tax = market.TaxRate(character.HomeWorldId);
        var conversions = candidates.Select(exchange => prices.TryGetValue((exchange.ItemId, false), out var price) && price.SellPrice is { } sell
                ? new Conversion(exchange.Currency, Name(exchange.Currency), exchange, Name(exchange.ItemId), sell * (1 - tax.Rate),
                    sell * (1 - tax.Rate) * exchange.Quantity / exchange.Cost, price.WorldVelocity, price.Updated, price.Reliable)
                : null)
            .OfType<Conversion>().Where(conversion => conversion.Reliable && conversion.Velocity >= MinimumVelocity)
            .GroupBy(conversion => conversion.Currency)
            .ToDictionary(group => group.Key, group => group.OrderByDescending(conversion => conversion.PerCurrency).Take(6).ToArray());

        var lines = new List<string>
        {
            Loc.F("Économie · {0} en poche · prix Universalis du monde d’origine, taxe {1} %{2} déduite.", Gil.Format(gil), Gil.Rate(tax.Rate * 100),
                tax.City is { } city ? $" ({city})" : ""),
            Loc.F("Seules les ventes régulières sont retenues (au moins {0} vente par jour, prix avec ventes récentes).", Gil.Rate(MinimumVelocity)),
        };
        var rows = new List<object>();
        double immediate = 0;
        lines.Add(Loc.T("Monnaies convertibles maintenant (dépend du marché) :"));
        foreach (var (currency, options) in conversions.Where(entry => balances.ContainsKey(entry.Key)).OrderByDescending(entry => entry.Value[0].PerCurrency * balances[entry.Key]))
        {
            var best = options[0];
            // Spend the balance over the best options in turn: each one is limited to about a week of sales on the market.
            var left = balances[currency];
            var steps = new List<(Conversion Option, int Trades, int Items, double Value)>();
            foreach (var option in options)
            {
                var weekly = Math.Max(1, (int)(option.Velocity * 7));
                var trades = Math.Min(left / option.Exchange.Cost, (int)Math.Ceiling(weekly / (double)option.Exchange.Quantity));
                if (trades <= 0)
                    continue;
                var sold = Math.Min(trades * option.Exchange.Quantity, weekly);
                steps.Add((option, trades, sold, sold * option.NetPerUnit));
                left -= trades * option.Exchange.Cost;
            }
            if (steps.Count == 0)
                continue;
            var sellable = steps[0].Items;
            var value = steps.Sum(step => step.Value);
            immediate += value;
            lines.Add(Loc.F("  {0} ({1}) → {2} ×{3} pour {4} · ≈ {5} par unité de monnaie · {6} ventes/jour · relevé {7} · {8}", best.CurrencyName, Gil.Number(balances[currency]),
                best.ItemName, best.Exchange.Quantity, Gil.Number(best.Exchange.Cost), Gil.Format(best.PerCurrency), Gil.Rate(best.Velocity), Age(best.Updated), best.Exchange.Vendor));
            if (options.Length > 1)
                lines.Add(Loc.F("      autres : {0}", string.Join(" ; ", options.Skip(1).Take(2).Select(option => Loc.F("{0} ≈ {1}/unité", option.ItemName, Gil.Format(option.PerCurrency))))));
            lines.Add(Loc.F("      ≈ {0} pour {1} objet(s), limité à environ une semaine de ventes", Gil.Format(steps[0].Value), sellable));
            foreach (var step in steps.Skip(1))
                lines.Add(Loc.F("      puis {0} ×{1} ({2} {3}) ≈ {4}", step.Option.ItemName, step.Items, Gil.Number(step.Trades * step.Option.Exchange.Cost), step.Option.CurrencyName, Gil.Format(step.Value)));
            if (left > 0)
                lines.Add(Loc.F("      reste {0} {1} sans débouché régulier (marché trop étroit : à garder ou à dépenser en jeu)", Gil.Number(left), best.CurrencyName));
            rows.Add(new { monnaie = best.CurrencyName, solde = balances[currency], objet = best.ItemName, cout = best.Exchange.Cost, quantite = best.Exchange.Quantity,
                gilsParUnite = Math.Round(best.PerCurrency, 1), ventesParJour = best.Velocity, releve = best.Updated, valeurEstimee = Math.Round(value), nature = "marché",
                reste = left, repartition = steps.Select(step => new { objet = step.Option.ItemName, echanges = step.Trades, objets = step.Items, valeur = Math.Round(step.Value) }).ToArray() });
        }
        if (blocked.Count > 0)
        {
            var quests = data.Sheet<Quest>();
            var examples = blocked.GroupBy(exchange => exchange.UnlockQuest).Take(3)
                .Select(group => Loc.F("{0} (quête « {1} »)", Name(group.First().ItemId), quests.GetRowOrDefault(group.Key)?.Name.ExtractText() ?? "#" + group.Key));
            lines.Add(Loc.F("  {0} échange(s) ignoré(s) : boutique non débloquée (quête requise non terminée), par exemple {1}.", blocked.Count, string.Join(", ", examples)));
        }
        if (immediate == 0)
            lines.Add(Loc.T("  aucune conversion rentable et régulière avec les monnaies en poche."));
        else
            lines.Add(Loc.F("  Total convertible estimé : ≈ {0} (estimation, les prix bougent).", Gil.Format(immediate)));

        lines.Add(Loc.T("Revenus garantis (montants fixes du jeu) :"));
        var guaranteed = Guaranteed().ToArray();
        lines.AddRange(guaranteed.Select(entry => $"  {entry.Text}"));

        lines.Add(Loc.T("Gils par heure (estimations, hypothèses indiquées ; sans artisanat ni butin rare) :"));
        var rates = new List<(string Method, double PerHour, string Hypothesis)>();
        if (conversions.TryGetValue(26807, out var gems))
        {
            // Units made in an hour, capped by what one seller can really sell (a share of the world's daily sales).
            var made = GemsPerHour * (double)gems[0].Exchange.Quantity / Math.Max(1, gems[0].Exchange.Cost);
            var sold = Math.Min(made, gems[0].Velocity * ArbitrageEngine.MarketShare);
            rates.Add((Loc.F("ALÉA → gemmes bicolores → {0}", gems[0].ItemName), gems[0].NetPerUnit * sold,
                Loc.F("{0} gemmes par heure d’ALÉA dans les zones récentes, {1} par gemme, {2} ventes/jour sur le monde (≈ {3} unité(s) vendue(s) par heure, 30 % des ventes)", GemsPerHour, Gil.Format(gems[0].PerCurrency), Gil.Rate(gems[0].Velocity), Gil.Rate(sold))));
        }
        if (guaranteed.FirstOrDefault(entry => entry.Key == "mandats") is { PerHour: > 0 } leves)
            rates.Add((Loc.T("Mandats"), leves.PerHour, leves.Hypothesis));
        foreach (var rate in rates.OrderByDescending(rate => rate.PerHour))
            lines.Add(Loc.F("  {0} : ≈ {1}/h — hypothèse : {2}", rate.Method, Gil.Format(rate.PerHour), rate.Hypothesis));
        if (rates.Count == 0)
            lines.Add(Loc.T("  aucune estimation possible avec les prix disponibles."));
        lines.Add(Loc.T("  Hasard (non chiffré) : cartes au trésor, tâches des servants, butin des donjons."));

        if (target is { } wanted)
        {
            var missing = Math.Max(0, wanted - gil);
            lines.Add(missing == 0 ? Loc.F("Objectif {0} : déjà atteint.", Gil.Format(wanted)) : Loc.F("Objectif {0} : il manque {1}.", Gil.Format(wanted), Gil.Format(missing)));
            if (missing > 0)
            {
                var afterConversions = Math.Max(0, missing - immediate);
                lines.Add(Loc.F("  Après les conversions immédiates (≈ {0}) : reste {1}.", Gil.Format(immediate), Gil.Format(afterConversions)));
                if (rates.Count > 0 && afterConversions > 0)
                {
                    var best = rates.MaxBy(rate => rate.PerHour);
                    lines.Add(Loc.F("  Au rythme de « {0} » : ≈ {1} h de jeu (estimation).", best.Method, Gil.Rate(afterConversions / best.PerHour)));
                }
            }
        }
        lines.Add(Loc.T("Vendre ce qui est déjà dans les sacs : `ffxiv-guide vente`."));
        return new GuideReply(true, lines)
        {
            Data = new
            {
                gils = gil, taxe = tax.Rate, conversions = rows,
                garantis = guaranteed.Select(entry => new { cle = entry.Key, texte = entry.Text, gilsParHeure = Math.Round(entry.PerHour) }),
                gilsParHeure = rates.Select(rate => new { methode = rate.Method, gils = Math.Round(rate.PerHour), hypothese = rate.Hypothesis }),
                objectif = target, conversionImmediate = Math.Round(immediate),
            },
        };
    }

    internal IEnumerable<(string Key, string Text, double PerHour, string Hypothesis)> Guaranteed()
    {
        // Leves: fixed gil per leve, for the best level the character has.
        // A leve counts only when a job the leve accepts has really reached its level (not the highest job overall).
        var memberCache = new Dictionary<uint, uint[]>();
        uint[] Members(uint categoryId)
        {
            if (!memberCache.TryGetValue(categoryId, out var members))
            {
                var category = data.Sheet<ClassJobCategory>().GetRowOrDefault(categoryId);
                members = category is not { } known ? [] : data.Sheet<ClassJob>().Where(job => job.RowId > 0
                        && QuestAvailability.CategoryColumns.TryGetValue(data.ClassJobAbbreviation(job.RowId) ?? "", out var column) && column.GetValue(known) is true)
                    .Select(job => job.RowId).ToArray();
                memberCache[categoryId] = members;
            }
            return members;
        }
        bool Doable(Leve leve) => Members(leve.ClassJobCategory.RowId).Any(job => character.JobLevels.GetValueOrDefault(job) >= leve.ClassJobLevel);
        var leves = data.Sheet<Leve>().Where(leve => leve.GilReward > 0 && leve.ClassJobLevel > 0 && Doable(leve)).ToArray();
        if (leves.Length > 0 && Snapshot.LeveAllowances is { } allowances)
        {
            var top = leves.Max(leve => leve.ClassJobLevel);
            var gil = leves.Where(leve => leve.ClassJobLevel == top).Average(leve => (double)leve.GilReward);
            yield return ("mandats", Loc.F("Mandats : ≈ {0} par mandat de niveau {1} × {2} disponibles = ≈ {3} (sans compter les bonus)", Gil.Format(gil), top, allowances, Gil.Format(gil * allowances)),
                gil * 4, Loc.F("{0} par mandat de niveau {1}, 4 mandats par heure", Gil.Format(gil), top));
        }
        var rewards = data.Sheet<SatisfactionSupplyReward>().Where(row => row.GilHigh > 0).ToArray();
        if (rewards.Length > 0 && Snapshot.CustomDeliveryAllowances is { } left and > 0)
            yield return ("livraisons", Loc.F("Livraisons spéciales : {0} restantes cette semaine, de {1} à {2} par livraison selon le client, son rang et la collectabilité",
                left, Gil.Format(rewards.Min(row => (double)row.GilLow)), Gil.Format(rewards.Max(row => (double)row.GilHigh))),
                0, "");
        yield return ("roulettes", Loc.T("Missions aléatoires : un bonus de gils fixe par roulette et par jour (montant selon le niveau, non publié par le client)"), 0, "");
    }

    private static string Age(DateTimeOffset? updated)
    {
        if (updated is not { } when)
            return Loc.T("date inconnue");
        var age = DateTimeOffset.UtcNow - when;
        return age.TotalHours < 1 ? Loc.F("il y a {0} min", Math.Max(1, (int)age.TotalMinutes)) : age.TotalDays < 1 ? Loc.F("il y a {0} h", (int)age.TotalHours) : Loc.F("il y a {0} j", (int)age.TotalDays);
    }
}
