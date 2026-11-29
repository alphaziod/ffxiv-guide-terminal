// `inventaire [NOM]`: where an item is, across every space: bags, armoury, worn gear, saddlebags,
// crystals, key items and retainers. Retainer inventories are only in memory while opened, so each
// reading is saved in a local cache (see RetainerStore).

using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

internal sealed partial class InventaireModule : IGuideModule
{
    private const int MaxItems = 10;
    private const int MaxLines = 25;

    public IReadOnlyCollection<string> Modes => ["inventaire"];

    public GuideReply Run(ModuleContext context, GuideRequest request)
    {
        var snapshot = context.SnapshotAs<InventorySnapshot>();
        var retainers = RetainerStore.Merge(context.StorageDirectory, context.Character.CharacterKey, snapshot, context.Now);
        var holdings = Holdings(snapshot, retainers, context.Now);
        var query = QuestGraph.Normalize(request.Query);
        var lines = new List<string>();
        if (snapshot?.Mine is null && retainers.Count == 0)
            return GuideReply.Error(Loc.T("Inventaire non lu : attends que le personnage soit chargé."));
        var unread = retainers.Where(retainer => retainer.Stacks is null).Select(retainer => retainer.Name).ToArray();

        if (query.Length == 0)
        {
            var bySpace = holdings.GroupBy(holding => holding.Space).OrderByDescending(group => group.Sum(holding => holding.Quantity)).ToArray();
            lines.Add(Loc.F("Inventaire — {0} pile(s) dans {1} espaces ({2} objets différents)", holdings.Count, bySpace.Length, holdings.Select(holding => holding.ItemId).Distinct().Count()) +
                (snapshot?.Mine is null ? Loc.T(", espaces du personnage non lus") : "") + ".");
            foreach (var group in bySpace.Take(MaxLines))
                lines.Add(Loc.F("  {0} : {1} pile(s) · {2} unités · {3}", SystemeText.Space(group.Key), group.Count(), Gil.Number(group.Sum(holding => holding.Quantity)), group.First().Source));
            AddRetainerNotes(lines, retainers, unread, context.Now);
            lines.Add(Loc.T("Chercher un objet : `ffxiv-guide inventaire NOM`."));
            return new GuideReply(true, lines) { Data = new { espaces = bySpace.Select(group => new { espace = group.Key, piles = group.Count(), unites = group.Sum(holding => holding.Quantity) }), servantsNonLus = unread } };
        }

        var ids = holdings.Select(holding => holding.ItemId).Distinct().ToArray();
        var items = context.Data.Sheet<Item>();
        var wanted = uint.TryParse(request.Query.Trim().TrimStart('#'), out var asId) ? asId : 0;
        var found = ids.Select(id => items.GetRowOrDefault(id)).OfType<Item>()
            .Where(item => item.RowId == wanted || QuestGraph.Normalize(item.Name.ExtractText()).Contains(query, StringComparison.Ordinal))
            .OrderByDescending(item => QuestGraph.Normalize(item.Name.ExtractText()) == query).ThenBy(item => item.Name.ExtractText(), StringComparer.Ordinal).ToArray();
        if (found.Length == 0)
        {
            lines.Add(Loc.F("Aucun exemplaire de « {0} » dans les espaces lus.", request.Query));
            AddRetainerNotes(lines, retainers, unread, context.Now);
            if (snapshot?.Mine is null)
                lines.Add(Loc.T("Espaces du personnage : non lus."));
            return new GuideReply(true, lines) { Data = new { requete = request.Query, objets = Array.Empty<object>(), servantsNonLus = unread } };
        }

        lines.Add(found.Length == 1 ? Loc.F("{0} [#{1}] — {2} au total.", found[0].Name.ExtractText(), found[0].RowId, Gil.Number(holdings.Where(h => h.ItemId == found[0].RowId).Sum(h => h.Quantity)))
            : Loc.F("{0} objets possédés correspondent à « {1} » :", found.Length, request.Query));
        var data = new List<object>();
        foreach (var item in found.Take(MaxItems))
        {
            var mine = holdings.Where(holding => holding.ItemId == item.RowId).ToArray();
            if (found.Length > 1)
                lines.Add(Loc.F("{0} [#{1}] — {2} au total", item.Name.ExtractText(), item.RowId, Gil.Number(mine.Sum(holding => holding.Quantity))));
            var places = mine.GroupBy(holding => (holding.Space, holding.Source)).ToArray();
            foreach (var place in places.Take(MaxLines))
            {
                var total = place.Sum(holding => holding.Quantity);
                var hq = place.Where(holding => holding.Hq).Sum(holding => holding.Quantity);
                lines.Add(Loc.F("  {0} : {1}{2} · {3}", SystemeText.Space(place.Key.Space), Gil.Number(total), hq > 0 ? Loc.F(" (dont {0} HQ)", Gil.Number(hq)) : "", place.Key.Source));
            }
            data.Add(new
            {
                objet = item.RowId, nom = item.Name.ExtractText(), total = mine.Sum(holding => holding.Quantity),
                espaces = places.Select(place => new { espace = place.Key.Space, quantite = place.Sum(holding => holding.Quantity), source = place.Key.Source }),
            });
        }
        if (found.Length > MaxItems)
            lines.Add(SystemeText.More(found.Length - MaxItems, Loc.T("précise le nom")));
        AddRetainerNotes(lines, retainers, unread, context.Now);
        return new GuideReply(true, lines) { Data = new { requete = request.Query, objets = data, servantsNonLus = unread } };
    }

    /// <summary>One entry per stack, from the player's spaces and from the retainers (live or cached).</summary>
    internal sealed record Holding(uint ItemId, int Quantity, bool Hq, string Space, string Source);

    internal static List<Holding> Holdings(InventorySnapshot? snapshot, IReadOnlyList<RetainerView> retainers, DateTimeOffset now)
    {
        var list = new List<Holding>();
        if (snapshot?.Mine is { } mine)
            list.AddRange(mine.Select(stack => new Holding(stack.ItemId, stack.Quantity, stack.Hq, stack.Space, Loc.T("détecté"))));
        foreach (var retainer in retainers.Where(retainer => retainer.Stacks is not null))
        {
            var source = RetainerStore.Provenance(retainer.StacksLive, retainer.StacksReadAt, now);
            list.AddRange(retainer.Stacks!.Select(stack => new Holding(stack.ItemId, stack.Quantity, stack.Hq, $"servant {retainer.Name}", source)));
        }
        return list;
    }

    private static void AddRetainerNotes(List<string> lines, IReadOnlyList<RetainerView> retainers, string[] unread, DateTimeOffset now)
    {
        if (retainers.Count == 0)
        {
            lines.Add(Loc.T("Servants : liste non lue (parle à une sonnette d’appel une fois) ; leurs inventaires ne sont pas comptés."));
            return;
        }
        var cached = retainers.Where(retainer => retainer.Stacks is not null && !retainer.StacksLive).ToArray();
        if (cached.Length > 0)
            lines.Add(Loc.F("Servants en cache : {0}.", string.Join(" ; ", cached.Select(retainer => $"{retainer.Name}, {RetainerStore.CacheNote(retainer.StacksReadAt, now)}"))));
        foreach (var name in unread)
            lines.Add(Loc.F("Servant {0} : {1} (ses objets ne sont pas comptés).", name, RetainerStore.OpenRetainersHint));
    }

    /// <summary>The "Répartition" line added to `objet`: where the copies are, or nothing when nothing is known.</summary>
    internal static IEnumerable<string> Breakdown(GameCatalog data, ICharacter character, string? storage, DateTimeOffset now, uint itemId)
    {
        var snapshot = character.ModuleSnapshot as InventorySnapshot;
        var retainers = RetainerStore.Merge(storage, character.CharacterKey, snapshot, now);
        if (snapshot is null && retainers.Count == 0)
            yield break;
        var holdings = Holdings(snapshot, retainers, now).Where(holding => holding.ItemId == itemId).ToArray();
        var unread = retainers.Where(retainer => retainer.Stacks is null).Select(retainer => retainer.Name).ToArray();
        var note = unread.Length > 0 ? Loc.F(" (servants non lus : {0} — {1})", string.Join(", ", unread), RetainerStore.OpenRetainersHint) : "";
        if (holdings.Length == 0)
        {
            if (snapshot is not null)
                yield return Loc.F("Répartition : aucun exemplaire dans les espaces lus{0}.", note);
            yield break;
        }
        var parts = holdings.GroupBy(holding => (holding.Space, holding.Source))
            .Select(group => $"{SystemeText.Space(group.Key.Space)} {Gil.Number(group.Sum(holding => holding.Quantity))}{(group.Key.Source == Loc.T("détecté") ? "" : $" [{group.Key.Source}]")}");
        yield return Loc.F("Répartition : {0}{1}.", string.Join(" · ", parts), note);
    }
}
