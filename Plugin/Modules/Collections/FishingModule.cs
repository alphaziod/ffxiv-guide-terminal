// `peche`: the fishing log (fish caught or missing, fishing spots, spearfishing).
//
// Log ids: PlayerState.IsFishCaught takes a FishParameter row (only rows with IsInLog), and
// IsSpearfishCaught a SpearfishingItem row (the game subtracts 20000 itself). The game data holds no
// time or weather condition for fish: the answer says so instead of guessing.

using System.Numerics;
using System.Runtime.CompilerServices;
using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

/// <summary>Fish and spearfish caught, by log id (null = not read).</summary>
internal sealed record FishingSnapshot(IReadOnlySet<uint>? Caught, IReadOnlySet<uint>? Speared);

internal sealed record FishSpot(string Name, string Zone, string Region, uint Territory, Vector2? World, string? Coordinates, int Level, bool Rare, bool Shadow);

/// <param name="LogId">FishParameter row (fish) or SpearfishingItem row (spearfish).</param>
internal sealed record FishInfo(uint LogId, uint ItemId, string Name, bool Spear, string Expansion, uint ExpansionOrder, IReadOnlyList<FishSpot> Spots);

internal sealed class FishCatalog
{
    private static readonly LanguageCache<FishCatalog> Cache = new();
    internal static FishCatalog For(GameCatalog data) => Cache.Get(data, static key => new FishCatalog(key));

    internal IReadOnlyList<FishInfo> All { get; }

    private FishCatalog(GameCatalog data)
    {
        var items = data.Sheet<Item>();
        var territories = data.Sheet<TerritoryType>();
        var expansions = data.Sheet<ExVersion>();
        var maps = data.Sheet<Map>();

        (string Expansion, uint Order) Expansion(uint territory)
        {
            var row = expansions.GetRowOrDefault(territories.GetRowOrDefault(territory)?.ExVersion.RowId ?? 0);
            return row is { } found && !found.Name.IsEmpty ? (found.Name.ExtractText(), found.RowId) : ("Sans point répertorié", 99);
        }
        string Region(uint territory) => data.Place(maps.GetRowOrDefault(territories.GetRowOrDefault(territory)?.Map.RowId ?? 0)?.PlaceNameRegion.RowId ?? 0) ?? "";
        string? Coordinates(uint territory, Vector2? world) =>
            world is { } position ? data.Coordinates(territories.GetRowOrDefault(territory)?.Map.RowId ?? 0, position) : null;
        // Fishing spots and spearfishing notebooks store pixels on the 2048 x 2048 map texture.
        Vector2? Pixels(uint territory, float x, float y)
        {
            if (x == 0 && y == 0 || maps.GetRowOrDefault(territories.GetRowOrDefault(territory)?.Map.RowId ?? 0) is not { SizeFactor: > 0 } map)
                return null;
            var scale = map.SizeFactor / 100f;
            return new Vector2((x - 1024f) / scale - map.OffsetX, (y - 1024f) / scale - map.OffsetY);
        }

        var list = new List<FishInfo>();
        var spotsByItem = data.Sheet<FishingSpot>().Where(spot => spot.TerritoryType.RowId > 0)
            .SelectMany(spot => spot.Item.Where(item => item.RowId > 0).Select(item => (Item: item.RowId, Spot: spot)))
            .ToLookup(pair => pair.Item, pair => pair.Spot);
        foreach (var fish in data.Sheet<FishParameter>().Where(row => row.RowId > 0 && row.IsInLog && row.Item.RowId > 0))
        {
            if (items.GetRowOrDefault(fish.Item.RowId) is not { } item || item.Name.IsEmpty)
                continue;
            var spots = spotsByItem[fish.Item.RowId].Select(spot =>
            {
                var world = Pixels(spot.TerritoryType.RowId, spot.X, spot.Z);
                return new FishSpot(data.Place(spot.PlaceName.RowId) ?? "point de pêche", data.Zone(spot.TerritoryType.RowId) ?? "", Region(spot.TerritoryType.RowId),
                    spot.TerritoryType.RowId, world, Coordinates(spot.TerritoryType.RowId, world), spot.GatheringLevel, spot.Rare, false);
            }).ToArray();
            var (expansion, order) = spots.Length > 0 ? Expansion(spots[0].Territory) : ("Sans point répertorié", 99u);
            list.Add(new FishInfo(fish.RowId, fish.Item.RowId, item.Name.ExtractText(), false, expansion, order, spots));
        }

        // Spearfishing: each SpearfishingItem is listed in the base of the notebooks (gathering spots) where it lives.
        var notebooks = data.Sheet<SpearfishingNotebook>().Where(notebook => notebook.TerritoryType.RowId > 0).ToArray();
        var bases = data.Sheet<GatheringPointBase>();
        var notebooksByFish = notebooks.SelectMany(notebook => (bases.GetRowOrDefault(notebook.GatheringPointBase.RowId)?.Item.Select(item => item.RowId) ?? [])
            .Where(id => id > 0).Select(id => (Fish: id, Notebook: notebook))).ToLookup(pair => pair.Fish, pair => pair.Notebook);
        foreach (var fish in data.Sheet<SpearfishingItem>().Where(row => row.IsVisible && row.Item.RowId > 0))
        {
            if (items.GetRowOrDefault(fish.Item.RowId) is not { } item || item.Name.IsEmpty)
                continue;
            var spots = notebooksByFish[fish.RowId].Select(notebook =>
            {
                var world = Pixels(notebook.TerritoryType.RowId, notebook.X, notebook.Y);
                return new FishSpot(data.Place(notebook.PlaceName.RowId) ?? "point de pêche au harpon", data.Zone(notebook.TerritoryType.RowId) ?? "", Region(notebook.TerritoryType.RowId),
                    notebook.TerritoryType.RowId, world, Coordinates(notebook.TerritoryType.RowId, world), notebook.GatheringLevel, false, notebook.IsShadowNode);
            }).ToArray();
            var (expansion, order) = spots.Length > 0 ? Expansion(spots[0].Territory) : ("Sans point répertorié", 99u);
            list.Add(new FishInfo(fish.RowId, fish.Item.RowId, item.Name.ExtractText(), true, expansion, order, spots));
        }
        All = list;
    }
}

internal sealed partial class FishingModule : IGuideModule
{
    private const int MaxListed = 25;
    private const int MaxPins = 12;
    private static string NoConditions => Loc.T("non disponible dans les données du jeu");

    public IReadOnlyCollection<string> Modes => ["peche"];

    public GuideReply Run(ModuleContext context, GuideRequest request)
    {
        var fish = FishCatalog.For(context.Data).All;
        var snapshot = context.SnapshotAs<FishingSnapshot>();
        var query = CollectionsText.Without(request.Query, "manquants", "carte");
        var onlyMissing = request.Flag("manquants") || CollectionsText.HasWord(request, "manquants");
        var wantMap = request.Flag("carte") || CollectionsText.HasWord(request, "carte");

        bool? Caught(FishInfo info) => info.Spear ? snapshot?.Speared?.Contains(info.LogId) : snapshot?.Caught?.Contains(info.LogId);
        var line = new List<string>();
        int? Count(bool spear) => (spear ? snapshot?.Speared : snapshot?.Caught) is null ? null : fish.Count(info => info.Spear == spear && Caught(info) == true);
        var line1 = new[] { (Spear: false, Label: Loc.T("poissons du carnet de pêche")), (Spear: true, Label: Loc.T("poissons à la foëne")) }
            .Select(entry => Count(entry.Spear) is { } n
                ? Loc.F("{0}/{1} {2} ({3})", n, fish.Count(info => info.Spear == entry.Spear), entry.Label, CollectionsText.Percent(n, fish.Count(info => info.Spear == entry.Spear)))
                : Loc.F("{0} : non lu ({1} dans les données)", entry.Label, fish.Count(info => info.Spear == entry.Spear)));
        line.Add(snapshot is { Caught: not null } || snapshot is { Speared: not null }
            ? Loc.F("Pêche — {0}, détecté.", string.Join(" · ", line1))
            : Loc.F("Pêche — {0} — ouvre le carnet de pêche une fois pour le lire.", string.Join(" · ", line1)));

        IEnumerable<FishInfo> scope = fish;
        string? label = null;
        if (query.Length > 0)
        {
            var byFish = fish.Where(info => CollectionsText.Contains(info.Name, query)).ToArray();
            var byZone = fish.Where(info => info.Spots.Any(spot => CollectionsText.Contains(spot.Zone, query) || CollectionsText.Contains(spot.Name, query) || CollectionsText.Contains(spot.Region, query))
                || CollectionsText.Contains(info.Expansion, query)).ToArray();
            scope = byFish.Length > 0 && (byZone.Length == 0 || byFish.Any(info => CollectionsText.Key(info.Name) == CollectionsText.Key(query))) ? byFish : byZone;
            if (!scope.Any())
                return GuideReply.Error(Loc.F("Aucun poisson ni aucun point de pêche ne correspond à « {0} » (nom, zone, région ou extension).", query));
            label = query;
        }
        else if (wantMap)
        {
            var here = fish.Where(info => info.Spots.Any(spot => spot.Territory == context.Character.TerritoryId)).ToArray();
            if (here.Length == 0)
                return GuideReply.Error(Loc.T("Aucun point de pêche dans la zone actuelle. Précise une zone : `peche Noscea orientale --carte`."));
            scope = here;
            label = context.Data.Zone(context.Character.TerritoryId) ?? Loc.T("zone actuelle");
        }

        var scoped = scope.ToArray();
        var show = onlyMissing && snapshot is not null ? scoped.Where(info => Caught(info) != true).ToArray() : scoped;
        if (onlyMissing && snapshot is null)
            line.Add(Loc.T("Impossible de dire ce qui manque sans lecture ; voici les poissons (calculé)."));
        if (label is null && !onlyMissing)
        {
            foreach (var group in fish.GroupBy(info => (info.ExpansionOrder, info.Expansion)).OrderBy(group => group.Key.ExpansionOrder))
            {
                var done = snapshot is null ? (int?)null : group.Count(info => Caught(info) == true);
                line.Add(done is { } n ? Loc.F("  {0} : {1}/{2} ({3})", Loc.T(group.Key.Expansion), n, group.Count(), CollectionsText.Percent(n, group.Count())) : Loc.F("  {0} : {1} poissons (non lu)", Loc.T(group.Key.Expansion), group.Count()));
            }
            line.Add(Loc.F("Détail : `peche ZONE`, `peche NOM_DU_POISSON`, `peche --manquants`, `peche ZONE --carte`. Conditions horaires et météo : {0}.", NoConditions));
        }
        else
        {
            if (label is not null)
            {
                var done = snapshot is null ? (int?)null : scoped.Count(info => Caught(info) == true);
                line.Add(done is { } n ? Loc.F("« {0} » : {1}/{2} ({3}), détecté.", label, n, scoped.Length, CollectionsText.Percent(n, scoped.Length)) : Loc.F("« {0} » : {1} poissons (état non lu).", label, scoped.Length));
            }
            var detailed = show.Length <= 5;
            if (show.Length == 0)
                line.Add(Loc.T("Aucun poisson à afficher : tout est pêché."));
            else
                CollectionsText.AddCapped(line, [.. show.SelectMany(info => Describe(info, Caught(info), detailed))], detailed ? MaxListed * 2 : MaxListed, Loc.T("précise la zone ou le poisson, ou `--json`"));
            if (detailed && show.Length > 0)
                line.Add(Loc.F("Conditions horaires et météo : {0}.", NoConditions));
        }

        if (wantMap)
        {
            var spots = show.SelectMany(info => info.Spots.Where(spot => spot.World is not null && (label is null || spot.Territory == (query.Length > 0 ? spot.Territory : context.Character.TerritoryId)))
                    .Select(spot => (Spot: spot, Fish: info.Name))).GroupBy(pair => (pair.Spot.Territory, pair.Spot.World)).Take(MaxPins).ToArray();
            var pins = spots.Select(group => context.Data.Pin(group.Key.Territory, group.Key.World!.Value, $"{Loc.T(group.First().Spot.Name)} ({string.Join(", ", group.Select(pair => pair.Fish).Distinct().Take(3))})")).OfType<MapPin>().ToList();
            if (pins.Count == 0)
                line.Add(Loc.T("Carte : aucun point de pêche localisé pour ces poissons."));
            else if (context.Map is null)
                line.Add(Loc.T("Carte : indisponible dans ce contexte."));
            else
            {
                var sameMap = pins.GroupBy(pin => pin.MapId).OrderByDescending(group => group.Count()).First().ToList();
                var error = context.Map.Show(sameMap, Loc.F("Pêche — {0}", label ?? Loc.T("poissons manquants")));
                line.Add(error ?? (sameMap.Count > 1
                    ? Loc.F("Carte : {0} points de pêche marqués{1}.", sameMap.Count, OtherMaps(sameMap.Count, pins.Count))
                    : Loc.F("Carte : {0} point de pêche marqué{1}.", sameMap.Count, OtherMaps(sameMap.Count, pins.Count))));
            }
        }

        return new GuideReply(true, line)
        {
            Data = new
            {
                lu = snapshot is not null, poissons = fish.Count(info => !info.Spear), harpon = fish.Count(info => info.Spear),
                pesches = Count(false), harponnes = Count(true),
                conditions = NoConditions,
                resultats = show.Take(200).Select(info => new
                {
                    id = info.LogId, objet = info.ItemId, nom = info.Name, harpon = info.Spear, extension = info.Expansion, pesche = Caught(info),
                    points = info.Spots.Take(10).Select(spot => new { nom = spot.Name, zone = spot.Zone, coordonnees = spot.Coordinates, niveau = spot.Level }).ToArray(),
                }).ToArray(),
            },
        };
    }

    private static string OtherMaps(int shown, int total) => shown < total
        ? Loc.T(" (une seule carte à la fois : précise la zone pour les autres)")
        : "";

    private static IEnumerable<string> Describe(FishInfo info, bool? caught, bool detailed)
    {
        var state = caught switch { true => Loc.T("pêché"), false => Loc.T("manquant"), _ => Loc.T("état non lu") };
        var kind = info.Spear ? Loc.T("foëne") : Loc.T("ligne");
        var expansion = Loc.T(info.Expansion);
        var first = info.Spots.FirstOrDefault();
        if (!detailed)
        {
            yield return $"  - {info.Name} [{state}] ({kind}) — {(first is null ? Loc.T("point non répertorié") : $"{first.Zone}, {Loc.T(first.Name)}{(first.Coordinates is null ? "" : $" ({first.Coordinates})")}")}{(info.Spots.Count > 1 ? $" +{info.Spots.Count - 1}" : "")}";
            yield break;
        }
        yield return $"  - {info.Name} [{state}] ({kind}, {expansion})";
        if (info.Spots.Count == 0)
            yield return Loc.T("      Point de pêche : non répertorié dans les données du jeu (pêche en mer ou lieu non lié à une zone).");
        foreach (var spot in info.Spots.Take(6))
            yield return Loc.F("      {0} : {1} — {2}{3} · niveau {4}{5}", spot.Shadow ? Loc.T("Ombre") : Loc.T("Point"), spot.Zone, Loc.T(spot.Name), spot.Coordinates is null ? "" : $" ({spot.Coordinates})", spot.Level, spot.Rare ? Loc.T(" · point rare") : "");
        if (info.Spots.Count > 6)
            yield return Loc.F("      … et {0} autres points.", info.Spots.Count - 6);
    }
}
