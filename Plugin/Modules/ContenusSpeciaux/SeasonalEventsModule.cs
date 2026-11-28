// `evenements`: seasonal events running right now, read from the game, with their quests.
//
// The game knows which events are active (GameMain.ActiveFestivals) and which quests belong to
// each event (Quest.Festival). It does not know the end date: the answer says so.

using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

internal sealed partial class SeasonalEventsModule : IGuideModule
{
    public IReadOnlyCollection<string> Modes => ["evenements"];

    public ModuleNeeds Needs(GuideRequest request) => ModuleNeeds.Quests;

    public GuideReply Run(ModuleContext context, GuideRequest request)
    {
        var snapshot = context.SnapshotAs<SpecialSnapshot>();
        if (snapshot is null)
            return GuideReply.Error("Événements en cours : non lu (le jeu n’a pas répondu). Réessaie une fois connecté.");
        var data = context.Data;
        var active = snapshot.Festivals.Select(festival => (uint)festival.Id).ToHashSet();
        var quests = data.Sheet<Quest>()
            .Where(quest => quest.Festival.RowId != 0 && active.Contains(quest.Festival.RowId) && !quest.Name.IsEmpty)
            .ToArray();

        var events = quests.GroupBy(quest => quest.Festival.RowId).ToArray();
        var lines = new List<string>
        {
            events.Length == 0 && active.Count > 0
                ? $"{active.Count} fête(s) active(s) lue(s) dans le jeu (n° {string.Join(", ", active.Order())}), mais aucune quête de la feuille Quest n’y est rattachée · détecté. Voir `actualites` pour l’annonce officielle."
                : events.Length == 0
                ? "Aucune fête saisonnière active lue dans le jeu · détecté. Les collaborations sans fête du client n’apparaissent pas ici : voir `actualites`."
                : $"Événements saisonniers actifs : {events.Length} · détecté (dates de fin : non fournies par le jeu, voir le Lodestone).",
        };
        var result = new List<object>();
        foreach (var festival in events)
        {
            var done = festival.Count(quest => context.Character.Completed(quest.RowId));
            var first = festival.OrderBy(quest => quest.RowId).First();
            lines.Add($"{first.Name.ExtractText()} et quêtes liées — {done}/{festival.Count()} terminée(s)");
            foreach (var quest in festival.OrderBy(quest => quest.RowId).Take(10))
            {
                var completed = context.Character.Completed(quest.RowId);
                var start = data.StartingPoint(quest);
                lines.Add($"  [{(completed ? "fait" : "à faire")}] {quest.Name.ExtractText()}" + (start is null || completed ? "" : $" — {start}"));
            }
            if (festival.Count() > 10)
                lines.Add($"  … et {festival.Count() - 10} autre(s).");
            result.Add(new
            {
                evenement = festival.Key,
                quetes = festival.Select(quest => new { id = quest.RowId, nom = quest.Name.ExtractText(), terminee = context.Character.Completed(quest.RowId) }).ToArray(),
            });
        }
        if (events.Length > 0)
            lines.Add("Détail d’une quête (récompenses, prérequis) : `quete NOM`. Les conditions de participation sont celles de la première quête.");
        return new GuideReply(true, lines) { Data = result.Count > 0 ? result : snapshot.Festivals.Select(festival => (object)new { evenement = (uint)festival.Id, phase = festival.Phase, quetes = Array.Empty<object>() }).ToList() };
    }
}
