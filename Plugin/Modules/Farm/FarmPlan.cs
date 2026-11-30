// A farm "plan": what `farm <id>` starts. The same mode serves dungeon gear (seal counter) and gil methods (gil counter).
//
// To add a plan (a gil method, another dungeon…):
//   1. either call FarmPlans.Register(new FarmPlan(...)) once at start-up,
//   2. or write a class with a parameterless constructor implementing IFarmPlanProvider (found by reflection, like the modules);
//      it receives the game sheets, so it can look item ids up by name.
// Then `farm <id>` starts it: the inventory and the gils of the character are remembered, the opening is done on the game
// thread (nothing is ever clicked or registered), the counter shows in the bottom bar and the Steps are printed.

using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

/// <summary>What the bottom bar entry counts: "Sceaux +N" (expert delivery seals) or "Gils +N" (gils earned + value of the items obtained).</summary>
internal enum FarmCompteur { Sceaux, Gils }

/// <summary>What the plugin opens in the game when the plan starts.</summary>
internal enum FarmOuvertureType
{
    /// <summary>Nothing.</summary>
    Aucune,
    /// <summary>Duty finder on a ContentFinderCondition, unrestricted party on and level sync off when the duty allows it (AgentContentsFinder).</summary>
    Mission,
    /// <summary>Crafting log on the recipe that makes an item (AgentRecipeNote).</summary>
    Recette,
    /// <summary>Gathering log on a gatherable item (AgentGatheringNote).</summary>
    Recolte,
    /// <summary>Map with a flag on a place (AgentMap), in-game map coordinates.</summary>
    Carte,
}

/// <summary>The opening of a plan. Build it with <see cref="Ouvrir"/>.</summary>
internal readonly record struct FarmOuverture(FarmOuvertureType Type, uint Id = 0, uint Territoire = 0, float X = 0, float Y = 0);

/// <summary>Constructors of <see cref="FarmOuverture"/>.</summary>
internal static class Ouvrir
{
    internal static FarmOuverture Aucune => new(FarmOuvertureType.Aucune);
    /// <param name="contentFinderConditionId">Row of ContentFinderCondition.</param>
    internal static FarmOuverture Mission(uint contentFinderConditionId) => new(FarmOuvertureType.Mission, contentFinderConditionId);
    /// <param name="itemId">The item the recipe makes.</param>
    internal static FarmOuverture Recette(uint itemId) => new(FarmOuvertureType.Recette, itemId);
    /// <param name="itemId">The gatherable item.</param>
    internal static FarmOuverture Recolte(uint itemId) => new(FarmOuvertureType.Recolte, itemId);
    /// <param name="territoire">TerritoryType row; x and y are the coordinates shown on the in-game map.</param>
    internal static FarmOuverture Carte(uint territoire, float x, float y) => new(FarmOuvertureType.Carte, 0, territoire, x, y);
}

/// <param name="Id">Short lower-case word typed after `farm` (ex. "doma").</param>
/// <param name="Nom">French name (a key of the plugin catalogues). For a Mission the duty's own name in the answer language is shown.</param>
/// <param name="Compteur">What the bar counts.</param>
/// <param name="Ouverture">What to open at the start.</param>
/// <param name="ObjetsCibles">Items to colour and count; null or empty = every obtained item that sells or can be delivered.</param>
/// <param name="Etapes">"To go fast" sentences, French (catalogue keys), printed by `farm &lt;id&gt;`.</param>
/// <param name="Illimite">Farmable en boucle, sans limite quotidienne / hebdomadaire / d'allocation : seuls ceux-là sont dans le menu Farm.</param>
internal sealed record FarmPlan(string Id, string Nom, FarmCompteur Compteur, FarmOuverture Ouverture,
    IReadOnlyList<uint>? ObjetsCibles = null, IReadOnlyList<string>? Etapes = null, bool Illimite = false);

/// <summary>Source of plans found by reflection (parameterless constructor).</summary>
internal interface IFarmPlanProvider
{
    IEnumerable<FarmPlan> Plans(GameCatalog data);
}

internal static class FarmPlans
{
    private static readonly List<FarmPlan> Registered = [];

    /// <summary>Doma Castle: ContentFinderCondition 241 (checked by the tests), gear for the expert delivery, level 100 mode.</summary>
    internal static readonly FarmPlan Doma = new("doma", "Château de Doma", FarmCompteur.Sceaux, Ouvrir.Mission(241), null,
    [
        "Mode niveau 100 complet : « Groupe sans restriction » coché, « Synchronisation de niveau » décoché (réglé pour toi si le jeu le permet).",
        "Lance la recherche toi-même dans la fenêtre ouverte : le plugin ne clique jamais sur « S’inscrire ».",
        "À chaque passage, ramasse tout l’équipement : les pièces vertes et bleues se livrent en livraison experte.",
        "Sacs pleins : va chez le sergent de ta Grande Compagnie et livre les objets surlignés en rouge, une ligne après l’autre.",
    ], Illimite: true);

    internal static void Register(FarmPlan plan)
    {
        lock (Registered)
        {
            Registered.RemoveAll(known => known.Id == plan.Id);
            Registered.Add(plan);
        }
    }

    /// <summary>Every plan: the built-in one, the registered ones, then the providers'. A later plan replaces an earlier one with the same id.</summary>
    internal static IReadOnlyList<FarmPlan> All(GameCatalog data)
    {
        var plans = new Dictionary<string, FarmPlan> { [Doma.Id] = Doma };
        lock (Registered)
            foreach (var plan in Registered)
                plans[plan.Id] = plan;
        foreach (var type in typeof(FarmPlans).Assembly.GetTypes().Where(type => !type.IsAbstract && type.IsClass && typeof(IFarmPlanProvider).IsAssignableFrom(type)))
            if (type.GetConstructor(Type.EmptyTypes) is { } constructor)
                foreach (var plan in ((IFarmPlanProvider)constructor.Invoke(null)).Plans(data))
                    plans[plan.Id] = plan;
        return [.. plans.Values];
    }

    /// <summary>The plan whose id equals the query (accents and case ignored); else the only plan whose id or name contains it.</summary>
    internal static FarmPlan? Find(GameCatalog data, string query)
    {
        if (FarmGilsPlanProvider.Dynamic(data, query) is { } computed)   // craft-<item> / recolte-<item> listés par farmgils
            return computed;
        var key = QuestGraph.Normalize(query);
        if (key.Length == 0)
            return null;
        var all = All(data);
        if (all.FirstOrDefault(plan => QuestGraph.Normalize(plan.Id) == key) is { } exact)
            return exact;
        var near = all.Where(plan => QuestGraph.Normalize(plan.Nom).Contains(key, StringComparison.Ordinal)).ToArray();
        return near.Length == 1 ? near[0] : null;
    }

    /// <summary>The recipe row that makes an item (first one), or 0.</summary>
    internal static uint RecipeFor(GameCatalog data, uint itemId) =>
        data.Sheet<Recipe>().FirstOrDefault(row => row.ItemResult.RowId == itemId).RowId;
}
