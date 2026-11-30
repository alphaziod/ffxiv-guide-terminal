// Bridge between `farmgils` (its FarmGilsPlan records: activation data of each listed method) and the generic farm mode
// (FarmPlan). `farm <id>` therefore starts any method shown by `farmgils`: fixed ids (alea, roulettes, chasse…), and the
// computed ones `craft-<item>` / `recolte-<item>`, built on the fly from the item id.

using System.Text.RegularExpressions;
using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

internal sealed partial class FarmGilsPlanProvider : IFarmPlanProvider
{
    private static readonly (string Id, string Name)[] Fixed =
    [
        ("alea", "ALÉA"), ("roulettes", "Missions aléatoires"), ("chasse", "Contrats de chasse"), ("chasse-elite", "Chasse élite"),
        ("mandats", "Mandats"), ("livraisons", "Livraisons"), ("approvisionnement", "Approvisionnement"), ("servants", "Servants"),
        ("carte-recolte", "Carte au trésor récoltée"), ("cartes-possedees", "Cartes au trésor possédées"), ("journal-defis", "Journal des défis"),
        ("escadron-prioritaire", "Escadron : missions prioritaires"), ("role-recherche", "Recherche de rôle"),
        ("arbitrage", "Arbitrage entre mondes"), ("butin-desync", "Butin de donjons sans synchronisation"), ("cartes-desync", "Cartes sans synchronisation"),
    ];

    // Sans limite de temps ni d'allocation : on peut les enchaîner en boucle (les autres ont une limite quotidienne / hebdomadaire).
    private static readonly HashSet<string> Unlimited = ["alea", "butin-desync", "arbitrage"];

    public IEnumerable<FarmPlan> Plans(GameCatalog data) => Fixed.Select(f => Convert(FarmGilsPlans.For(f.Id, Loc.T(f.Name))));

    internal static FarmPlan Convert(FarmGilsPlan p) => new(p.Id, p.Name, FarmCompteur.Gils, p.Open.Kind switch
    {
        FarmOpenKind.Mission => Ouvrir.Mission(p.Open.Id),
        FarmOpenKind.Recette => Ouvrir.Recette(p.Open.Id),
        FarmOpenKind.Recolte => Ouvrir.Recolte(p.Open.Id),
        FarmOpenKind.Carte => Ouvrir.Carte(p.Open.Territory, (float)p.Open.X, (float)p.Open.Y),
        _ => Ouvrir.Aucune,
    }, p.TargetItems, p.Steps,
        Illimite: Unlimited.Contains(p.Id) || p.Id.StartsWith("craft-", StringComparison.Ordinal) || p.Id.StartsWith("recolte-", StringComparison.Ordinal));

    [GeneratedRegex(@"^\s*(craft|recolte)-(\d+)\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex Computed();

    /// <summary>`craft-<item>` / `recolte-<item>` as listed by farmgils; null for any other query.</summary>
    internal static FarmPlan? Dynamic(GameCatalog data, string query)
    {
        var m = Computed().Match(query);
        if (!m.Success || !uint.TryParse(m.Groups[2].Value, out var item))
            return null;
        var name = data.Sheet<Item>().GetRowOrDefault(item)?.Name.ExtractText();
        if (string.IsNullOrWhiteSpace(name))
            return null;
        return m.Groups[1].Value.Equals("craft", StringComparison.OrdinalIgnoreCase)
            ? Convert(FarmGilsPlans.Craft(item, name, Loc.T("ton artisan"), Loc.T("voir la recette"), 10))
            : Convert(FarmGilsPlans.Gather(item, name, Loc.T("ton récolteur"), false));
    }
}
