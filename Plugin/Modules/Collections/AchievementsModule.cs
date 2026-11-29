// `hauts-faits`: progress of the achievements (global, per kind and category), the ones that are
// close to completion when the game lets us compute it, and their rewards (titles, items).

using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

/// <summary>Achievements and titles read by the game (null parts = not read).</summary>
/// <param name="ListLoaded">The game only has the achievement list once the window was opened.</param>
/// <param name="Collections">Collection counts used to measure collection achievements (mounts, minions…).</param>
internal sealed record AchievementSnapshot(bool ListLoaded, IReadOnlySet<uint>? Complete, bool TitleListLoaded, IReadOnlySet<uint>? Titles,
    CollectionSnapshot? Collections);

internal sealed record AchievementInfo(uint Id, string Name, string Description, uint Kind, string KindName, uint Category, string CategoryName,
    int Points, uint Type, uint[] Data, uint TitleId, uint ItemId);

internal sealed class AchievementCatalog
{
    /// <summary>Kind of achievements that new characters can no longer earn.</summary>
    internal const uint LegacyKindId = 13;

    private static readonly LanguageCache<AchievementCatalog> Cache = new();
    internal static AchievementCatalog For(GameCatalog data) => Cache.Get(data, static key => new AchievementCatalog(key));

    internal IReadOnlyList<AchievementInfo> All { get; }
    internal int Unused { get; }
    internal int Legacy { get; }

    private AchievementCatalog(GameCatalog data)
    {
        var categories = data.Sheet<AchievementCategory>();
        var kinds = data.Sheet<AchievementKind>();
        var rows = data.Sheet<Achievement>().Where(row => row.RowId > 0 && !row.Name.IsEmpty).ToArray();
        var list = new List<AchievementInfo>();
        foreach (var row in rows.OrderBy(row => row.Order).ThenBy(row => row.RowId))
        {
            var category = categories.GetRowOrDefault(row.AchievementCategory.RowId);
            if (category is not { RowId: > 0 } found || kinds.GetRowOrDefault(found.AchievementKind.RowId) is not { } kind || kind.Name.IsEmpty)
                continue;
            list.Add(new AchievementInfo(row.RowId, row.Name.ExtractText(), row.Description.ExtractText(), kind.RowId, kind.Name.ExtractText(),
                found.RowId, found.Name.ExtractText(), row.Points, row.Type, [.. row.Data.Select(entry => entry.RowId)], row.Title.RowId, row.Item.RowId));
        }
        Unused = rows.Length - list.Count;
        Legacy = list.Count(info => info.Kind == LegacyKindId);
        All = list;
    }

    /// <summary>Achievements counted in the totals: everything but the Legacy kind.</summary>
    internal IEnumerable<AchievementInfo> Obtainable => All.Where(info => info.Kind != LegacyKindId);
}

internal sealed partial class AchievementsModule : IGuideModule
{
    private const int MaxListed = 25;
    // The wording of the achievement is in the game language: one alternative per language (fr, en, de, ja).
    private static readonly Regex MinionCount = new(@"^(?:Obtenir (\d+) mascottes différentes\.|Obtain (\d+) minions\.|(\d+) verschiedene Begleiter erworben\.|ミニオンを(\d+)種類集める)$", RegexOptions.Compiled);
    private static readonly Regex CardCount = new(@"^(?:Obtenir (\d+) cartes de Triple Triade différentes\.|Obtain (\d+) unique Triple Triad cards\.|(\d+) verschiedene Triple Triad-Karten erhalten\.|トリプルトライアドのカードを(\d+)種類入手する)$", RegexOptions.Compiled);
    private static readonly Regex OrchestrionCount = new(@"^(?:Ajouter (\d+) rouleaux différents à votre liste de morceaux pour orchestrion\.|Add (\d+) unique music rolls to your orchestrion\.|Dem Orchestrion (\d+) Musikstücke hinzugefügt\.|オーケストリオン譜面帳に、(\d+)種類の楽曲を登録する)$", RegexOptions.Compiled);
    private static readonly Regex MountCount = new(@"^(?:Obtenir (\d+) montures(?: différentes)?\.|Obtain (\d+) (?:different )?mounts\.)$", RegexOptions.Compiled);

    public IReadOnlyCollection<string> Modes => ["hauts-faits"];

    public GuideReply Run(ModuleContext context, GuideRequest request)
    {
        var catalog = AchievementCatalog.For(context.Data);
        var snapshot = context.SnapshotAs<AchievementSnapshot>();
        var wantNear = CollectionsText.HasWord(request, "proches");
        var wantRewards = CollectionsText.HasWord(request, "recompenses");
        var filter = CollectionsText.Without(request.Query, "proches", "recompenses");
        var all = catalog.Obtainable.ToList();
        var scope = all.Where(info => filter.Length == 0 || CollectionsText.Contains(info.CategoryName, filter) || CollectionsText.Contains(info.KindName, filter)).ToList();
        if (scope.Count == 0)
            scope = [.. all.Where(info => CollectionsText.Contains(info.Name, filter))];
        if (scope.Count == 0)
            return GuideReply.Error(Loc.F("Aucune catégorie ni aucun haut fait ne correspond à « {0} ». Types : {1}.", filter, string.Join(", ", all.Select(info => info.KindName).Distinct())));

        if (snapshot is not { ListLoaded: true, Complete: { } complete })
        {
            var lines = new List<string>
            {
                Loc.T("Hauts faits — non lu : ouvre la fenêtre des hauts faits une fois (le jeu ne charge la liste qu’à ce moment-là), puis relance la commande."),
                filter.Length > 0
                    ? Loc.F("{0} hauts faits obtenables dans les données du jeu pour « {1} » (calculé).", CollectionsText.Count(scope.Count), filter)
                    : Loc.F("{0} hauts faits obtenables dans les données du jeu (calculé).", CollectionsText.Count(scope.Count)),
            };
            if (wantNear)
                lines.Add(Loc.T("« proches » demande la liste lue : impossible sans elle."));
            return new GuideReply(true, lines) { Data = new { lu = false, total = scope.Count } };
        }

        var done = scope.Count(info => complete.Contains(info.Id));
        var points = scope.Where(info => complete.Contains(info.Id)).Sum(info => info.Points);
        var output = new List<string>
        {
            filter.Length > 0
                ? Loc.F("Hauts faits « {0} » — {1}/{2} ({3}), détecté ; {4} points (calculé).", filter, CollectionsText.Count(done), CollectionsText.Count(scope.Count), CollectionsText.Percent(done, scope.Count), CollectionsText.Count(points))
                : Loc.F("Hauts faits — {0}/{1} ({2}), détecté ; {3} points (calculé).", CollectionsText.Count(done), CollectionsText.Count(scope.Count), CollectionsText.Percent(done, scope.Count), CollectionsText.Count(points)),
        };
        if (catalog.Legacy > 0 && filter.Length == 0)
            output.Add(Loc.F("{0} hauts faits Legacy (plus obtenables) et {1} lignes sans catégorie sont exclus des totaux.", catalog.Legacy, catalog.Unused));

        object? extra = null;
        if (wantNear)
            extra = Near(context, output, scope, complete, snapshot);
        else if (wantRewards)
            extra = Rewards(context, output, scope, complete, snapshot);
        else
        {
            var groups = filter.Length == 0 ? scope.GroupBy(info => info.KindName) : scope.GroupBy(info => info.CategoryName);
            foreach (var group in groups)
            {
                var finished = group.Count(info => complete.Contains(info.Id));
                output.Add(Loc.F("  {0} : {1}/{2} ({3})", group.Key, finished, group.Count(), CollectionsText.Percent(finished, group.Count())));
            }
            if (filter.Length > 0)
            {
                var open = scope.Where(info => !complete.Contains(info.Id)).ToList();
                if (open.Count > 0)
                {
                    output.Add(Loc.F("À faire ({0}) :", open.Count));
                    CollectionsText.AddCapped(output, [.. open.Select(info => $"  - {info.Name} — {info.Description}")], MaxListed, Loc.T("précise la catégorie ou le nom"));
                }
            }
            else
                output.Add(Loc.T("Détail : `hauts-faits NOM_DE_CATÉGORIE`, `hauts-faits proches`, `hauts-faits recompenses`."));
        }
        return new GuideReply(true, output)
        {
            Data = new
            {
                lu = true, total = scope.Count, termines = done, points,
                pourcentage = scope.Count > 0 ? Math.Round(100d * done / scope.Count, 1) : 0d,
                categories = scope.GroupBy(info => info.CategoryName).Select(group => new { nom = group.Key, total = group.Count(), termines = group.Count(info => complete.Contains(info.Id)) }).ToArray(),
                details = extra,
            },
        };
    }

    // ── near completion ─────────────────────────────────────────────────────

    private sealed record NearRow(AchievementInfo Info, int Done, int Target, string Unit);

    private static object Near(ModuleContext context, List<string> output, List<AchievementInfo> scope, IReadOnlySet<uint> complete, AchievementSnapshot snapshot)
    {
        var counts = new Dictionary<string, int>();
        if (snapshot.Collections is { } collections)
            foreach (var (key, set) in collections.Unlocked)
                counts[key] = set.Count;
        var rows = new List<NearRow>();
        var catalog = AchievementCatalog.For(context.Data);
        var byId = catalog.All.ToDictionary(info => info.Id);
        foreach (var info in scope.Where(info => !complete.Contains(info.Id)))
        {
            // Composite achievements: "accomplir les hauts faits X et Y" (type 2, Data = the sub-achievements).
            if (info.Type == 2 && info.Data.Where(id => id > 0).ToArray() is { Length: > 0 } parts && parts.All(byId.ContainsKey))
            {
                // Without any finished part there is no progress to talk about.
                if (parts.Any(complete.Contains))
                    rows.Add(new NearRow(info, parts.Count(complete.Contains), parts.Length, "hauts faits"));
                continue;
            }
            // Collection counters: only when the wording is exactly "get N <collection>", so the count is known to be the same thing we detect.
            (string Key, string Unit, Regex Pattern)[] templates =
            [
                ("mini-familiers", "mini-familiers", MinionCount), ("cartes", "cartes", CardCount),
                ("orchestrions", "partitions", OrchestrionCount), ("montures", "montures", MountCount),
            ];
            foreach (var (key, unit, pattern) in templates)
                if (pattern.Match(info.Description) is { Success: true } match && counts.TryGetValue(key, out var have))
                    rows.Add(new NearRow(info, have, int.Parse(match.Groups.Cast<Group>().Skip(1).First(group => group.Success).Value), unit));
        }
        var near = rows.Where(row => row.Done < row.Target).OrderBy(row => row.Target - row.Done).ThenBy(row => row.Info.Name, StringComparer.OrdinalIgnoreCase).ToList();
        if (near.Count == 0)
            output.Add(Loc.T("Aucun haut fait « proche » calculable : le jeu ne donne pas les compteurs (ennemis vaincus, PGS gagnés…). Seuls les hauts faits de collection lus ou composés d’autres hauts faits sont calculables."));
        else
        {
            output.Add(Loc.F("Proches de la fin ({0}, calculé à partir des collections et hauts faits détectés ; les autres compteurs ne sont pas lisibles) :", near.Count));
            CollectionsText.AddCapped(output, [.. near.Select(row => Loc.F("  - {0} ({1}) — {2}/{3} {4}, reste {5}", row.Info.Name, row.Info.CategoryName, row.Done, row.Target, Loc.T(row.Unit), row.Target - row.Done))], MaxListed, "`--json`");
        }
        return near.Select(row => new { id = row.Info.Id, nom = row.Info.Name, actuel = row.Done, objectif = row.Target, unite = row.Unit }).ToArray();
    }

    // ── rewards ─────────────────────────────────────────────────────────────

    private static object Rewards(ModuleContext context, List<string> output, List<AchievementInfo> scope, IReadOnlySet<uint> complete, AchievementSnapshot snapshot)
    {
        var titles = context.Data.Sheet<Title>();
        var items = context.Data.Sheet<Item>();
        var rows = new List<(AchievementInfo Info, string Reward, bool Done)>();
        foreach (var info in scope.Where(info => info.TitleId > 0 || info.ItemId > 0))
        {
            var parts = new List<string>();
            if (info.TitleId > 0 && titles.GetRowOrDefault(info.TitleId) is { } title)
            {
                var masculine = title.Masculine.ExtractText();
                var feminine = title.Feminine.ExtractText();
                var name = masculine == feminine || feminine.Length == 0 ? masculine : $"{masculine} / {feminine}";
                var state = snapshot.TitleListLoaded && snapshot.Titles is { } owned ? (owned.Contains(info.TitleId) ? Loc.T("titre obtenu, détecté") : Loc.T("titre non obtenu, détecté")) : Loc.T("état du titre non lu : ouvre la fenêtre des titres une fois");
                parts.Add(Loc.F("titre « {0} » ({1})", name, state));
            }
            if (info.ItemId > 0 && items.GetRowOrDefault(info.ItemId)?.Name.ExtractText() is { Length: > 0 } itemName)
                parts.Add(Loc.F("objet « {0} »", itemName));
            if (parts.Count > 0)
                rows.Add((info, string.Join(" + ", parts), complete.Contains(info.Id)));
        }
        var open = rows.Where(row => !row.Done).ToList();
        output.Add(Loc.F("Récompenses : {0} hauts faits donnent un titre ou un objet, dont {1} pas encore terminés.", rows.Count, open.Count));
        CollectionsText.AddCapped(output, [.. open.Select(row => $"  - {row.Info.Name} — {row.Reward}")], MaxListed, Loc.T("`hauts-faits recompenses CATÉGORIE`"));
        return rows.Take(300).Select(row => new { id = row.Info.Id, nom = row.Info.Name, termine = row.Done, recompense = row.Reward }).ToArray();
    }
}
