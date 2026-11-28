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
    internal const string LegacyKind = "Legacy";

    private static readonly ConditionalWeakTable<GameCatalog, AchievementCatalog> Cache = new();
    internal static AchievementCatalog For(GameCatalog data) => Cache.GetValue(data, static key => new AchievementCatalog(key));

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
        Legacy = list.Count(info => info.KindName == LegacyKind);
        All = list;
    }

    /// <summary>Achievements counted in the totals: everything but the Legacy kind.</summary>
    internal IEnumerable<AchievementInfo> Obtainable => All.Where(info => info.KindName != LegacyKind);
}

internal sealed partial class AchievementsModule : IGuideModule
{
    private const int MaxListed = 25;
    private static readonly Regex MinionCount = new(@"^Obtenir (\d+) mascottes différentes\.$", RegexOptions.Compiled);
    private static readonly Regex CardCount = new(@"^Obtenir (\d+) cartes de Triple Triade différentes\.$", RegexOptions.Compiled);
    private static readonly Regex OrchestrionCount = new(@"^Ajouter (\d+) rouleaux différents à votre liste de morceaux pour orchestrion\.$", RegexOptions.Compiled);
    private static readonly Regex MountCount = new(@"^Obtenir (\d+) montures( différentes)?\.$", RegexOptions.Compiled);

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
            return GuideReply.Error($"Aucune catégorie ni aucun haut fait ne correspond à « {filter} ». Types : {string.Join(", ", all.Select(info => info.KindName).Distinct())}.");

        if (snapshot is not { ListLoaded: true, Complete: { } complete })
        {
            var lines = new List<string>
            {
                $"Hauts faits — non lu : ouvre la fenêtre des hauts faits une fois (le jeu ne charge la liste qu’à ce moment-là), puis relance la commande.",
                $"{CollectionsText.Count(scope.Count)} hauts faits obtenables dans les données du jeu{(filter.Length > 0 ? $" pour « {filter} »" : "")} (calculé).",
            };
            if (wantNear)
                lines.Add("« proches » demande la liste lue : impossible sans elle.");
            return new GuideReply(true, lines) { Data = new { lu = false, total = scope.Count } };
        }

        var done = scope.Count(info => complete.Contains(info.Id));
        var points = scope.Where(info => complete.Contains(info.Id)).Sum(info => info.Points);
        var output = new List<string>
        {
            $"Hauts faits{(filter.Length > 0 ? $" « {filter} »" : "")} — {CollectionsText.Count(done)}/{CollectionsText.Count(scope.Count)} ({CollectionsText.Percent(done, scope.Count)}), détecté ; {CollectionsText.Count(points)} points (calculé).",
        };
        if (catalog.Legacy > 0 && filter.Length == 0)
            output.Add($"{catalog.Legacy} hauts faits Legacy (plus obtenables) et {catalog.Unused} lignes sans catégorie sont exclus des totaux.");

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
                output.Add($"  {group.Key} : {finished}/{group.Count()} ({CollectionsText.Percent(finished, group.Count())})");
            }
            if (filter.Length > 0)
            {
                var open = scope.Where(info => !complete.Contains(info.Id)).ToList();
                if (open.Count > 0)
                {
                    output.Add($"À faire ({open.Count}) :");
                    CollectionsText.AddCapped(output, [.. open.Select(info => $"  - {info.Name} — {info.Description}")], MaxListed, "précise la catégorie ou le nom");
                }
            }
            else
                output.Add("Détail : `hauts-faits NOM_DE_CATÉGORIE`, `hauts-faits proches`, `hauts-faits recompenses`.");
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
                    rows.Add(new NearRow(info, have, int.Parse(match.Groups[1].Value), unit));
        }
        var near = rows.Where(row => row.Done < row.Target).OrderBy(row => row.Target - row.Done).ThenBy(row => row.Info.Name, StringComparer.OrdinalIgnoreCase).ToList();
        if (near.Count == 0)
            output.Add("Aucun haut fait « proche » calculable : le jeu ne donne pas les compteurs (ennemis vaincus, PGS gagnés…). Seuls les hauts faits de collection lus ou composés d’autres hauts faits sont calculables.");
        else
        {
            output.Add($"Proches de la fin ({near.Count}, calculé à partir des collections et hauts faits détectés ; les autres compteurs ne sont pas lisibles) :");
            CollectionsText.AddCapped(output, [.. near.Select(row => $"  - {row.Info.Name} ({row.Info.CategoryName}) — {row.Done}/{row.Target} {row.Unit}, reste {row.Target - row.Done}")], MaxListed, "`--json`");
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
                var state = snapshot.TitleListLoaded && snapshot.Titles is { } owned ? (owned.Contains(info.TitleId) ? "titre obtenu, détecté" : "titre non obtenu, détecté") : "état du titre non lu : ouvre la fenêtre des titres une fois";
                parts.Add($"titre « {name} » ({state})");
            }
            if (info.ItemId > 0 && items.GetRowOrDefault(info.ItemId)?.Name.ExtractText() is { Length: > 0 } itemName)
                parts.Add($"objet « {itemName} »");
            if (parts.Count > 0)
                rows.Add((info, string.Join(" + ", parts), complete.Contains(info.Id)));
        }
        var open = rows.Where(row => !row.Done).ToList();
        output.Add($"Récompenses : {rows.Count} hauts faits donnent un titre ou un objet, dont {open.Count} pas encore terminés.");
        CollectionsText.AddCapped(output, [.. open.Select(row => $"  - {row.Info.Name} — {row.Reward}")], MaxListed, "`hauts-faits recompenses CATÉGORIE`");
        return rows.Take(300).Select(row => new { id = row.Info.Id, nom = row.Info.Name, termine = row.Done, recompense = row.Reward }).ToArray();
    }
}
