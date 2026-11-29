// `monnaie NOM|ID`: one currency (tomestone, Grand Company seal, scrip…): balance and cap, weekly
// limit, the shops that take it and what it buys (gear by item level, then cheapest). Read-only; reuses ExchangeIndex.

using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

internal sealed class MonnaieModule : IGuideModule
{
    private const int MaxExchanges = 25;
    private const int MaxDataExchanges = 200;
    private const int MaxVendors = 12;
    private const int MaxSources = 12;
    private static readonly uint[] Seals = [20, 21, 22];

    public IReadOnlyCollection<string> Modes => ["monnaie"];

    public ModuleNeeds Needs(GuideRequest request) => ModuleNeeds.Activities;

    public GuideReply Run(ModuleContext context, GuideRequest request)
    {
        var data = context.Data;
        var query = request.Query.Trim();
        if (query.Length == 0)
            return GuideReply.Error(Loc.T("Précise une monnaie : `ffxiv-guide monnaie NOM|ID` (liste : `ffxiv-guide monnaies`)."));
        var currencies = ActivityCatalog.CurrencyItems(data).Concat(Seals.Select(id => data.Sheet<Item>().GetRowOrDefault(id)).OfType<Item>())
            .Where(item => !item.Name.IsEmpty).DistinctBy(item => item.RowId).ToArray();
        var wanted = QuestGraph.Normalize(query);
        var matches = uint.TryParse(query.TrimStart('#'), out var asId)
            ? currencies.Where(item => item.RowId == asId).ToArray()
            : currencies.Where(item => QuestGraph.Normalize(item.Name.ExtractText()) == wanted).ToArray() is { Length: > 0 } exact ? exact
            : currencies.Where(item => QuestGraph.Normalize(item.Name.ExtractText()).Contains(wanted, StringComparison.Ordinal)).Take(12).ToArray();
        if (matches.Length == 0)
            return GuideReply.Error(Loc.F("Aucune monnaie trouvée pour « {0} ». `ffxiv-guide monnaies toutes` liste toutes les monnaies.", query));
        if (matches.Length > 1)
            return GuideReply.Error([Loc.T("Plusieurs monnaies correspondent. Choisis un ID :"), .. matches.Select(item => Loc.F("  - {0} [#{1}]", item.Name.ExtractText(), item.RowId))]);

        var item = matches[0];
        var id = item.RowId;
        var relations = new ItemRelations(data, context.Character);
        var index = EconomyGuide.Exchanges(data);
        var snapshot = context.Character.Activities;
        int? owned = snapshot is null ? null : snapshot.Currencies.GetValueOrDefault(id);
        var cap = id is 20 or 21 or 22 && snapshot?.GrandCompanySealCap is > 0 ? snapshot.GrandCompanySealCap!.Value : (int)item.StackSize;
        var weekly = snapshot is { WeeklyTomestoneLimit: > 0 } && snapshot.LimitedTomestoneItem == id;
        var name = item.Name.ExtractText();

        // Shops that take the currency, grouped by NPC position.
        var vendorTrades = index.TradesByCost[id].GroupBy(trade => trade.ShopId).ToArray();
        var places = ShopPlaces.For(data);
        var vendors = vendorTrades
            .SelectMany(group => places.Of(group.Key).Select(place => (Place: place, Shop: group.First().Shop, Lines: group.Count(), Seasonal: group.All(trade => trade.Seasonal))))
            .GroupBy(entry => (entry.Place.Pnj, entry.Place.Zone, entry.Place.X, entry.Place.Y))
            .Select(group => group.OrderByDescending(entry => entry.Lines).First())
            .OrderBy(entry => entry.Seasonal).ThenByDescending(entry => entry.Lines).ThenBy(entry => entry.Place.Pnj, StringComparer.Ordinal).ToArray();
        var unplaced = vendorTrades.Count(group => places.Of(group.Key).Count == 0);

        // What it buys: lines that take only this currency and give one item, gear by item level first, then cheapest (shops of events excluded).
        var trades = index.Trades.Where(trade => !trade.Seasonal && trade.Costs.Count == 1 && trade.Costs[0].Item == id && trade.Gets.Count == 1)
            .Select(trade => (Item: trade.Gets[0].Item, Quantity: trade.Gets[0].Quantity, Price: trade.Costs[0].Quantity))
            .Distinct().OrderByDescending(trade => data.Sheet<Item>().GetRowOrDefault(trade.Item) is { } row && relations.IsEquipment(row) ? relations.ItemLevel(row) ?? 0 : 0)
            .ThenBy(trade => trade.Price).ThenBy(trade => relations.Name(trade.Item), StringComparer.Ordinal).ToArray();
        var buys = trades.Take(MaxDataExchanges).Select(exchange =>
        {
            var bought = data.Sheet<Item>().GetRowOrDefault(exchange.Item);
            return new MoneyExchange(new ItemRef(exchange.Item, relations.Name(exchange.Item),
                bought is { } row && relations.IsEquipment(row) ? relations.ItemLevel(row) : null), exchange.Price, exchange.Quantity,
                owned is null ? null : owned >= exchange.Price);
        }).ToArray();

        var sources = Guide.TypedSources(data, item).Take(MaxSources).Select(source => new { type = source.Type, texte = source.Text }).ToArray();

        var lines = new List<string>
        {
            Loc.F("{0} [#{1}] — {2}{3}.", name, id, owned is { } held ? Loc.F("{0} (détecté)", Gil.Number(held)) : Loc.T("solde non lu"),
                cap > 1 ? Loc.F(" / plafond {0}", Gil.Number(cap)) : ""),
        };
        if (weekly)
            lines.Add(Loc.F("Plafond hebdomadaire : {0}/{1} (détecté).", snapshot!.WeeklyTomestones?.ToString() ?? "?", snapshot.WeeklyTomestoneLimit));
        if (owned is null)
            lines.Add(Loc.T("Solde non lu : le portefeuille n’est lisible qu’une fois le personnage chargé."));
        if (vendors.Length > 0)
        {
            lines.Add(Loc.F("Marchands qui l’acceptent ({0}) :", vendors.Length));
            foreach (var vendor in vendors.Take(MaxVendors))
                lines.Add(Loc.F("  - {0}{1}{2}{3} · {4}{5}", vendor.Place.Pnj ?? Loc.T("PNJ inconnu"),
                    vendor.Place.Zone is null ? "" : Loc.F(" — {0}", vendor.Place.Zone),
                    vendor.Place.X is { } x && vendor.Place.Y is { } y ? FormattableString.Invariant($" (X {x:F1} · Y {y:F1})") : "",
                    vendor.Place.Etherite is null ? "" : Loc.F(" · éthérite {0}", vendor.Place.Etherite), vendor.Shop,
                    vendor.Seasonal ? Loc.T(" · événement saisonnier") : ""));
            if (vendors.Length > MaxVendors)
                lines.Add(SystemeText.More(vendors.Length - MaxVendors, Loc.T("précise avec `ffxiv-guide objet NOM`")));
        }
        if (unplaced > 0)
            lines.Add(Loc.F("{0} boutique(s) acceptent cette monnaie sans PNJ localisable dans les données.", unplaced));
        if (buys.Length > 0)
        {
            lines.Add(Loc.F("Échanges contre cette monnaie ({0}, équipements du plus haut niveau d’objet au plus bas, puis du moins cher ; boutiques d’événement exclues) :", trades.Length));
            foreach (var buy in buys.Take(MaxExchanges))
                lines.Add(Loc.F("  - {0} [#{1}]{2}{3} : {4}{5}", buy.objet.nom, buy.objet.id,
                    buy.objet.niveauObjet is { } level ? Loc.F(" niv. {0}", level) : "", buy.quantite > 1 ? Loc.F(" ×{0}", buy.quantite) : "", Gil.Number(buy.prix),
                    buy.assez is { } enough ? (enough ? Loc.T(" — tu as assez") : Loc.F(" — manque {0}", Gil.Number(buy.prix - owned!.Value))) : Loc.T(" — solde non lu")));
            if (trades.Length > MaxExchanges)
                lines.Add(SystemeText.More(trades.Length - MaxExchanges, Loc.T("`ffxiv-guide economie` pour les conversions rentables")));
        }
        else
            lines.Add(Loc.T("Aucun échange simple contre cette monnaie dans les données."));
        if (sources.Length > 0)
        {
            lines.Add(Loc.T("Comment l’obtenir :"));
            lines.AddRange(sources.Select(source => $"  - {source.texte}"));
        }

        return new GuideReply(true, lines)
        {
            Data = new
            {
                id,
                nom = name,
                possede = owned,
                plafond = cap > 1 ? (int?)cap : null,
                limiteHebdo = weekly ? snapshot!.WeeklyTomestoneLimit : null,
                utiliseHebdo = weekly ? snapshot!.WeeklyTomestones : null,
                marchands = vendors.Take(MaxVendors).Select(vendor => new
                {
                    pnj = vendor.Place.Pnj, zone = vendor.Place.Zone, x = vendor.Place.X, y = vendor.Place.Y,
                    etherite = vendor.Place.Etherite, boutique = vendor.Shop, saisonnier = vendor.Seasonal,
                }).ToArray(),
                marchandsTotal = vendors.Length,
                boutiquesNonLocalisees = unplaced,
                echanges = buys,
                echangesTotal = trades.Length,
                sources,
            },
        };
    }
}

#pragma warning disable IDE1006
internal sealed record MoneyExchange(ItemRef objet, int prix, int quantite, bool? assez);
#pragma warning restore IDE1006
