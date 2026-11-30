// Activation data of every `farmgils` method: a short stable id, what to open, the target items and the quick steps.
// The generic `farm <id>` mode (inventory snapshot, "Gils +N" counter) reads these records; nothing here starts a farm.

namespace GuideFFXIVTerminal;

internal enum FarmOpenKind { Aucune, Mission, Recette, Recolte, Carte }

/// <summary>What the game window to open is: nothing, a duty (content finder id), a recipe (result item), a gathering item, or a map spot.</summary>
internal sealed record FarmOpen(FarmOpenKind Kind, uint Id = 0, uint Territory = 0, double X = 0, double Y = 0)
{
    internal static readonly FarmOpen Aucune = new(FarmOpenKind.Aucune);
    internal static FarmOpen Mission(uint cfcId) => new(FarmOpenKind.Mission, cfcId);
    internal static FarmOpen Recette(uint itemId) => new(FarmOpenKind.Recette, itemId);
    internal static FarmOpen Recolte(uint itemId) => new(FarmOpenKind.Recolte, itemId);
    internal static FarmOpen Carte(uint territory, double x, double y) => new(FarmOpenKind.Carte, 0, territory, x, y);
}

/// <summary>The counter a farm session shows (only gils for now).</summary>
internal enum FarmCounter { Gils }

/// <param name="Id">Short and stable: activity key, "craft-ITEM", "recolte-ITEM", "arbitrage"…</param>
/// <param name="TargetItems">Items whose count matters for the session (empty when only gils count).</param>
/// <param name="Steps">3 to 5 short steps, translated.</param>
internal sealed record FarmGilsPlan(string Id, string Name, FarmCounter Counter, FarmOpen Open, uint[] TargetItems, string[] Steps)
{
    internal string Activation => "ffxiv-guide farm " + Id;
}

internal static class FarmGilsPlans
{
    /// <summary>Plan of a tracked activity (key of the activity catalog) or of a fixed method id.</summary>
    internal static FarmGilsPlan For(string id, string name) => new(id, name, FarmCounter.Gils, FarmOpen.Aucune, [], Steps(id));

    internal static FarmGilsPlan Craft(uint resultItem, string name, string job, string ingredients, int crafts) =>
        new("craft-" + resultItem, name, FarmCounter.Gils, FarmOpen.Recette(resultItem), [resultItem],
        [
            Loc.F("Ouvre le carnet de fabrication ({0}) et cherche « {1} ».", job, name),
            Loc.F("Achète les ingrédients ({0}) chez le PNJ ou au tableau des ventes, pour ≈ {1} fabrications.", ingredients, crafts),
            Loc.T("Fabrique en série en qualité normale ; évite de lancer une longue macro pour un gain de qualité inutile."),
            Loc.T("Mets en vente un peu sous le plus bas prix, par petits lots, et évite de casser le marché."),
        ]);

    internal static FarmGilsPlan Gather(uint item, string name, string job, bool timed) =>
        new("recolte-" + item, name, FarmCounter.Gils, FarmOpen.Recolte(item), [item],
        [
            Loc.F("Passe en {0} et vérifie le niveau requis pour « {1} ».", job, name),
            Loc.F("Trouve un point de récolte : `ffxiv-guide objet {0}` donne les lieux.", name),
            timed ? Loc.T("Ce point est chronométré : sois sur place à l’heure d’apparition, sinon passe au suivant.") : Loc.T("Point normal sans horaire : enchaîne les nœuds proches sans te déplacer loin."),
            Loc.T("Vends par lots au tableau des ventes en dessous du plus bas prix ; ne vends pas plus que la demande du jour."),
        ]);

    private static string[] Steps(string id) => id switch
    {
        "chasse" => [Loc.T("Prends les contrats de chasse du jour chez le PNJ de ta compagnie."), Loc.T("Va dans les zones indiquées et tue seulement les cibles du contrat."), Loc.T("Rends les contrats terminés d’un coup pour la récompense."), Loc.T("Évite de commencer un contrat dont la zone est trop loin.")],
        "approvisionnement" => [Loc.T("Ouvre l’approvisionnement de ta compagnie et choisis l’objet demandé."), Loc.T("Fabrique ou récolte seulement ce qui est demandé."), Loc.T("Livre l’objet au PNJ d’approvisionnement."), Loc.T("Évite de livrer de la qualité normale si le PNJ demande de la haute qualité.")],
        "carte-recolte" => [Loc.T("Récolte une carte au trésor avec ton récolteur."), Loc.T("Lis-la à l’endroit indiqué par la carte."), Loc.T("Creuse sur place et ouvre le coffre."), Loc.T("Évite de la lire sans avoir de quoi la finir : elle est liée à son lieu.")],
        "servants" => [Loc.T("Ouvre la cloche de ta maison et choisis les tâches des servants."), Loc.T("Lance des tâches longues avant de t’absenter."), Loc.T("Récupère le butin au retour et vends-le."), Loc.T("Évite de laisser des servants inactifs.")],
        "mandats" => [Loc.T("Prends les mandats du jour chez le PNJ de mandats."), Loc.T("Fabrique ou récolte les objets demandés."), Loc.T("Rends les mandats d’un coup."), Loc.T("Évite les mandats dont les objets sont trop chers à produire.")],
        "livraisons" => [Loc.T("Prends les livraisons de la compagnie."), Loc.T("Prépare les objets demandés en une seule session."), Loc.T("Livre-les d’un coup."), Loc.T("Évite de fabriquer à perte : compare avec `transfo`.")],
        "chasse-elite" => [Loc.T("Ouvre le journal de chasse élite de ta compagnie."), Loc.T("Rejoins le groupe à l’endroit de l’apparition."), Loc.T("Tue la cible et récupère la récompense."), Loc.T("Évite d’y aller seul : la cible demande un groupe.")],
        "journal-defis" => [Loc.T("Ouvre le journal des défis."), Loc.T("Choisis les défis réalisables en une session."), Loc.T("Réclame la récompense après chaque défi."), Loc.T("Évite les défis qui demandent un groupe complet.")],
        "escadron-prioritaire" => [Loc.T("Ouvre le menu de l’escadron."), Loc.T("Lance la mission prioritaire."), Loc.T("Récupère la récompense à la fin."), Loc.T("Évite de la relancer avant la fin du temps imparti.")],
        "role-recherche" => [Loc.T("Ouvre l’outil de mission et choisis la recherche de rôle."), Loc.T("Rejoins avec le rôle le plus demandé."), Loc.T("Termine la mission pour la récompense."), Loc.T("Évite de quitter en cours : le bonus est perdu.")],
        "cartes-possedees" => [Loc.T("Prends la carte au trésor de ton inventaire."), Loc.T("Rends-toi à l’endroit lu sur la carte, en groupe si possible."), Loc.T("Ouvre le coffre ou le donjon de trésor."), Loc.T("Évite d’y aller seul si la carte demande un groupe.")],
        "alea" => [Loc.T("Ouvre l’outil de mission, onglet ALÉA."), Loc.T("Lance l’ALÉA du jour avec le rôle demandé."), Loc.T("Termine la mission pour la récompense et le bonus."), Loc.T("Évite de quitter avant la fin.")],
        "roulettes" => [Loc.T("Ouvre l’outil de mission, onglet missions aléatoires."), Loc.T("Prends d’abord les roulettes du jour pas encore faites."), Loc.T("Termine chaque mission pour toucher le bonus."), Loc.T("Évite de quitter avant la fin.")],
        "arbitrage" => [Loc.T("Lance `ffxiv-guide arbitrage --budget MONTANT`."), Loc.T("Achète l’objet sur le monde le moins cher."), Loc.T("Reviens sur ton monde et revends-le."), Loc.T("Évite les objets sans ventes régulières.")],
        "butin-desync" => [Loc.T("Choisis un ancien donjon avec `ffxiv-guide butin BOSS`."), Loc.T("Entre en désynchronisé."), Loc.T("Ramasse le butin vendable à chaque boss."), Loc.T("Évite les objets sans demande : vérifie avec `liquidite`.")],
        "cartes-desync" => [Loc.T("Prends des cartes au trésor de ton inventaire."), Loc.T("Entre en désynchronisé dans le donjon de trésor."), Loc.T("Ouvre les coffres et ramasse le butin."), Loc.T("Évite d’y aller sans groupe.")],
        _ => [Loc.T("Ouvre l’activité depuis `ffxiv-guide activite`."), Loc.T("Suis les étapes indiquées par la méthode."), Loc.T("Récupère la récompense, puis vends le butin.")],
    };
}
