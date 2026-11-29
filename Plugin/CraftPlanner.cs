// Answers "can I turn this item into something worth more, and how hard is it?"
//
// For every recipe that uses the given items, the planner prices the product and each
// ingredient, then classifies the effort:
//   1 ready to craft · 2 buy up to 3 ingredients · 3 gather · 4 farm a duty · 5 unknown source
// Crafter level, master recipe books, specialist and expert recipes push a plan down the list.

using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

/// <summary>An item stack the player owns, with its sheet row.</summary>
internal sealed record Holding(uint ItemId, bool Hq, int Quantity, string[] Places, Item Row);

/// <summary>A priced crafting option.</summary>
/// <param name="Revenue">Product sale price after market tax.</param>
/// <param name="OwnedValue">Market value of the player's own ingredients consumed by the craft.</param>
/// <param name="MissingCost">Cost of the ingredients to buy, or null when a source is unknown.</param>
/// <param name="Rank">Effort class, 1 (ready) to 7 (unknown source and level too low).</param>
internal sealed record CraftPlan(Recipe Recipe, Item Result, double Revenue, double OwnedValue, double? MissingCost,
    string Complexity, int Rank, string[] Details)
{
    internal double? Profit => MissingCost is { } missing ? Revenue - OwnedValue - missing : null;
}

internal sealed class CraftPlanner(GameCatalog data, ICharacter character, IMarket market, double tax)
{
    private const int MaxIngredientTypesToBuy = 3;
    private const int MaxRecipesPerItem = 20;
    private const int MaxRecipes = 300;
    private const uint CrystalCategory = 59;
    private const uint FirstCrafterJob = 8; // CraftType 0 (carpenter) is ClassJob 8.

    private GameCatalog Data => data;
    private ICharacter Character => character;

    /// <summary>The most profitable easy plans (rank ≤ 3), one per product.</summary>
    internal CraftPlan[] Best(IEnumerable<Holding> seeds, int count) =>
        Plans(seeds).Where(plan => plan.Profit is > 0 && plan.Rank <= 3)
            .GroupBy(plan => plan.Result.RowId).Select(group => group.MaxBy(plan => plan.Profit)!)
            .OrderBy(plan => plan.Rank).ThenByDescending(plan => plan.Profit).Take(count).ToArray();

    /// <summary>Every plan for the recipes that use the given items.</summary>
    internal IEnumerable<CraftPlan> Plans(IEnumerable<Holding> seeds)
    {
        // Crystals are in almost every recipe: they never start a search on their own.
        var recipes = seeds.Where(seed => seed.Row.ItemUICategory.RowId != CrystalCategory)
            .SelectMany(seed => data.Crafts.ByIngredient[seed.ItemId].Take(MaxRecipesPerItem))
            .DistinctBy(recipe => recipe.RowId).Take(MaxRecipes).ToArray();
        if (recipes.Length == 0)
            yield break;

        var items = data.Sheet<Item>();
        var pricedIds = recipes
            .SelectMany(recipe => recipe.Ingredient.Select(ingredient => ingredient.RowId).Append(recipe.ItemResult.RowId))
            .Where(id => id > 0 && items.GetRowOrDefault(id) is { } row && TradeGuide.IsTradable(row))
            .Distinct().ToArray();
        var prices = market.Prices(pricedIds, character.HomeWorldId);

        foreach (var recipe in recipes)
            if (Plan(recipe, prices) is { } plan)
                yield return plan;
    }

    private CraftPlan? Plan(Recipe recipe, IReadOnlyDictionary<(uint Item, bool Hq), MarketPrice> prices)
    {
        var items = data.Sheet<Item>();
        if (items.GetRowOrDefault(recipe.ItemResult.RowId) is not { } result || !TradeGuide.IsTradable(result))
            return null;
        prices.TryGetValue((result.RowId, false), out var resultPrice);
        if (resultPrice is not { Reliable: true, SellPrice: { } unitPrice })
            return null;
        var revenue = unitPrice * recipe.AmountResult * (1 - tax);

        var shopping = new Shopping();
        foreach (var (id, quantity) in Ingredients(recipe))
            shopping.Add(this, id, quantity, items.GetRowOrDefault(id), prices);

        var (rank, complexity) = Classify(shopping);
        var job = data.Sheet<ClassJob>().GetRowOrDefault(FirstCrafterJob + recipe.CraftType.RowId);
        var jobName = job?.Name.ExtractText() ?? Loc.T("artisan");
        var requiredLevel = recipe.RecipeLevelTable.ValueNullable?.ClassJobLevel ?? 0;
        var jobLevel = job is { } crafter ? character.JobLevel(crafter) : 0;
        var warnings = Warnings(recipe, jobName, jobLevel, requiredLevel);
        if (warnings.Count > 0)
        {
            rank = Math.Max(rank, 3) + (jobLevel < requiredLevel ? 2 : 0);
            complexity += " · " + string.Join(" · ", warnings);
        }

        var pace = resultPrice.WorldVelocity > 0 ? Loc.F(" · {0} vente(s)/jour", Gil.Rate(resultPrice.WorldVelocity)) : Loc.T(" · ventes rares");
        var details = shopping.Details.Prepend(Loc.F("{0} niv. {1} · produit ×{2} · vente ≈ {3}{4}", jobName, requiredLevel, recipe.AmountResult, Gil.Format(revenue), pace));
        // Gathering or farming time is not priced; an unknown source makes the profit unknown.
        var missingCost = shopping.Unknown.Count == 0 ? shopping.BuyCost : (double?)null;
        return new CraftPlan(recipe, result, revenue, shopping.OwnedValue, missingCost, complexity, rank, details.ToArray());
    }

    private static IEnumerable<(uint Id, int Quantity)> Ingredients(Recipe recipe) =>
        recipe.Ingredient.Select((reference, slot) => (Id: reference.RowId, Quantity: (int)recipe.AmountIngredient[slot]))
            .Where(entry => entry.Id is > 0 and < uint.MaxValue && entry.Quantity > 0)
            .GroupBy(entry => entry.Id)
            .Select(group => (group.Key, group.Sum(entry => entry.Quantity)));

    private static (int Rank, string Text) Classify(Shopping shopping) =>
        (shopping.MissingTypes, shopping.Farm.Count, shopping.Gather.Count, shopping.Unknown.Count) switch
        {
            (0, _, _, _) => (1, Loc.T("prêt à fabriquer, tout est dans l’inventaire")),
            (<= MaxIngredientTypesToBuy, 0, 0, 0) => (2, Loc.F("acheter {0} composant(s)", shopping.MissingTypes)),
            (_, 0, 0, 0) => (3, Loc.F("acheter {0} composants", shopping.MissingTypes)),
            (_, 0, > 0, 0) => (3, Loc.F("récolter : {0}", string.Join(", ", shopping.Gather.Take(3)))),
            (_, > 0, _, 0) => (4, Loc.F("farmer une instance : {0}", string.Join(", ", shopping.Farm.Take(3)))),
            _ => (5, Loc.F("source inconnue : {0}", string.Join(", ", shopping.Unknown.Take(3)))),
        };

    private List<string> Warnings(Recipe recipe, string jobName, int jobLevel, int requiredLevel)
    {
        var warnings = new List<string>();
        if (jobLevel < requiredLevel)
            warnings.Add(Loc.F("{0} niv. {1}, niv. {2} requis", jobName, jobLevel, requiredLevel));
        if (data.Sheet<SecretRecipeBook>().GetRowOrDefault(recipe.SecretRecipeBook.RowId) is { RowId: > 0 } book &&
            character.SecretBookUnlocked(book) is not true)
            warnings.Add(Loc.F("livre « {0} » requis", book.Name.ExtractText()));
        if (recipe.IsSpecializationRequired)
            warnings.Add(Loc.T("spécialiste requis"));
        if (recipe.IsExpert)
            warnings.Add(Loc.T("recette experte"));
        return warnings;
    }

    /// <summary>Running totals while walking through a recipe's ingredients.</summary>
    private sealed class Shopping
    {
        internal double OwnedValue;
        internal double BuyCost;
        internal int MissingTypes;
        internal readonly List<string> Farm = [];
        internal readonly List<string> Gather = [];
        internal readonly List<string> Unknown = [];
        internal readonly List<string> Details = [];

        internal void Add(CraftPlanner planner, uint id, int quantity, Item? row,
            IReadOnlyDictionary<(uint Item, bool Hq), MarketPrice> prices)
        {
            var name = row?.Name.ExtractText() ?? $"#{id}";
            var have = planner.Character.InventoryCount(id);
            var used = Math.Min(have, quantity);
            var lacking = quantity - used;
            prices.TryGetValue((id, false), out var price);
            OwnedValue += used * (price?.SellPrice ?? price?.BuyPrice ?? row?.PriceLow ?? 0);
            if (lacking == 0)
            {
                Details.Add(Loc.F("{0} ×{1} · en stock", name, quantity));
                return;
            }

            MissingTypes++;
            var vendorPrice = planner.Data.Sources.SoldByVendor(id) && row is { PriceMid: > 0 } sold ? sold.PriceMid : (double?)null;
            var marketPrice = price?.BuyPrice;
            if (Cheapest(vendorPrice, marketPrice) is { } unitCost)
            {
                BuyCost += unitCost * lacking;
                var where = vendorPrice == unitCost ? Loc.T("PNJ") : Loc.T("HDV du centre de données");
                Details.Add(Loc.F("{0} ×{1} · stock {2} · acheter {3} ({4}, ≈ {5})", name, quantity, have, lacking, where, Gil.Format(unitCost * lacking)));
            }
            else if (planner.Data.Supplemental.HasDutySource(id))
            {
                Farm.Add(name);
                Details.Add(Loc.F("{0} ×{1} · stock {2} · manque {3} · butin d’instance (objet {4} pour les sources)", name, quantity, have, lacking, id));
            }
            else if (planner.Data.Sources.Gatherable(id))
            {
                Gather.Add(name);
                Details.Add(Loc.F("{0} ×{1} · stock {2} · manque {3} · à récolter (carte objet {4})", name, quantity, have, lacking, id));
            }
            else
            {
                Unknown.Add(name);
                Details.Add(Loc.F("{0} ×{1} · stock {2} · manque {3} · source à vérifier", name, quantity, have, lacking));
            }
        }

        private static double? Cheapest(double? vendor, double? market) => (vendor, market) switch
        {
            ({ } v, { } m) => Math.Min(v, m),
            ({ } v, null) => v,
            (null, { } m) => m,
            _ => null,
        };
    }
}
