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
            return GuideReply.Error(Loc.T("Chocobo non lu : le jeu ne fournit pas les données du compagnon pour l’instant."));
        if (chocobo.Rank <= 0)
            return GuideReply.Error(Loc.T("Chocobo non lu ou pas encore obtenu : invoque ton compagnon une fois (rang 0 lu en mémoire)."));

        var lines = new List<string>();
        var ranks = data.Sheet<BuddyRank>();
        // The last row of the sheet is the top rank (no experience needed to go further).
        var maxRank = ranks.Max(row => row.RowId);
        var needed = chocobo.Rank >= (int)maxRank ? 0 : (long)(ranks.GetRowOrDefault((uint)chocobo.Rank)?.ExpRequired ?? 0);
        lines.Add(Loc.F("Chocobo compagnon — rang {0}/{1} · {2} étoile(s) · {3} point(s) de compétence · détecté.", chocobo.Rank, maxRank, chocobo.Stars, chocobo.SkillPoints));
        if (chocobo.Rank >= (int)maxRank)
            lines.Add(Loc.T("Expérience : rang maximum atteint."));
        else if (needed > 0)
            lines.Add(Loc.F("Expérience : {0} / {1} ({2} %) · il manque {3} pour le rang {4} · détecté (seuil calculé depuis la feuille BuddyRank).", Gil.Number(chocobo.CurrentXp), Gil.Number(needed), Gil.Rate(chocobo.CurrentXp * 100d / needed), Gil.Number(Math.Max(0, needed - chocobo.CurrentXp)), chocobo.Rank + 1));
        else
            lines.Add(Loc.F("Expérience : {0} · seuil du rang suivant absent des données.", Gil.Number(chocobo.CurrentXp)));
        lines.Add(chocobo.TimeLeft > 0
            ? Loc.F("Temps de compagnon restant : {0} min {1} s · détecté.", (int)(chocobo.TimeLeft / 60), (int)(chocobo.TimeLeft % 60))
            : Loc.T("Temps de compagnon restant : aucun (chocobo non invoqué) · détecté."));

        var feeds = data.Sheet<BuddyItem>().Where(row => row.Item.RowId > 0 && row.UseTraining && row.Status > 0
                && data.Sheet<Item>().GetRowOrDefault(row.Item.RowId) is { Name.IsEmpty: false })
            .Select(row => (Row: row.RowId, Item: SystemeText.ItemName(data, row.Item.RowId))).ToArray();
        var favourite = data.Sheet<BuddyItem>().GetRowOrDefault((uint)chocobo.FavoriteFeed);
        lines.Add(favourite is { } feed && feed.Item.RowId > 0
            ? Loc.F("Nourriture préférée : {0} · détecté (index {1} de la feuille BuddyItem).", SystemeText.ItemName(data, feed.Item.RowId), chocobo.FavoriteFeed)
            : Loc.F("Nourriture préférée : index {0} sans objet associé dans les données.", chocobo.FavoriteFeed));
        if (feeds.Length > 0)
            lines.Add(Loc.F("Légumes d’entraînement : {0} · calculé.", string.Join(", ", feeds.Select(feed => feed.Item))));

        var barding = data.Sheet<BuddyEquip>().Where(row => row.RowId > 0 && !row.Name.IsEmpty).ToArray();
        if (chocobo.UnlockedBarding is { } owned)
        {
            var have = barding.Where(row => owned.Contains(row.RowId)).Select(row => SystemeText.Clean(row.Name.ExtractText())).ToArray();
            lines.Add(Loc.F("Bardes : {0}/{1} débloquées · détecté.", have.Length, barding.Length));
            foreach (var name in have.Take(Cap))
                lines.Add($"  {name}");
            if (have.Length > Cap)
                lines.Add("  " + SystemeText.More(have.Length - Cap, Loc.T("`--json` pour la liste complète")));
        }
        else
            lines.Add(Loc.F("Bardes : état non lisible avec cette version du jeu ({0} dans les données).", barding.Length));

        var actions = data.Sheet<BuddyAction>().Where(row => row.RowId > 0 && !row.Name.IsEmpty).OrderBy(row => row.Sort).ToArray();
        if (chocobo.UnlockedCommands is { } commands)
            lines.Add(Loc.F("Ordres : {0} · détecté ({1}/{2} débloqués).", string.Join(", ", actions.Where(row => commands.Contains(row.RowId)).Select(row => row.Name.ExtractText())), commands.Count, actions.Length));
        lines.Add(Loc.T("Compétences apprises : non lisibles (le jeu ne donne que les points de compétence disponibles)."));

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
