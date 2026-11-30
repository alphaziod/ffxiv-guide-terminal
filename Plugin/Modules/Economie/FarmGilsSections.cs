// `farmgils` sections: each section shows exactly 3 labelled methods (most profitable, simplest, in between).
// Crafters and gatherers are priced from Universalis (home world, aggregated endpoint, cached by the market client).

using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

/// <summary>One candidate method of a section. Effort is a whole number ≥ 1 (steps, ingredients, trips, prerequisites).</summary>
internal sealed record FarmChoice(string Name, double PerHour, int Effort, int Tier, string Time, string Why, string Detail, FarmGilsPlan Plan);

/// <summary>Simplest and Middle are null when no other distinct method is left: a method never carries two labels.</summary>
internal sealed record FarmPicks(FarmChoice Best, FarmChoice? Simplest, FarmChoice? Middle)
{
    /// <summary>The most profitable method is also the simplest one: one line carries both labels.</summary>
    internal bool BestIsSimplest { get; init; }
}

internal static class FarmGilsRules
{
    /// <summary>Crafters and gatherers under this level are ignored (stated in the answer).</summary>
    internal const int MinJobLevel = 50;
    internal const int MaxItemsPerJob = 300;
    internal const int KeptAfterPrescreen = 40;
    /// <summary>One hour of work per day: crafts one can do in it, items gathered in it.</summary>
    internal const double GatherPerHour = 150, TimedGatherPerHour = 250;
    internal const int LevelWindow = 15;

    /// <summary>
    /// The three labels, deterministic:
    /// best = highest gils/h; simplest = lowest effort (then higher gils/h);
    /// in between = best gils/h per point of effort among the remaining methods (the best and the simplest excluded when at least 3 exist).
    /// Ties: gils/h, then tier (guaranteed before market before luck), then lower effort, then name.
    /// </summary>
    internal static FarmPicks? Pick(IReadOnlyList<FarmChoice> choices)
    {
        if (choices.Count == 0)
            return null;
        var best = choices.OrderByDescending(choice => choice.PerHour).ThenBy(choice => choice.Tier).ThenBy(choice => choice.Effort).ThenBy(choice => choice.Name, StringComparer.Ordinal).First();
        var simplest = choices.OrderBy(choice => choice.Effort).ThenByDescending(choice => choice.PerHour).ThenBy(choice => choice.Tier).ThenBy(choice => choice.Name, StringComparer.Ordinal).First();
        var rest = choices.Where(choice => choice != best && choice != simplest).ToArray();
        FarmChoice? middle = rest.Length == 0 ? null : rest.OrderByDescending(choice => choice.PerHour / choice.Effort).ThenByDescending(choice => choice.PerHour).ThenBy(choice => choice.Tier)
            .ThenBy(choice => choice.Effort).ThenBy(choice => choice.Name, StringComparer.Ordinal).First();
        return new FarmPicks(best, simplest == best ? null : simplest, middle) { BestIsSimplest = simplest == best && choices.Count > 1 };
    }
}

internal sealed partial class EconomieModule
{
    /// <summary>Prices (aggregated, home world) with a clean failure: null when the market is unreachable.</summary>
    private static IReadOnlyDictionary<(uint Item, bool Hq), MarketPrice>? SafePrices(IMarket market, IReadOnlyCollection<uint> ids, uint world)
    {
        try { return market.Prices(ids, world); }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or TimeoutException) { return null; }
    }

    private static IEnumerable<(uint Id, int Quantity)> Ingredients(Recipe recipe) =>
        recipe.Ingredient.Select((reference, slot) => (Id: reference.RowId, Quantity: (int)recipe.AmountIngredient[slot]))
            .Where(entry => entry.Id is > 0 and < uint.MaxValue && entry.Quantity > 0)
            .GroupBy(entry => entry.Id).Select(group => (group.Key, group.Sum(entry => entry.Quantity)));

    private static double Score(MarketPrice price, double units) => (price.SellPrice ?? 0) * Math.Min(price.WorldVelocity * ArbitrageEngine.MarketShare, units);

    /// <summary>Crafts of a crafter: best margin resold at the home world price, minus ingredients (NPC price when sold by an NPC, else market).</summary>
    private List<FarmChoice>? CraftChoices(ModuleContext context, IMarket market, uint job, int level, double tax, string jobName)
    {
        var data = context.Data;
        var items = data.Sheet<Item>();
        var world = context.Character.HomeWorldId;
        var recipes = data.Sheet<Recipe>()
            .Where(recipe => recipe.RowId > 0 && recipe.CraftType.RowId == job - 8 && recipe.ItemResult.RowId > 0 && recipe.SecretRecipeBook.RowId == 0 && !recipe.IsExpert
                && recipe.RecipeLevelTable.ValueNullable is { } table && table.ClassJobLevel <= level && table.ClassJobLevel >= level - FarmGilsRules.LevelWindow)
            .Where(recipe => items.GetRowOrDefault(recipe.ItemResult.RowId) is { } result && TradeGuide.IsTradable(result))
            .GroupBy(recipe => recipe.ItemResult.RowId).Select(group => group.OrderBy(recipe => recipe.RowId).First())
            .OrderByDescending(recipe => recipe.RecipeLevelTable.Value.ClassJobLevel).ThenBy(recipe => recipe.RowId)
            .Take(FarmGilsRules.MaxItemsPerJob).ToArray();
        if (recipes.Length == 0)
            return [];
        var resultPrices = SafePrices(market, recipes.Select(recipe => recipe.ItemResult.RowId).ToArray(), world);
        if (resultPrices is null)
            return null;
        var candidates = recipes.Where(recipe => resultPrices.TryGetValue((recipe.ItemResult.RowId, false), out var price) && price is { Reliable: true, SellPrice: > 0, WorldVelocity: >= 1 })
            .OrderByDescending(recipe => Score(resultPrices[(recipe.ItemResult.RowId, false)], 10)).ThenBy(recipe => recipe.RowId)
            .Take(FarmGilsRules.KeptAfterPrescreen).ToArray();
        var ingredientIds = candidates.SelectMany(recipe => Ingredients(recipe).Select(entry => entry.Id)).Distinct().ToArray();
        var ingredientPrices = ingredientIds.Length == 0 ? new Dictionary<(uint Item, bool Hq), MarketPrice>() : SafePrices(market, ingredientIds, world);
        if (ingredientPrices is null)
            return null;

        var choices = new List<FarmChoice>();
        foreach (var recipe in candidates)
        {
            var sale = resultPrices[(recipe.ItemResult.RowId, false)];
            var cost = 0.0;
            var types = 0;
            var subRecipes = 0;
            var complete = true;
            foreach (var (id, quantity) in Ingredients(recipe))
            {
                types++;
                double? unit = null;
                var npc = data.Sources.ShopItems[id].Any() && items.GetRowOrDefault(id) is { PriceMid: > 0 } row ? (double)row.PriceMid : (double?)null;
                if (npc is not null)
                    unit = npc;
                else
                {
                    if (data.Crafts.ByResult[id].Any())
                        subRecipes++;
                    if (ingredientPrices.TryGetValue((id, false), out var price))
                        unit = price.BuyPrice ?? price.SellPrice;
                }
                if (unit is not { } known)
                {
                    complete = false;
                    break;
                }
                cost += known * quantity;
            }
            var amount = Math.Max(1, (int)recipe.AmountResult);
            var margin = (sale.SellPrice!.Value * amount) * (1 - tax) - cost;
            if (!complete || margin <= 0)
                continue;
            var minutes = 1.0 + 0.5 * types + 2.0 * subRecipes;
            var crafts = Math.Min(sale.WorldVelocity * ArbitrageEngine.MarketShare / amount, 60.0 / minutes);
            var perHour = margin * crafts;
            var effort = 1 + types + 3 * subRecipes;
            var name = items.GetRow(recipe.ItemResult.RowId).Name.ExtractText();
            var ingredientsText = string.Join(", ", Ingredients(recipe).Take(4).Select(entry => items.GetRowOrDefault(entry.Id)?.Name.ExtractText() ?? "#" + entry.Id));
            choices.Add(new FarmChoice(name, perHour, effort, 1,
                Loc.F("≈ {0} fabrications/h · {1} ingrédient(s){2}", Gil.Rate(crafts), types, subRecipes > 0 ? Loc.F(" dont {0} sous-recette(s)", subRecipes) : ""),
                Loc.F("marge ≈ {0} par fabrication (vente {1} − ingrédients {2}, taxe {3} %) · {4} vente(s)/jour sur le monde, dont 30 % comptées pour toi", Gil.Format(margin), Gil.Format(sale.SellPrice.Value * amount), Gil.Format(cost), Gil.Rate(tax * 100), Gil.Rate(sale.WorldVelocity)),
                Loc.F("niv. {0} · ingrédients : {1}", recipe.RecipeLevelTable.Value.ClassJobLevel, ingredientsText),
                FarmGilsPlans.Craft(recipe.ItemResult.RowId, name, jobName, ingredientsText, (int)Math.Max(1, Math.Round(crafts)))));
        }
        return choices;
    }

    private static readonly uint[] MinerTypes = [0, 1], BotanistTypes = [2, 3];

    /// <summary>Gathered items of a miner or botanist: price × realistic units per hour (a normal node is the simple case).</summary>
    private List<FarmChoice>? GatherChoices(ModuleContext context, IMarket market, uint job, int level, double tax, string jobName)
    {
        var data = context.Data;
        var items = data.Sheet<Item>();
        var types = job == 16 ? MinerTypes : BotanistTypes;
        var found = new Dictionary<uint, (int Level, bool Timed)>();
        foreach (var gathering in data.Sheet<GatheringItem>().Where(row => !row.IsHidden && row.Item.RowId > 0))
        {
            var itemLevel = gathering.GatheringItemLevel.ValueNullable?.GatheringItemLevel ?? 0;
            if (itemLevel == 0 || itemLevel > level || itemLevel < level - FarmGilsRules.LevelWindow * 2 || found.ContainsKey(gathering.Item.RowId))
                continue;
            var bases = data.Sources.BasesByItem[gathering.Item.RowId].Where(basis => types.Contains(basis.GatheringType.RowId)).ToArray();
            if (bases.Length == 0 || items.GetRowOrDefault(gathering.Item.RowId) is not { } row || !TradeGuide.IsTradable(row))
                continue;
            // A point with a spawn schedule (unspoiled, legendary, ephemeral) is timed; a base with only such points is not simple.
            var timed = bases.All(basis => data.Sources.PointsByBase[basis.RowId].All(point => IsTimedPoint(data, point.RowId)));
            found[gathering.Item.RowId] = (itemLevel, timed);
        }
        var ids = found.OrderByDescending(entry => entry.Value.Level).ThenBy(entry => entry.Key).Take(FarmGilsRules.MaxItemsPerJob).Select(entry => entry.Key).ToArray();
        if (ids.Length == 0)
            return [];
        var prices = SafePrices(market, ids, context.Character.HomeWorldId);
        if (prices is null)
            return null;
        var choices = new List<FarmChoice>();
        foreach (var id in ids.Where(id => prices.TryGetValue((id, false), out var price) && price is { Reliable: true, SellPrice: > 0, WorldVelocity: >= 1 })
                     .OrderByDescending(id => Score(prices[(id, false)], 150)).ThenBy(id => id).Take(FarmGilsRules.KeptAfterPrescreen))
        {
            var price = prices[(id, false)];
            var timed = found[id].Timed;
            var rate = timed ? FarmGilsRules.TimedGatherPerHour : FarmGilsRules.GatherPerHour;
            var units = Math.Min(price.WorldVelocity * ArbitrageEngine.MarketShare, rate);
            var perHour = price.SellPrice!.Value * (1 - tax) * units;
            var name = items.GetRow(id).Name.ExtractText();
            choices.Add(new FarmChoice(name, perHour, timed ? 3 : 1, 1,
                timed ? Loc.F("≈ {0} récoltés/h, point chronométré", Gil.Rate(rate)) : Loc.F("≈ {0} récoltés/h, point normal sans horaire", Gil.Rate(rate)),
                Loc.F("{0} l’unité × {1} vente(s)/jour sur le monde, dont 30 % comptées pour toi (taxe {2} %)", Gil.Format(price.SellPrice.Value), Gil.Rate(price.WorldVelocity), Gil.Rate(tax * 100)),
                Loc.F("niv. {0}", found[id].Level), FarmGilsPlans.Gather(id, name, jobName, timed)));
        }
        return choices;
    }

    private static bool IsTimedPoint(GameCatalog data, uint pointId) =>
        data.Sheet<GatheringPointTransient>().GetRowOrDefault(pointId) is { } transient
        && (transient.GatheringRarePopTimeTable.RowId > 0 || transient.EphemeralStartTime != ushort.MaxValue && transient.EphemeralStartTime != 0);

    private const uint FirstCrafterId = 8, LastCrafterId = 15, FirstGathererId = 16, LastGathererId = 17;

    /// <summary>The "Avec métier" section lines: one sub-section per crafter or gatherer from <see cref="FarmGilsRules.MinJobLevel"/>.</summary>
    private (List<string> Lines, List<object> Data, int Calls) JobSections(ModuleContext context, bool withCrafters)
    {
        var lines = new List<string> { Loc.T("== Avec métier ==") };
        var data = new List<object>();
        var classJobs = context.Data.Sheet<ClassJob>();
        var market = context.Market;
        if (market is null || context.Character.HomeWorldId == 0)
        {
            lines.Add(Loc.T("  marché non consulté (Universalis indisponible dans cette session ou monde inconnu) : pas de chiffres pour les métiers."));
            return (lines, data, 0);
        }
        var tax = market.TaxRate(context.Character.HomeWorldId).Rate;
        var ignored = new List<string>();
        var shown = 0;
        var jobIds = (withCrafters ? Enumerable.Range((int)FirstCrafterId, (int)(LastCrafterId - FirstCrafterId + 1)) : []).Concat(Enumerable.Range((int)FirstGathererId, (int)(LastGathererId - FirstGathererId + 1)));
        foreach (var jobId in jobIds.Select(id => (uint)id))
        {
            var level = context.Character.JobLevels.GetValueOrDefault(jobId);
            if (level <= 0 || classJobs.GetRowOrDefault(jobId) is not { } job)
                continue;
            var jobName = job.Name.ExtractText();
            if (level < FarmGilsRules.MinJobLevel)
            {
                ignored.Add(Loc.F("{0} niv. {1}", jobName, level));
                continue;
            }
            var crafter = jobId <= LastCrafterId;
            var choices = crafter ? CraftChoices(context, market, jobId, level, tax, jobName) : GatherChoices(context, market, jobId, level, tax, jobName);
            lines.Add(Loc.F("-- {0} niv. {1} --", jobName, level));
            if (choices is null)
            {
                lines.Add(Loc.T("  Universalis n’a pas répondu : aucun chiffre pour ce métier."));
                continue;
            }
            var picks = FarmGilsRules.Pick(choices);
            if (picks is null)
            {
                lines.Add(Loc.T("  aucune méthode rentable trouvée avec les prix du moment."));
                continue;
            }
            shown++;
            AddPicks(lines, picks, true);
            data.Add(new { metier = jobName, niveau = level, methodes = PickData(picks) });
        }
        if (ignored.Count > 0)
            lines.Add(Loc.F("Métiers ignorés (niveau sous {0}) : {1}.", FarmGilsRules.MinJobLevel, string.Join(", ", ignored)));
        if (shown == 0 && ignored.Count == 0)
            lines.Add(Loc.F("  aucun artisan ni récolteur de niveau {0} ou plus.", FarmGilsRules.MinJobLevel));
        lines.Add(Loc.T("Prix et ventes par jour : Universalis sur ton monde, estimés (ils bougent) ; gils/h = marge × ventes réalistes (30 % des ventes du monde, plafonnées par ce que 1 h de travail produit)."));
        return (lines, data, shown);
    }

    private static object PickData(FarmPicks picks) => new { rentable = ChoiceData(picks.Best), simple = picks.Simplest is { } simplest ? ChoiceData(simplest) : null, entreLesDeux = picks.Middle is { } middle ? ChoiceData(middle) : null };

    private static object ChoiceData(FarmChoice choice) => new { nom = choice.Name, gilsParHeure = Math.Round(choice.PerHour), effort = choice.Effort, activer = choice.Plan.Id, etapes = choice.Plan.Steps };

    /// <summary>The 3 labelled lines of a section, each with quick steps and its activation command.</summary>
    private static void AddPicks(List<string> lines, FarmPicks picks, bool estimated)
    {
        foreach (var (label, picked) in new[] { (picks.BestIsSimplest ? Loc.T("La plus rentable et la plus simple") : Loc.T("La plus rentable"), (FarmChoice?)picks.Best), (Loc.T("La plus simple"), picks.Simplest), (Loc.T("Entre les deux"), picks.Middle) })
        {
            if (picked is not { } choice)
                continue;
            var figure = choice.PerHour > 0 ? Loc.F("≈ {0} gils/h{1}", Gil.Format(choice.PerHour), estimated ? Loc.T(" (estimé)") : "") : Loc.T("non chiffré");
            lines.Add(Loc.F("  {0} : {1} · {2} · {3} · effort {4}/10 · {5}", label, choice.Name, figure, choice.Time, Math.Min(10, choice.Effort), choice.Why));
            if (choice.Detail.Length > 0)
                lines.Add("      " + choice.Detail);
            lines.Add(Loc.T("      Pour aller vite :"));
            for (var index = 0; index < choice.Plan.Steps.Length; index++)
                lines.Add(Loc.F("        {0}. {1}", index + 1, choice.Plan.Steps[index]));
            lines.Add(Loc.F("      Activer : {0}", choice.Plan.Activation));
        }
    }
}
