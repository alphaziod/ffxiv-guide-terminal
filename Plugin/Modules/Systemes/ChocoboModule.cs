// `chocobo`: companion rank and experience, barding, commands, feeds. Skill learning state is not
// exposed by the game structures, so only the skill points are shown.

using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

internal sealed partial class ChocoboModule : IGuideModule
{
    private const int Cap = 20;

    public IReadOnlyCollection<string> Modes => ["chocobo"];

    public GuideReply Run(ModuleContext context, GuideRequest request)
    {
        var data = context.Data;
        if (context.SnapshotAs<ChocoboSnapshot>() is not { } chocobo)
            return GuideReply.Error("Chocobo non lu : le jeu ne fournit pas les données du compagnon pour l’instant.");
        if (chocobo.Rank <= 0)
            return GuideReply.Error("Chocobo non lu ou pas encore obtenu : invoque ton compagnon une fois (rang 0 lu en mémoire).");

        var lines = new List<string>();
        var ranks = data.Sheet<BuddyRank>();
        // The last row of the sheet is the top rank (no experience needed to go further).
        var maxRank = ranks.Max(row => row.RowId);
        var needed = chocobo.Rank >= (int)maxRank ? 0 : (long)(ranks.GetRowOrDefault((uint)chocobo.Rank)?.ExpRequired ?? 0);
        lines.Add($"Chocobo compagnon — rang {chocobo.Rank}/{maxRank} · {chocobo.Stars} étoile(s) · {chocobo.SkillPoints} point(s) de compétence · détecté.");
        if (chocobo.Rank >= (int)maxRank)
            lines.Add("Expérience : rang maximum atteint.");
        else if (needed > 0)
            lines.Add($"Expérience : {Gil.Number(chocobo.CurrentXp)} / {Gil.Number(needed)} ({Gil.Rate(chocobo.CurrentXp * 100d / needed)} %) · il manque {Gil.Number(Math.Max(0, needed - chocobo.CurrentXp))} pour le rang {chocobo.Rank + 1} · détecté (seuil calculé depuis la feuille BuddyRank).");
        else
            lines.Add($"Expérience : {Gil.Number(chocobo.CurrentXp)} · seuil du rang suivant absent des données.");
        lines.Add(chocobo.TimeLeft > 0
            ? $"Temps de compagnon restant : {(int)(chocobo.TimeLeft / 60)} min {(int)(chocobo.TimeLeft % 60)} s · détecté."
            : "Temps de compagnon restant : aucun (chocobo non invoqué) · détecté.");

        var feeds = data.Sheet<BuddyItem>().Where(row => row.Item.RowId > 0 && row.UseTraining && row.Status > 0)
            .Select(row => (Row: row.RowId, Item: SystemeText.ItemName(data, row.Item.RowId))).Where(feed => !feed.Item.StartsWith("objet #", StringComparison.Ordinal)).ToArray();
        var favourite = data.Sheet<BuddyItem>().GetRowOrDefault((uint)chocobo.FavoriteFeed);
        lines.Add(favourite is { } feed && feed.Item.RowId > 0
            ? $"Nourriture préférée : {SystemeText.ItemName(data, feed.Item.RowId)} · détecté (index {chocobo.FavoriteFeed} de la feuille BuddyItem)."
            : $"Nourriture préférée : index {chocobo.FavoriteFeed} sans objet associé dans les données.");
        if (feeds.Length > 0)
            lines.Add($"Légumes d’entraînement : {string.Join(", ", feeds.Select(feed => feed.Item))} · calculé.");

        var barding = data.Sheet<BuddyEquip>().Where(row => row.RowId > 0 && !row.Name.IsEmpty).ToArray();
        if (chocobo.UnlockedBarding is { } owned)
        {
            var have = barding.Where(row => owned.Contains(row.RowId)).Select(row => SystemeText.Clean(row.Name.ExtractText())).ToArray();
            lines.Add($"Bardes : {have.Length}/{barding.Length} débloquées · détecté.");
            foreach (var name in have.Take(Cap))
                lines.Add($"  {name}");
            if (have.Length > Cap)
                lines.Add("  " + SystemeText.More(have.Length - Cap, "`--json` pour la liste complète"));
        }
        else
            lines.Add($"Bardes : état non lisible avec cette version du jeu ({barding.Length} dans les données).");

        var actions = data.Sheet<BuddyAction>().Where(row => row.RowId > 0 && !row.Name.IsEmpty).OrderBy(row => row.Sort).ToArray();
        if (chocobo.UnlockedCommands is { } commands)
            lines.Add($"Ordres : {string.Join(", ", actions.Where(row => commands.Contains(row.RowId)).Select(row => row.Name.ExtractText()))} · détecté ({commands.Count}/{actions.Length} débloqués).");
        lines.Add("Compétences apprises : non lisibles (le jeu ne donne que les points de compétence disponibles).");

        return new GuideReply(true, lines)
        {
            Data = new
            {
                rang = chocobo.Rank, rangMax = maxRank, experience = chocobo.CurrentXp, experienceRequise = needed, etoiles = chocobo.Stars, pointsDeCompetence = chocobo.SkillPoints,
                tempsRestantSecondes = chocobo.TimeLeft, nourriturePreferee = favourite?.Item.RowId, bardesDebloquees = chocobo.UnlockedBarding?.Count, bardesTotal = barding.Length,
            },
        };
    }
}
