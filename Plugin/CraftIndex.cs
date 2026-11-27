// Recipe lookups, built once on first use.

using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

internal sealed class CraftIndex
{
    internal CraftIndex(GameCatalog data)
    {
        var recipes = data.Sheet<Recipe>().Where(recipe => recipe.RowId > 0 && recipe.ItemResult.RowId > 0).ToArray();
        ByResult = recipes.ToLookup(recipe => recipe.ItemResult.RowId);
        // Empty ingredient slots hold 0 or uint.MaxValue in the client data.
        ByIngredient = recipes
            .SelectMany(recipe => recipe.Ingredient.Select(ingredient => ingredient.RowId)
                .Where(id => id is > 0 and < uint.MaxValue).Distinct()
                .Select(id => (Ingredient: id, Recipe: recipe)))
            .ToLookup(pair => pair.Ingredient, pair => pair.Recipe);
    }

    /// <summary>Recipes that use an item as an ingredient.</summary>
    internal ILookup<uint, Recipe> ByIngredient { get; }

    /// <summary>Recipes that produce an item.</summary>
    internal ILookup<uint, Recipe> ByResult { get; }
}
