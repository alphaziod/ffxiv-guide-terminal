// `collection`: progress of every collection (mounts, minions, emotes, hairstyles, orchestrion rolls,
// Triple Triad cards, fashion accessories, glasses, chocobo barding, keepsakes), the missing elements
// and how to get them.

using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

internal sealed partial class CollectionModule : IGuideModule
{
    private const int MaxListed = 25;
    private const int MaxDetailed = 6;

    public IReadOnlyCollection<string> Modes => ["collection"];

    public ModuleNeeds Needs(GuideRequest request) => request.Query.Length > 0 || request.Flag("manquants") ? ModuleNeeds.Quests : ModuleNeeds.None;

    internal sealed record Row(CollectionEntry Entry, bool? Owned, IReadOnlyList<Origin> Origins)
    {
        internal Ease Best => Origins.Count == 0 ? Ease.Unknown : Origins.Min(origin => origin.Ease);
    }

    public GuideReply Run(ModuleContext context, GuideRequest request)
    {
        var catalog = CollectionCatalog.For(context.Data);
        var snapshot = context.SnapshotAs<CollectionSnapshot>();
        var query = request.Query.Trim();
        var listMissing = request.Flag("manquants") || request.Flag("sans-chance") || request.Flag("facile") || request.Flag("solo") || request.Flag("obtenus");

        if (query.Length == 0)
            return Summary(catalog, snapshot, listMissing);

        // "montures", "mini familiers", "emotes danse" -> longest leading words that name a collection.
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (var length = words.Length; length >= 1; length--)
            if (catalog.Find(string.Join(' ', words.Take(length))) is { } kind)
                return Detail(context, request, kind, snapshot, string.Join(' ', words.Skip(length)), listMissing);

        // Free text: look in every collection.
        var matches = new List<(CollectionKind Kind, CollectionEntry Entry)>();
        foreach (var kind in catalog.Kinds)
            matches.AddRange(kind.Entries.Where(entry => Matches(context.Data, entry, query)).Select(entry => (kind, entry)));
        if (matches.Count == 0)
            return GuideReply.Error(Loc.F("Aucune collection ni aucun élément ne correspond à « {0} ». Collections : {1}.", query, string.Join(", ", catalog.Kinds.Select(kind => kind.Display.ToLowerInvariant()))));
        return Search(context, catalog, snapshot, matches, query);
    }

    /// <summary>Name of the element, or of the item that unlocks it, contains the typed words.</summary>
    private static bool Matches(GameCatalog data, CollectionEntry entry, string text) =>
        CollectionsText.Contains(entry.Name, text) || entry.Items.Any(item => CollectionsText.Contains(CollectionCatalog.For(data).ItemName(item), text));

    // ── summary ─────────────────────────────────────────────────────────────

    private static GuideReply Summary(CollectionCatalog catalog, CollectionSnapshot? snapshot, bool listMissing)
    {
        var rows = catalog.Kinds.Select(kind => (Kind: kind, Owned: OwnedCount(kind, snapshot))).ToArray();
        var read = rows.Where(row => row.Owned is not null).ToArray();
        var done = read.Sum(row => row.Owned!.Value);
        var total = read.Sum(row => row.Kind.Entries.Count);
        var lines = new List<string>
        {
            read.Length == 0
                ? Loc.T("Collections : non lu — la liste des éléments débloqués n’est pas disponible (personnage non chargé ?).")
                : read.Length > 1
                    ? Loc.F("Collections — {0}/{1} éléments obtenus ({2}), détecté sur {3} collections.", CollectionsText.Count(done), CollectionsText.Count(total), CollectionsText.Percent(done, total), read.Length)
                    : Loc.F("Collections — {0}/{1} éléments obtenus ({2}), détecté sur {3} collection.", CollectionsText.Count(done), CollectionsText.Count(total), CollectionsText.Percent(done, total), read.Length),
        };
        foreach (var (kind, owned) in rows)
            lines.Add(owned is { } count
? (kind.Entries.Count - count > 1
                    ? Loc.F("  {0} : {1}/{2} ({3}) — {4} manquants", kind.Display, CollectionsText.Count(count), CollectionsText.Count(kind.Entries.Count), CollectionsText.Percent(count, kind.Entries.Count), CollectionsText.Count(kind.Entries.Count - count))
                    : Loc.F("  {0} : {1}/{2} ({3}) — {4} manquant", kind.Display, CollectionsText.Count(count), CollectionsText.Count(kind.Entries.Count), CollectionsText.Percent(count, kind.Entries.Count), CollectionsText.Count(kind.Entries.Count - count)))
                : Loc.F("  {0} : non lu ({1} obtenables, calculé){2}", kind.Display, CollectionsText.Count(kind.Entries.Count), HowToRead(kind.Key)));
        var excluded = rows.Where(row => row.Kind.Excluded > 0).Select(row => $"{row.Kind.Display.ToLowerInvariant()} {row.Kind.Excluded} ({row.Kind.ExclusionDisplay})").ToArray();
        lines.Add(excluded.Length == 0
            ? Loc.T("Les totaux ne comptent que les éléments obtenables (calculé).")
            : Loc.F("Les totaux ne comptent que les éléments obtenables (calculé) ; exclus : {0}.", string.Join(" ; ", excluded)));
        lines.Add(Loc.T("Détail : `collection montures`, `collection montures --manquants [--sans-chance] [--facile]`."));
        if (listMissing)
            lines.Add(Loc.T("Précise une collection pour lister les manquants (ex. `collection montures --manquants`)."));
        return new GuideReply(true, lines)
        {
            Data = new
            {
                collections = rows.Select(row => new
                {
                    type = row.Kind.Key, nom = row.Kind.Label, lu = row.Owned is not null, obtenus = row.Owned,
                    total = row.Kind.Entries.Count, exclus = row.Kind.Excluded,
                    pourcentage = row.Owned is { } count && row.Kind.Entries.Count > 0 ? Math.Round(100d * count / row.Kind.Entries.Count, 1) : (double?)null,
                }).ToArray(),
            },
        };
    }

    /// <summary>What makes the game send an unread list (the title list only arrives once its window was opened).</summary>
    private static string HowToRead(string key) => key switch
    {
        "titres" => Loc.T(" — ouvre une fois la liste des titres en jeu (fenêtre du personnage → Titre), puis relance"),
        _ => "",
    };

    private static int? OwnedCount(CollectionKind kind, CollectionSnapshot? snapshot) =>
        snapshot is not null && snapshot.Unlocked.TryGetValue(kind.Key, out var set) ? kind.Entries.Count(entry => set.Contains(entry.Id)) : null;

    // ── one collection ──────────────────────────────────────────────────────

    private GuideReply Detail(ModuleContext context, GuideRequest request, CollectionKind kind, CollectionSnapshot? snapshot, string text, bool listMissing)
    {
        var noLuck = request.Flag("sans-chance");
        var easy = request.Flag("facile");
        var solo = request.Flag("solo");
        var obtained = request.Flag("obtenus");
        var owned = snapshot is not null && snapshot.Unlocked.TryGetValue(kind.Key, out var set) ? set : null;
        var entries = kind.Entries.Where(entry => text.Length == 0 || Matches(context.Data, entry, text)).ToArray();
        var done = owned is null ? (int?)null : entries.Count(entry => owned.Contains(entry.Id));
        var lines = new List<string>
        {
            done is { } count
                ? (text.Length > 0
                    ? Loc.F("{0} — {1}/{2} ({3}), détecté parmi « {4} ».", kind.Display, CollectionsText.Count(count), CollectionsText.Count(entries.Length), CollectionsText.Percent(count, entries.Length), text)
                    : Loc.F("{0} — {1}/{2} ({3}), détecté.", kind.Display, CollectionsText.Count(count), CollectionsText.Count(entries.Length), CollectionsText.Percent(count, entries.Length)))
                : Loc.F("{0} — non lu : le jeu n’a pas donné la liste des éléments débloqués ({1} obtenables, calculé){2}.", kind.Display, CollectionsText.Count(entries.Length), HowToRead(kind.Key)),
        };
        if (kind.Excluded > 0 && text.Length == 0)
            lines.Add(Loc.F("Total = éléments obtenables seulement ; {0} exclus ({1}).", kind.Excluded, kind.ExclusionDisplay));

        if (owned is null && (listMissing || text.Length > 0))
            lines.Add(Loc.T("Impossible de dire ce qui manque sans cette lecture ; voici les sources de chacun (calculé)."));
        if (obtained && owned is null)
            return GuideReply.Error(Loc.F("{0} : la liste des éléments obtenus n’a pas été lue dans le jeu.", kind.Display));
        var wanted = owned is null ? entries : entries.Where(entry => owned.Contains(entry.Id) == obtained).ToArray();
        var availability = new QuestAvailability(context.Data, context.Character);
        var origins = OriginIndex.For(context.Data);
        var locator = new Locator(context.Data);
        var cache = new Dictionary<uint, IReadOnlyList<Origin>>();
        var rows = wanted.Select(entry => new Row(entry, owned?.Contains(entry.Id), EntryOrigins(context, kind, entry, origins, locator, availability, cache))).ToList();

        if (owned is not null && wanted.Length > 0 && !obtained)
        {
            var split = rows.GroupBy(row => row.Best).OrderBy(group => group.Key)
                .Select(group => $"{group.Count()} {Origin.Label(group.Key)}");
            lines.Add(Loc.F("Manquants : {0} — {1} (calculé).", wanted.Length, string.Join(" · ", split)));
        }

        var filtered = rows.Where(row => (!noLuck || row.Best is Ease.Buy or Ease.Reward) && (!easy || row.Origins.Any(origin => origin.Easy))
                                         && (!solo || row.Origins.Any(origin => origin.Solo == true)))
            // Under --solo, only the solo ways are shown (seen in game: a currency exchange listed first looked like a solo source).
            .Select(row => solo ? row with { Origins = [.. row.Origins.Where(origin => origin.Solo == true)] } : row).ToList();
        var filters = new[]
        {
            noLuck ? Loc.T("sans chance (achat et récompenses garanties)") : null,
            easy ? Loc.T("facile (achat direct ou quête accessible)") : null,
            solo ? Loc.T("solo (achat en gils, quête, tableau des ventes, pêche, récolte ; échanges de monnaie et hauts faits exclus car leur monnaie peut demander un groupe)") : null,
        }.OfType<string>().ToArray();
        if (obtained)
            lines.Add(Loc.F("Obtenus : {0} (détecté).", wanted.Length));
        if (filters.Length > 0)
            lines.Add(Loc.F("Filtre {0} : {1} sur {2}.", string.Join(" + ", filters), filtered.Count, rows.Count));

        if (listMissing || text.Length > 0)
        {
            var detailed = filtered.Count <= MaxDetailed;
            var items = new List<string>();
            foreach (var group in filtered.GroupBy(row => row.Best).OrderBy(group => group.Key))
            {
                items.Add(Loc.F("{0} ({1}) :", Origin.Label(group.Key), group.Count()));
                foreach (var row in group.OrderByDescending(row => row.Origins.Any(origin => origin.Easy)).ThenBy(row => row.Entry.Name, StringComparer.OrdinalIgnoreCase))
                    items.AddRange(Format(context, kind, row, detailed));
            }
            if (filtered.Count == 0)
                lines.Add(obtained && wanted.Length == 0 ? Loc.T("Aucun élément obtenu dans cette collection.")
                    : owned is not null && wanted.Length == 0 ? Loc.T("Rien ne manque : collection complète.") : Loc.T("Aucun élément ne correspond à ces filtres."));
            else
                CollectionsText.AddCapped(lines, items, MaxListed, Loc.F("`collection {0} {1}--manquants` avec un filtre plus précis, ou `--json`", kind.Key, text.Length > 0 ? text + " " : ""));
        }
        else if (wanted.Length > 0)
            lines.Add(Loc.F("Pour la liste : `collection {0} --manquants` (options : --sans-chance, --facile, --solo ; `--obtenus` pour ce que tu as).", kind.Key));
        else if (owned is not null)
            lines.Add(Loc.T("Rien ne manque : collection complète."));

        return new GuideReply(true, lines)
        {
            Data = new
            {
                type = kind.Key, nom = kind.Label, lu = owned is not null, total = entries.Length, obtenus = done,
                pourcentage = done is { } d && entries.Length > 0 ? Math.Round(100d * d / entries.Length, 1) : (double?)null,
                exclus = kind.Excluded,
                manquants = filtered.Take(500).Select(row => new
                {
                    id = row.Entry.Id, nom = row.Entry.Name, difficulte = Origin.FrenchLabel(row.Best), facile = row.Origins.Any(origin => origin.Easy),
                    objets = row.Entry.Items.Select(CollectionCatalog.For(context.Data).ItemName).ToArray(),
                    sources = row.Origins.Select(origin => origin.Text).ToArray(),
                    solo = row.Origins.Any(origin => origin.Solo == true),
                    obtenu = row.Owned,
                }).ToArray(),
            },
        };
    }

    private IReadOnlyList<Origin> EntryOrigins(ModuleContext context, CollectionKind kind, CollectionEntry entry, OriginIndex origins,
        Locator locator, QuestAvailability availability, Dictionary<uint, IReadOnlyList<Origin>> cache)
    {
        var list = new List<Origin>();
        foreach (var item in entry.Items)
        {
            if (!cache.TryGetValue(item, out var found))
                cache[item] = found = origins.Of(item, context.Character, locator, availability);
            list.AddRange(found);
        }
        foreach (var quest in entry.Quests)
            if (context.Data.Sheet<Quest>().GetRowOrDefault(quest) is { } row && !availability.Check(row).Excluded)
            {
                var access = availability.Check(row);
                var done = context.Character.Completed(quest);
                var easy = !done && access.Blockers.Length == 0 && access.Unknowns.Length == 0;
                list.Add(new Origin(Ease.Reward, easy, Loc.F("récompense de {0}", locator.Quest(quest)) + (done ? Loc.T(" (déjà faite)") : easy ? Loc.T(" (accessible)") : ""), Solo: true));
            }
        list.AddRange(ExtraOrigins(context, kind, entry));
        if (list.Count == 0)
            list.Add(new Origin(Ease.Unknown, false, Loc.T("source non répertoriée dans les données du jeu")));
        return [.. list.OrderBy(origin => origin.Ease).ThenByDescending(origin => origin.Easy)];
    }

    private IEnumerable<Origin> ExtraOrigins(ModuleContext context, CollectionKind kind, CollectionEntry entry) => kind.Key switch
    {
        "cartes" => TripleTriadIndex.For(context.Data).CardOrigins(entry.Id),
        // Title from an achievement: guaranteed, but whether it is doable alone depends on the achievement.
        "titres" => CollectionCatalog.For(context.Data).TitleAchievements[entry.Id].Distinct().Take(3)
            .Select(name => new Origin(Ease.Reward, false, Loc.F("récompense du haut fait « {0} »", name))),
        _ => [],
    };

    private static IEnumerable<string> Format(ModuleContext context, CollectionKind kind, Row row, bool detailed)
    {
        var item = row.Entry.Items.Length > 0 ? Loc.F(" (objet : {0})", CollectionCatalog.For(context.Data).ItemName(row.Entry.Items[0])) : "";
        var state = row.Owned is true ? " [" + Loc.T("obtenu") + "]" : "";
        if (!detailed)
        {
            yield return Loc.F("  - {0}{1}{2} : {3}", row.Entry.Name, item, state, row.Origins[0].Text);
            yield break;
        }
        yield return $"  - {row.Entry.Name}{item}{state}";
        foreach (var origin in row.Origins.Take(4))
            yield return Loc.F("      {0} : {1}", Origin.Label(origin.Ease), origin.Text);
    }

    // ── free text ───────────────────────────────────────────────────────────

    private GuideReply Search(ModuleContext context, CollectionCatalog catalog, CollectionSnapshot? snapshot,
        List<(CollectionKind Kind, CollectionEntry Entry)> matches, string query)
    {
        var availability = new QuestAvailability(context.Data, context.Character);
        var origins = OriginIndex.For(context.Data);
        var locator = new Locator(context.Data);
        var cache = new Dictionary<uint, IReadOnlyList<Origin>>();
        var lines = new List<string> { matches.Count > 1 ? Loc.F("{0} éléments correspondent à « {1} ».", matches.Count, query) : Loc.F("1 élément correspond à « {0} ».", query) };
        var detailed = matches.Count <= MaxDetailed;
        var data = new List<object>();
        var rendered = new List<string>();
        foreach (var (kind, entry) in matches)
        {
            bool? owned = snapshot is not null && snapshot.Unlocked.TryGetValue(kind.Key, out var set) ? set.Contains(entry.Id) : null;
            var row = new Row(entry, owned, EntryOrigins(context, kind, entry, origins, locator, availability, cache));
            var state = owned switch { true => Loc.T("obtenu (détecté)"), false => Loc.T("manquant (détecté)"), _ => Loc.T("état non lu") };
            rendered.Add(Loc.F("  - {0} : {1} — {2}", kind.Display, entry.Name, state));
            if (owned != true)
                rendered.AddRange(Format(context, kind, row, detailed).Select(line => line.Replace("  - ", "      ", StringComparison.Ordinal)).Skip(detailed ? 1 : 0).Take(detailed ? 5 : 1));
            data.Add(new { type = kind.Key, id = entry.Id, nom = entry.Name, obtenu = owned, difficulte = Origin.FrenchLabel(row.Best), sources = row.Origins.Select(origin => origin.Text).ToArray() });
        }
        CollectionsText.AddCapped(lines, rendered, MaxListed, Loc.T("précise le nom ou la collection"));
        return new GuideReply(true, lines) { Data = new { recherche = query, resultats = data.Take(200).ToArray() } };
    }
}
