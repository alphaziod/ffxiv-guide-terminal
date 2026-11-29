// `exploration`: the exploration notebook (vistas to observe with an emote at a given place, time and weather).

using System.Runtime.CompilerServices;
using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

/// <summary>Vistas already completed (null = not read).</summary>
/// <param name="LogState">PlayerState.SightseeingLogUnlockState (0 = sightseeing log not unlocked yet), null when not read.</param>
/// <param name="DirectCount">Vistas found by PlayerState.IsAdventureComplete (second, direct reading), null when not read.</param>
internal sealed record ExplorationSnapshot(IReadOnlySet<uint>? Done, byte? LogState = null, int? DirectCount = null);

internal sealed record Vista(uint Id, string Name, string Description, string Impression, uint Territory, string Zone, string Region, string Expansion,
    uint ExpansionOrder, Level Level, uint EmoteId, string Emote, int MinTime, int MaxTime, uint WeatherId, string? Weather, int MinLevel);

internal sealed class VistaCatalog
{
    private static readonly LanguageCache<VistaCatalog> Cache = new();
    internal static VistaCatalog For(GameCatalog data) => Cache.Get(data, static key => new VistaCatalog(key));

    internal IReadOnlyList<Vista> All { get; }

    private VistaCatalog(GameCatalog data)
    {
        var levels = data.Sheet<Level>();
        var territories = data.Sheet<TerritoryType>();
        var expansions = data.Sheet<ExVersion>();
        var maps = data.Sheet<Map>();
        var emotes = data.Sheet<Emote>();
        var weathers = data.Sheet<Weather>();
        var list = new List<Vista>();
        foreach (var row in data.Sheet<Adventure>().Where(row => !row.Name.IsEmpty && row.Level.RowId > 0))
        {
            if (levels.GetRowOrDefault(row.Level.RowId) is not { Territory.RowId: > 0 } level)
                continue;
            var territory = territories.GetRowOrDefault(level.Territory.RowId);
            var map = maps.GetRowOrDefault(level.Map.RowId > 0 ? level.Map.RowId : territory?.Map.RowId ?? 0);
            var zone = data.Place(row.PlaceName.RowId) ?? data.Zone(level.Territory.RowId) ?? "zone inconnue";
            var region = data.Place(map?.PlaceNameRegion.RowId ?? 0) ?? data.Place(territory?.PlaceNameRegion.RowId ?? 0) ?? "région inconnue";
            var expansion = expansions.GetRowOrDefault(territory?.ExVersion.RowId ?? 0);
            // The "Unknown0" column holds a Weather row: cross-checked against the vista texts (rain, fog, clear skies…).
            var weather = row.Unknown0 > 0 ? weathers.GetRowOrDefault(row.Unknown0)?.Name.ExtractText() : null;
            list.Add(new Vista(row.RowId, row.Name.ExtractText(), row.Description.ExtractText(), row.Impression.ExtractText(), level.Territory.RowId, zone, region,
                expansion?.Name.ExtractText() is { Length: > 0 } name ? name : "extension inconnue", expansion?.RowId ?? 99, level,
                row.Emote.RowId, emotes.GetRowOrDefault(row.Emote.RowId)?.Name.ExtractText() ?? "", row.MinTime, row.MaxTime, row.Unknown0, weather, row.MinLevel));
        }
        All = list;
    }
}

internal sealed partial class ExplorationModule : IGuideModule
{
    private const int MaxListed = 25;
    private const int MaxPins = 12;

    public IReadOnlyCollection<string> Modes => ["exploration"];

    public ModuleNeeds Needs(GuideRequest request) => ModuleNeeds.Teleports;

    public GuideReply Run(ModuleContext context, GuideRequest request)
    {
        var vistas = VistaCatalog.For(context.Data).All;
        var done = context.SnapshotAs<ExplorationSnapshot>()?.Done;
        var query = CollectionsText.Without(request.Query, "manquants", "carte");
        var onlyMissing = request.Flag("manquants") || CollectionsText.HasWord(request, "manquants");
        var wantMap = request.Flag("carte") || CollectionsText.HasWord(request, "carte");

        var lines = new List<string>();
        var total = vistas.Count;
        var owned = done is null ? (int?)null : vistas.Count(vista => done.Contains(vista.Id));
        lines.Add(owned is { } count
            ? Loc.F("Exploration — {0}/{1} panoramas observés ({2}), détecté.", count, total, CollectionsText.Percent(count, total))
            : Loc.F("Exploration — non lu : le jeu n’a pas donné l’état du carnet d’exploration ({0} panoramas dans les données, calculé).", total));
        var snapshotRead = context.SnapshotAs<ExplorationSnapshot>();
        if (owned == 0 && snapshotRead?.DirectCount > 0)
            lines.Add(Loc.F("Attention : la lecture directe de la mémoire du jeu trouve {0} panorama(s) vu(s), l’interface Dalamud 0 : le compte ci-dessus est sans doute faux.", snapshotRead.DirectCount));
        if (owned == 0 && snapshotRead?.LogState == 0)
            lines.Add(Loc.T("Le carnet d’exploration n’est pas encore débloqué sur ce personnage (état lu dans le jeu) : 0 ne veut pas dire « aucun panorama vu »."));

        IEnumerable<Vista> scope = vistas;
        string? label = null;
        if (query.Length > 0)
        {
            var byZone = vistas.Where(vista => CollectionsText.Contains(vista.Zone, query) || CollectionsText.Contains(vista.Region, query)
                || CollectionsText.Contains(vista.Expansion, query) || ExpansionAlias(vista.ExpansionOrder, query)).ToArray();
            var byName = vistas.Where(vista => CollectionsText.Contains(vista.Name, query)).ToArray();
            // A zone, region or expansion wins; otherwise the typed words name a vista.
            scope = byZone.Length > 0 ? byZone : byName;
            if (!scope.Any())
                return GuideReply.Error(Loc.F("Aucun panorama, zone, région ni extension ne correspond à « {0} ». Extensions : {1}.", query, string.Join(", ", vistas.Select(vista => Loc.T(vista.Expansion)).Distinct())));
            label = query;
        }
        else if (wantMap)
        {
            var here = vistas.Where(vista => vista.Territory == context.Character.TerritoryId).ToArray();
            if (here.Length == 0)
                return GuideReply.Error(Loc.T("Aucun panorama dans la zone actuelle. Précise une zone : `exploration Noscea centrale --carte`."));
            scope = here;
            label = context.Data.Zone(context.Character.TerritoryId) ?? Loc.T("zone actuelle");
            lines.Add(Loc.F("Zone actuelle : {0}.", label));
        }

        var scoped = scope.ToArray();
        if (label is not null)
        {
            var scopedDone = done is null ? (int?)null : scoped.Count(vista => done.Contains(vista.Id));
            lines.Add(scopedDone is { } sd
                ? Loc.F("« {0} » : {1}/{2} ({3}), détecté.", label, sd, scoped.Length, CollectionsText.Percent(sd, scoped.Length))
                : Loc.F("« {0} » : {1} panoramas (état non lu).", label, scoped.Length));
        }
        else
        {
            AddBreakdown(lines, Loc.T("Par extension"), vistas.GroupBy(vista => (vista.ExpansionOrder, vista.Expansion)).OrderBy(group => group.Key.ExpansionOrder)
                .Select(group => (Loc.T(group.Key.Expansion), group.AsEnumerable())), done);
            lines.Add(Loc.T("Détail : `exploration EXTENSION`, `exploration ZONE`, `exploration --manquants`, `exploration ZONE --carte`."));
        }
        if (label is not null && scoped.Select(vista => vista.Region).Distinct().Count() > 1)
            AddBreakdown(lines, Loc.T("Par région"), scoped.GroupBy(vista => vista.Region).OrderBy(group => group.Key).Select(group => (Loc.T(group.Key), group.AsEnumerable())), done);

        var show = onlyMissing && done is not null ? scoped.Where(vista => !done.Contains(vista.Id)).ToArray() : scoped;
        if (onlyMissing && done is null)
            lines.Add(Loc.T("Impossible de dire ce qui manque sans cette lecture ; voici les panoramas (calculé)."));
        if (label is not null || onlyMissing)
        {
            var locator = new Locator(context.Data);
            var detailed = show.Length <= 8;
            var rows = show.Select(vista => Describe(context, locator, vista, done, detailed)).SelectMany(row => row).ToArray();
            if (show.Length == 0)
                lines.Add(Loc.T("Aucun panorama à afficher : tout est observé."));
            else
                CollectionsText.AddCapped(lines, rows, detailed ? MaxListed * 2 : MaxListed, Loc.T("précise la zone ou `--json`"));
        }

        if (wantMap)
        {
            var targets = (done is null ? scoped : scoped.Where(vista => !done.Contains(vista.Id))).ToArray();
            var pins = targets.Take(MaxPins).Select(vista => context.Data.Pin(vista.Level, vista.Name)).ToList();
            if (pins.Count == 0)
                lines.Add(Loc.T("Carte : aucun panorama manquant à marquer."));
            else if (context.Map is null)
                lines.Add(Loc.T("Carte : indisponible dans ce contexte."));
            else
            {
                var error = context.Map.Show(pins, Loc.F("Exploration — {0}", label ?? Loc.T("panoramas")));
                lines.Add(error ?? (pins.Count > 1
                    ? Loc.F("Carte : {0} marqueurs posés{1}.", pins.Count, MoreTargets(targets.Length))
                    : Loc.F("Carte : {0} marqueur posé{1}.", pins.Count, MoreTargets(targets.Length))));
            }
        }

        return new GuideReply(true, lines)
        {
            Data = new
            {
                lu = done is not null, total, observes = owned, etatCarnet = snapshotRead?.LogState, lectureDirecte = snapshotRead?.DirectCount,
                pourcentage = owned is { } o && total > 0 ? Math.Round(100d * o / total, 1) : (double?)null,
                extensions = vistas.GroupBy(vista => vista.Expansion).Select(group => new { nom = group.Key, total = group.Count(), observes = done is null ? (int?)null : group.Count(vista => done.Contains(vista.Id)) }).ToArray(),
                panoramas = show.Take(200).Select(vista => new
                {
                    id = vista.Id, nom = vista.Name, zone = vista.Zone, region = vista.Region, extension = vista.Expansion, emote = vista.Emote,
                    observe = done?.Contains(vista.Id), heures = Hours(vista), meteo = vista.Weather,
                    position = context.Data.Position(vista.Level),
                }).ToArray(),
            },
        };
    }

    private static string MoreTargets(int targets) => targets > MaxPins
        ? Loc.F(" (les {0} premiers sur {1} ; précise la zone)", MaxPins, targets)
        : "";

    private static bool ExpansionAlias(uint order, string query) => CollectionsText.Key(query) switch
    {
        "arr" or "a realm reborn" or "base" => order == 0,
        "hw" => order == 1,
        "stb" => order == 2,
        "shb" => order == 3,
        "ew" => order == 4,
        "dt" => order == 5,
        _ => false,
    };

    private static void AddBreakdown(List<string> lines, string title, IEnumerable<(string Name, IEnumerable<Vista> Items)> groups, IReadOnlySet<uint>? done)
    {
        lines.Add(Loc.F("{0} :", title));
        foreach (var (name, items) in groups)
        {
            var all = items.ToArray();
            var finished = done is null ? (int?)null : all.Count(vista => done.Contains(vista.Id));
            lines.Add(finished is { } n ? Loc.F("  {0} : {1}/{2} ({3})", name, n, all.Length, CollectionsText.Percent(n, all.Length)) : Loc.F("  {0} : {1} panoramas (non lu)", name, all.Length));
        }
    }

    /// <summary>"de 8h00 à 11h59 (heure d’Éorzéa)", or null when the sheet gives no time condition.</summary>
    internal static string? Hours(Vista vista)
    {
        if (vista.MinTime == 0 && vista.MaxTime == 0)
            return null;
        static string Clock(int value) => $"{value / 100}h{value % 100:00}";
        return Loc.F("de {0} à {1} (heure d’Éorzéa)", Clock(vista.MinTime), Clock(vista.MaxTime));
    }

    private static IEnumerable<string> Describe(ModuleContext context, Locator locator, Vista vista, IReadOnlySet<uint>? done, bool detailed)
    {
        var state = done is null ? Loc.T("état non lu") : done.Contains(vista.Id) ? Loc.T("observé") : Loc.T("manquant");
        var zone = Loc.T(vista.Zone);
        var region = Loc.T(vista.Region);
        var expansion = Loc.T(vista.Expansion);
        var where = context.Data.Position(vista.Level) ?? zone;
        var hours = Hours(vista);
        if (!detailed)
        {
            yield return $"  - {vista.Name} [{state}] — {where} · {vista.Emote}{(hours is null ? "" : $" · {hours}")}{(vista.Weather is null ? "" : " · " + Loc.F("météo estimée : {0}", vista.Weather))}";
            yield break;
        }
        yield return $"  - {vista.Name} [{state}] — {zone}, {region} ({expansion})";
        yield return Loc.F("      Lieu : {0}", locator.Describe(vista.Level) ?? where);
        var noCondition = Loc.T("aucune condition dans les données");
        yield return Loc.F("      Émote : {0} · heures : {1} · météo : {2}", vista.Emote.Length > 0 ? vista.Emote : Loc.T("non renseignée"), hours ?? noCondition,
            vista.Weather is null ? noCondition : Loc.F("{0} (estimé : colonne non nommée du carnet, recoupée avec les textes)", vista.Weather));
        yield return Loc.F("      Niveau minimum : {0}.", vista.MinLevel > 0 ? vista.MinLevel.ToString() : Loc.T("aucun"));
    }
}
