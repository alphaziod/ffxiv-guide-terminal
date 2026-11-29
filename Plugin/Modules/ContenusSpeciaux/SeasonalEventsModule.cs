// `evenements`: seasonal events running right now, read from the game, with their quests.
//
// The game knows which events are active (GameMain.ActiveFestivals) and which quests belong to
// each event (Quest.Festival). It does not know the end date: the answer says so.

using System.Text.Json;
using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

internal sealed partial class SeasonalEventsModule : IGuideModule
{
    /// <summary>Last non-empty festival reading. Seen in game: 2 festivals at the Gold Saucer, 0 in an instanced
    /// area a few minutes later, so the game does not expose them everywhere: the last reading is kept 48 h.</summary>
    internal sealed record LastFestivals(DateTimeOffset Time, uint Territory, ushort[] Ids);

    private static readonly TimeSpan KeepReading = TimeSpan.FromHours(48);
    private static readonly Dictionary<string, LastFestivals> Memory = [];

    private static string? FileOf(ModuleContext context) => context.StorageDirectory is null ? null
        : Path.Combine(context.StorageDirectory, "evenements", (context.Character.CharacterKey is { Length: > 0 } key ? key : "inconnu") + ".json");

    private static LastFestivals? Load(ModuleContext context)
    {
        if (FileOf(context) is not { } file)
            lock (Memory)
                return Memory.GetValueOrDefault(context.Character.CharacterKey);
        try
        {
            return File.Exists(file) ? JsonSerializer.Deserialize<LastFestivals>(File.ReadAllText(file)) : null;
        }
        catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void Save(ModuleContext context, LastFestivals value)
    {
        if (FileOf(context) is not { } file)
        {
            lock (Memory)
                Memory[context.Character.CharacterKey] = value;
            return;
        }
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(value));
            File.Move(file + ".tmp", file, overwrite: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // Only the cache is missing next time.
        }
    }

    public IReadOnlyCollection<string> Modes => ["evenements"];

    public ModuleNeeds Needs(GuideRequest request) => ModuleNeeds.Quests;

    public GuideReply Run(ModuleContext context, GuideRequest request)
    {
        var snapshot = context.SnapshotAs<SpecialSnapshot>();
        if (snapshot is null)
            return GuideReply.Error(Loc.T("Événements en cours : non lu (le jeu n’a pas répondu). Réessaie une fois connecté."));
        var data = context.Data;
        var active = snapshot.Festivals.Select(festival => (uint)festival.Id).ToHashSet();
        string? cached = null;
        if (active.Count > 0)
            Save(context, new LastFestivals(context.Now, context.Character.TerritoryId, [.. snapshot.Festivals.Select(festival => festival.Id)]));
        else if (Load(context) is { } last && context.Now - last.Time < KeepReading && last.Ids.Length > 0)
        {
            active = last.Ids.Select(id => (uint)id).ToHashSet();
            cached = Loc.F("Le jeu n’expose pas ses fêtes ici ; dernière lecture {0} à {1} (en cache, 48 h au plus).",
                context.Local(last.Time), data.Zone(last.Territory) ?? Loc.T("une autre zone"));
        }
        var quests = data.Sheet<Quest>()
            .Where(quest => quest.Festival.RowId != 0 && active.Contains(quest.Festival.RowId) && !quest.Name.IsEmpty)
            .ToArray();

        var events = quests.GroupBy(quest => quest.Festival.RowId).ToArray();
        var lines = new List<string>
        {
            events.Length == 0 && active.Count > 0
                ? Loc.F("{0} fête(s) active(s) lue(s) dans le jeu (n° {1}), mais aucune quête de la feuille Quest n’y est rattachée · détecté. Voir `actualites` pour l’annonce officielle.", active.Count, string.Join(", ", active.Order()))
                : events.Length == 0
                ? Loc.T("Aucune fête saisonnière active lue dans le jeu · détecté. Les collaborations sans fête du client n’apparaissent pas ici : voir `actualites`.")
                : Loc.F("Événements saisonniers actifs : {0} · détecté (dates de fin : non fournies par le jeu, voir le Lodestone).", events.Length),
        };
        if (cached is not null)
            lines.Insert(1, cached);
        var result = new List<object>();
        foreach (var festival in events)
        {
            var done = festival.Count(quest => context.Character.Completed(quest.RowId));
            var first = festival.OrderBy(quest => quest.RowId).First();
            lines.Add(Loc.F("{0} et quêtes liées — {1}/{2} terminée(s)", first.Name.ExtractText(), done, festival.Count()));
            foreach (var quest in festival.OrderBy(quest => quest.RowId).Take(10))
            {
                var completed = context.Character.Completed(quest.RowId);
                var start = data.StartingPoint(quest);
                var mark = completed ? Loc.T("fait") : Loc.T("à faire");
                lines.Add(start is null || completed ? Loc.F("  [{0}] {1}", mark, quest.Name.ExtractText())
                    : Loc.F("  [{0}] {1} — {2}", mark, quest.Name.ExtractText(), start));
            }
            if (festival.Count() > 10)
                lines.Add(Loc.F("  … et {0} autre(s).", festival.Count() - 10));
            result.Add(new
            {
                evenement = festival.Key,
                quetes = festival.Select(quest => new { id = quest.RowId, nom = quest.Name.ExtractText(), terminee = context.Character.Completed(quest.RowId) }).ToArray(),
            });
        }
        if (events.Length > 0)
            lines.Add(Loc.T("Détail d’une quête (récompenses, prérequis) : `quete NOM`. Les conditions de participation sont celles de la première quête."));
        return new GuideReply(true, lines) { Data = result.Count > 0 ? result : snapshot.Festivals.Select(festival => (object)new { evenement = (uint)festival.Id, phase = festival.Phase, quetes = Array.Empty<object>() }).ToList() };
    }
}
