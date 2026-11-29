// Relations around one item, as structured data: sheet facts (rarity, level, stats, materia slots,
// trade rules), recipes that use it, shops that sell it for currencies or items, and shop upgrades
// where it is part of the price. Used by `objet`, `equipement` and `monnaie`.
// Ownership is "possede": a number when it was read, null when it was not (never 0 by default).

using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

// Lower-case member names on purpose: they are the JSON field names of the reply.
#pragma warning disable IDE1006
internal sealed record CostPart(uint id, string nom, int quantite, int? possede);
internal sealed record MissingPart(uint id, string nom, int quantite);
internal sealed record ItemRef(uint id, string nom, int? niveauObjet);
internal sealed record ExchangeEntry(string boutique, string? pnj, string? zone, double? x, double? y, string? etherite,
    CostPart[] cout, MissingPart[] manque, bool? assez, int quantite, bool saisonnier, object? queteRequise);
internal sealed record UpgradeEntry(ItemRef resultat, CostPart[] cout, MissingPart[] manque, bool? assez,
    string boutique, string? pnj, string? zone, double? x, double? y, string? etherite, bool saisonnier);
#pragma warning restore IDE1006

/// <param name="worn">Items worn right now (read from the equipment), counted as owned: an exchange takes them once unequipped.</param>
internal sealed class ItemRelations(GameCatalog data, ICharacter character, IReadOnlyCollection<uint>? worn = null)
{
    private const int MaxExchanges = 12;
    private const int MaxUpgrades = 12;
    private const int MaxUses = 20;
    private const uint PhysicalDamage = 12, MagicDamage = 13, Defense = 21, MagicDefense = 24;

    private ExchangeIndex Index => EconomyGuide.Exchanges(data);

    // ── ownership ────────────────────────────────────────────────────────────

    /// <summary>Wallet items (gil, tomestones, seals…): held in the currency container, not in the bags.</summary>
    private bool IsWalletItem(uint id) => id == 1 || ActivityCatalog.CurrencyItems(data).Any(item => item.RowId == id)
        || id is 20 or 21 or 22;

    /// <summary>Quantity held, or null when it was not read (wallet without the activity snapshot).</summary>
    internal int? Owned(uint id)
    {
        if (IsWalletItem(id))
            // Without the activity snapshot, the currency container (always read) gives the balance.
            return character.Activities?.Currencies is { } wallet ? wallet.GetValueOrDefault(id)
                : character.CurrencyContainerRead ? character.InventoryCount(id) : null;
        // Bags, plus the armoury chest and what is worn: shops take gear from there for upgrades (measured in game:
        // a worn ring showed "possédé 0" in its own upgrade cost).
        return character.InventoryCount(id) + character.Stacks.Where(stack => stack.ItemId == id && stack.Place == "arsenal").Sum(stack => stack.Quantity)
            + (worn ?? character.EquippedItems).Count(item => item == id);
    }

    internal string Name(uint id) => SystemeText.ItemName(data, id);

    // ── sheet facts ──────────────────────────────────────────────────────────

    internal static string? RarityLabel(int rarity) => rarity switch
    {
        1 => Loc.T("blanc"), 2 => Loc.T("vert"), 3 => Loc.T("bleu"), 4 => Loc.T("violet"), 7 => Loc.T("rose"), _ => null,
    };

    internal bool IsEquipment(Item item) => item.EquipSlotCategory.RowId > 0;

    internal int? ItemLevel(Item item) => item.LevelItem.RowId > 0 ? (int)item.LevelItem.RowId : null;

    /// <summary>Fields added to the `objet` fiche.</summary>
    internal IEnumerable<KeyValuePair<string, object?>> Facts(Item item)
    {
        var equipment = IsEquipment(item);
        yield return new("possedeTotal", Owned(item.RowId));
        yield return new("rarete", item.Rarity > 0 ? (int)item.Rarity : null);
        yield return new("rareteLibelle", RarityLabel(item.Rarity));
        yield return new("categorie", item.ItemUICategory.RowId > 0 ? data.Sheet<ItemUICategory>().GetRowOrDefault(item.ItemUICategory.RowId)?.Name.ExtractText() : null);
        yield return new("niveauRequis", equipment && item.LevelEquip > 0 ? (int)item.LevelEquip : null);
        yield return new("niveauObjet", equipment ? ItemLevel(item) : null);
        yield return new("jobs", equipment && item.ClassJobCategory.RowId > 0 ? data.Sheet<ClassJobCategory>().GetRowOrDefault(item.ClassJobCategory.RowId)?.Name.ExtractText() : null);
        yield return new("stats", Stats(item));
        yield return new("materia", equipment ? new { emplacements = (int)item.MateriaSlotCount, superieure = item.IsAdvancedMeldingPermitted } : null);
        var vendorBuy = data.Sources.SoldByVendor(item.RowId) && item.PriceMid > 0 ? (int?)item.PriceMid : null;
        yield return new("commerce", new
        {
            vendableHdv = item.ItemSearchCategory.RowId > 0 && !item.IsUntradable,
            echangeable = !item.IsUntradable,
            vendablePnj = item.PriceLow > 0,
            prixPnj = item.PriceLow > 0 ? (int?)item.PriceLow : null,
            achetablePnj = vendorBuy is not null,
            prixAchatPnj = vendorBuy,
        });
        var uses = Uses(item.RowId);
        yield return new("utilisations", uses.Rows);
        yield return new("utilisationsTotal", uses.Total);
        var exchanges = Exchanges(item.RowId);
        yield return new("echanges", exchanges.Rows);
        yield return new("echangesTotal", exchanges.Total);
        var upgrades = Upgrades(item.RowId);
        yield return new("ameliorations", upgrades.Rows);
        yield return new("ameliorationsTotal", upgrades.Total);
    }

    private object[] Stats(Item item)
    {
        var rows = new List<object>();
        var names = data.Sheet<BaseParam>();
        string? ParamName(uint id) => names.GetRowOrDefault(id)?.Name.ExtractText();
        int? Hq(uint param, int value) => item.CanBeHq
            ? value + Enumerable.Range(0, item.BaseParamSpecial.Count).Where(slot => item.BaseParamSpecial[slot].RowId == param).Sum(slot => (int)item.BaseParamValueSpecial[slot])
            : null;
        foreach (var (param, value) in new[] { (PhysicalDamage, (int)item.DamagePhys), (MagicDamage, item.DamageMag), (Defense, item.DefensePhys), (MagicDefense, item.DefenseMag) })
            if (value > 0 && ParamName(param) is { Length: > 0 } label)
                rows.Add(new { nom = label, valeur = value, valeurHq = Hq(param, value) });
        for (var slot = 0; slot < item.BaseParam.Count; slot++)
        {
            var param = item.BaseParam[slot].RowId;
            if (param > 0 && item.BaseParamValue[slot] != 0 && ParamName(param) is { Length: > 0 } label)
                rows.Add(new { nom = label, valeur = (int)item.BaseParamValue[slot], valeurHq = Hq(param, item.BaseParamValue[slot]) });
        }
        return [.. rows];
    }

    // ── recipes that use the item ────────────────────────────────────────────

    private (object[] Rows, int Total) Uses(uint id)
    {
        var recipes = data.Crafts.ByIngredient[id].ToArray();
        var rows = recipes
            .Select(recipe => (Recipe: recipe, Level: (int)(recipe.RecipeLevelTable.ValueNullable?.ClassJobLevel ?? 0), Result: recipe.ItemResult.RowId))
            .OrderBy(entry => entry.Level).ThenBy(entry => entry.Recipe.RowId).Take(MaxUses)
            .Select(entry => (object)new
            {
                recette = entry.Recipe.RowId,
                resultat = new { id = entry.Result, nom = Name(entry.Result) },
                metier = data.Sheet<CraftType>().GetRowOrDefault(entry.Recipe.CraftType.RowId)?.Name.ExtractText(),
                niveau = entry.Level,
            }).ToArray();
        return (rows, recipes.Length);
    }

    // ── shop lines ───────────────────────────────────────────────────────────

    private record Priced(CostPart[] Cost, MissingPart[] Missing, bool? Enough);

    private Priced Price(ShopTrade trade)
    {
        var cost = new List<CostPart>();
        var missing = new List<MissingPart>();
        var enough = (bool?)true;
        foreach (var (item, quantity) in trade.Costs)
        {
            var owned = Owned(item);
            cost.Add(new CostPart(item, Name(item), quantity, owned));
            if (owned is null)
                enough = null;
            else if (owned < quantity)
            {
                missing.Add(new MissingPart(item, Name(item), quantity - owned.Value));
                enough = enough is null ? null : false;
            }
        }
        // A missing quantity makes "enough" false even when another cost was not read.
        return new Priced([.. cost], [.. missing], missing.Count > 0 ? false : enough);
    }

    /// <summary>Trades in which the item is received, one row per NPC holding the shop.</summary>
    internal (ExchangeEntry[] Rows, int Total) Exchanges(uint id)
    {
        var lines = Distinct(Index.TradesByGet[id]).ToArray();
        var rows = lines.OrderBy(trade => trade.Seasonal).ThenBy(trade => trade.Costs.Sum(cost => cost.Quantity)).ThenBy(trade => trade.ShopId)
            .SelectMany(trade => Located(trade).Select(place =>
            {
                var priced = Price(trade);
                return new ExchangeEntry(trade.Shop, place?.Pnj, place?.Zone, place?.X, place?.Y, place?.Etherite,
                    priced.Cost, priced.Missing, priced.Enough, trade.Gets.First(get => get.Item == id).Quantity, trade.Seasonal, Quest(trade.UnlockQuest));
            })).Take(MaxExchanges).ToArray();
        return (rows, lines.Length);
    }

    /// <summary>Trades in which the item is part of the price: what it can be upgraded or exchanged into.</summary>
    internal (UpgradeEntry[] Rows, int Total) Upgrades(uint id)
    {
        // An upgrade gives a piece of gear and takes a piece of gear (plus tokens, gil…), not just currency for gear.
        var lines = Distinct(Index.TradesByCost[id].Where(trade => !trade.Gets.All(get => get.Item == id)
            && trade.Gets.Any(get => LevelOf(get.Item) is not null) && trade.Costs.Any(cost => LevelOf(cost.Item) is not null))).ToArray();
        var rows = lines.OrderBy(trade => trade.Seasonal).ThenByDescending(trade => trade.Gets.Max(get => LevelOf(get.Item) ?? 0)).ThenBy(trade => trade.ShopId)
            .SelectMany(trade => Located(trade).Select(place =>
            {
                var priced = Price(trade);
                var result = trade.Gets[0].Item;
                return new UpgradeEntry(new ItemRef(result, Name(result), LevelOf(result)), priced.Cost, priced.Missing, priced.Enough,
                    trade.Shop, place?.Pnj, place?.Zone, place?.X, place?.Y, place?.Etherite, trade.Seasonal);
            })).Take(MaxUpgrades).ToArray();
        return (rows, lines.Length);
    }

    private int? LevelOf(uint id) => data.Sheet<Item>().GetRowOrDefault(id) is { } item && IsEquipment(item) ? ItemLevel(item) : null;

    private object? Quest(uint id) => id > 0 && data.Sheet<Quest>().GetRowOrDefault(id) is { } quest ? new { id, nom = quest.Name.ExtractText() } : null;

    /// <summary>The places of a shop; a single null entry when the sheets do not link it to an NPC.</summary>
    private IEnumerable<ShopPlace?> Located(ShopTrade trade)
    {
        var found = ShopPlaces.For(data).Of(trade.ShopId);
        return found.Count == 0 ? new ShopPlace?[] { null } : found.Cast<ShopPlace?>();
    }

    /// <summary>The same line repeated in several shops of one NPC counts once.</summary>
    private static IEnumerable<ShopTrade> Distinct(IEnumerable<ShopTrade> trades) =>
        trades.GroupBy(trade => (trade.ShopId, Costs: string.Join(",", trade.Costs), Gets: string.Join(",", trade.Gets))).Select(group => group.First());
}
