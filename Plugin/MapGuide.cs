// `carte` command: turns a quest, item, aether currents or hunt targets into map markers.

using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Numerics;
using Dalamud.Utility;
using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

/// <summary>A point to draw. <see cref="World"/> is the world position (X, Z); <see cref="Icon"/> a game map icon id.</summary>
internal sealed record MapPin(uint TerritoryId, uint MapId, Vector2 World, string Label, int Radius = 0, uint Icon = MapIcons.Flag, string? Nature = null);

/// <summary>Structured point of the `Data` replies: name, zone and in-game map coordinates (null when unknown).</summary>
/// <summary><see cref="Nature"/> is only set for hunt points: "possible" (spawn point) or "observé" (community sighting).</summary>
internal sealed record MapPoint(string Nom, string? Zone, double? X, double? Y, string? Nature = null);

/// <summary>`Data` of `carte`: what was sent to the game map, and the points of other maps that were not shown.</summary>
internal sealed record MapData(string? Titre, int Places, MapPoint[] Points, MapPoint[] Ailleurs, bool Efface);

/// <summary>Conversions from game positions to the numbers of the structured `Data` replies.</summary>
internal static class StructuredPoints
{
    /// <summary>Map coordinates (the X/Y shown on the map, one decimal) of a world position on a map.</summary>
    [SuppressMessage("Interoperability", "CA1416", Justification = "MapUtil.WorldToMap performs managed coordinate arithmetic.")]
    internal static (double? X, double? Y) At(GameCatalog data, uint mapId, Vector2 world)
    {
        if (data.Sheet<Map>().GetRowOrDefault(mapId) is not { SizeFactor: > 0 } map)
            return (null, null);
        var point = MapUtil.WorldToMap(world, map);
        return (Round(point.X), Round(point.Y));
    }

    /// <summary>Map coordinates of a Level row (same map choice as <see cref="GameCatalog.Position"/>).</summary>
    internal static (double? X, double? Y) At(GameCatalog data, Level? level)
    {
        if (level is not { } spot || spot.Territory.RowId == 0)
            return (null, null);
        var territory = data.Sheet<TerritoryType>().GetRowOrDefault(spot.Territory.RowId);
        return At(data, spot.Map.RowId > 0 ? spot.Map.RowId : territory?.Map.RowId ?? 0, new Vector2(spot.X, spot.Z));
    }

    internal static MapPoint Point(GameCatalog data, string name, Level? level)
    {
        var (x, y) = At(data, level);
        return new MapPoint(name, level is { Territory.RowId: > 0 } ? data.Zone(level.Value.Territory.RowId) : null, x, y);
    }

    /// <summary>A pin as a point: its label is "name — place (X · Y)", the name is what precedes the place.</summary>
    internal static MapPoint Point(GameCatalog data, MapPin pin)
    {
        var cut = pin.Label.LastIndexOf(" — ", StringComparison.Ordinal);
        var (x, y) = At(data, pin.MapId, pin.World);
        return new MapPoint(cut > 0 ? pin.Label[..cut] : pin.Label, data.Zone(pin.TerritoryId), x, y, pin.Nature);
    }

    internal static string? ExtensionOf(GameCatalog data, uint territoryId) =>
        data.Sheet<ExVersion>().GetRowOrDefault(data.Sheet<TerritoryType>().GetRowOrDefault(territoryId)?.ExVersion.RowId ?? 0)?.Name.ExtractText();

    private static double Round(float value) => double.Parse(value.ToString("F1", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
}

internal interface IMapDisplay
{
    /// <summary>Replaces the previous markers with these points (same map) and opens the map. Returns an error or null.</summary>
    string? Show(IReadOnlyList<MapPin> pins, string title);

    /// <summary>Removes the guide's markers.</summary>
    string? Clear();
}

internal sealed class MapGuide(GameCatalog data, ICharacter character, IMapDisplay? map)
{
    /// <summary>Number of temporary markers the game map can hold.</summary>
    internal const int MaxPins = 12;

    /// <summary>"Solution Neuf 22.3 16.7", "Solution Neuf X 22,3 Y 16,7": a flag at map coordinates of a zone.</summary>
    private static readonly System.Text.RegularExpressions.Regex ZoneAndCoordinates = new(
        @"^(?<name>.*?)\s+(?:X\s*)?(?<x>\d{1,2}(?:[.,]\d+)?)\s*[·,;/]?\s*(?:Y\s*)?(?<y>\d{1,2}(?:[.,]\d+)?)\s*$",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private (string Title, MapPin[] Pins, string? Error) Coordinates(string query)
    {
        var match = ZoneAndCoordinates.Match(query.Trim());
        if (!match.Success || string.IsNullOrWhiteSpace(match.Groups["name"].Value))
            return ("", [], Loc.T("Indique la zone puis les coordonnées, par exemple : carte zone \"Solution Neuf\" 22.3 16.7"));
        static float Number(string text) => float.Parse(text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture);
        var point = new Vector2(Number(match.Groups["x"].Value), Number(match.Groups["y"].Value));
        if (point.X is < 1 or > 45 || point.Y is < 1 or > 45)
            return ("", [], Loc.T("Les coordonnées d'une carte vont de 1 à 45."));
        var name = match.Groups["name"].Value.Trim().Trim('"', '\'', '«', '»').Trim();
        var zones = data.Zones.TerritoryIds.Select(id => (Id: id, Name: data.Zone(id) ?? "")).Where(zone => zone.Name.Length > 0).Distinct().ToArray();
        var choices = Guide.Matches(zones, zone => zone.Name, name).ToArray();
        if (choices.Length == 0)
            return ("", [], Loc.F("Zone introuvable pour « {0} ».", name));
        if (choices.Select(zone => zone.Name).Distinct().Skip(1).Any())
            return ("", [], Loc.F("Précise le nom de la zone : {0}", string.Join(", ", choices.Select(zone => zone.Name).Distinct().Take(8))));
        var territory = choices[0].Id;
        if (data.MapToWorld(territory, point) is not { } world || data.Pin(territory, world,
                Loc.F("Point X {0} · Y {1}", point.X.ToString("0.0", CultureInfo.InvariantCulture), point.Y.ToString("0.0", CultureInfo.InvariantCulture))) is not { } pin)
            return ("", [], Loc.F("{0} : cette zone n'a pas de carte.", choices[0].Name));
        return (choices[0].Name, [pin], null);
    }

    /// <summary>FishingSpot.Radius is not in world units; Allagan Tools divides it by 7.</summary>
    private const int FishingRadiusScale = 7;

    internal GuideReply Run(string target, string query)
    {
        if (map is null)
            return GuideReply.Error(Loc.T("La carte du jeu n’est pas accessible dans cette session."));
        var kind = QuestGraph.Normalize(target);
        if (kind is "efface" or "effacer" or "retire" or "aucun")
            return map.Clear() is { } failure ? GuideReply.Error(failure)
                : new GuideReply(true, [Loc.T("Marqueur retiré de la carte.")]) { Data = new MapData(null, 0, [], [], true) };

        var (title, pins, error) = kind switch
        {
            "quete" => Quest(query),
            "objet" => Item(query),
            "vents" or "vent" or "vol" => Currents(query),
            "chasse" => Hunt(),
            "zone" or "coord" or "coordonnees" => Coordinates(query),
            _ => ("", Array.Empty<MapPin>(), Loc.T("Indique quoi marquer : quete, objet, vents, chasse, zone ou efface.")),
        };
        if (error is not null)
            return GuideReply.Error(error);
        if (pins.Length == 0)
            return GuideReply.Error(Loc.F("{0} : aucune position connue à marquer.", title));

        // The game shows one map at a time: keep the map with the most points, preferring the current zone.
        var chosen = pins.GroupBy(pin => pin.MapId)
            .OrderByDescending(group => group.Any(pin => pin.TerritoryId == character.TerritoryId))
            .ThenByDescending(group => group.Count()).First().Take(MaxPins).ToArray();
        if (map.Show(chosen, title) is { } failed)
            return GuideReply.Error(failed);

        var lines = new List<string> { Loc.F("Carte : {0} · {1} point(s) marqué(s). Le marqueur précédent est remplacé.", title, chosen.Length) };
        lines.AddRange(chosen.Select(pin => $"  - {pin.Label}"));
        var elsewhere = pins.Where(pin => pin.MapId != chosen[0].MapId).ToArray();
        if (elsewhere.Length > 0)
        {
            lines.Add(Loc.F("Autres points sur d’autres cartes ({0}) :", elsewhere.Length));
            lines.AddRange(elsewhere.Take(8).Select(pin => $"  - {pin.Label}"));
        }
        if (pins.Length - elsewhere.Length > MaxPins)
            lines.Add(Loc.F("La carte du jeu limite l’affichage à {0} points.", MaxPins));
        return new GuideReply(true, lines)
        {
            Data = new MapData(title, chosen.Length, chosen.Select(pin => StructuredPoints.Point(data, pin)).ToArray(),
                elsewhere.Select(pin => StructuredPoints.Point(data, pin)).ToArray(), false),
        };
    }

    private (string, MapPin[], string?) Quest(string query)
    {
        var matches = ResolveQuest(query, out var error);
        if (matches is not { } quest)
            return ("", [], error);
        var name = quest.Name.ExtractText();
        if (character.Sequence(quest.RowId) is byte step)
        {
            var next = quest.TodoParams.Where(entry => entry.ToDoCompleteSeq > step || (step == byte.MaxValue && entry.ToDoCompleteSeq == byte.MaxValue))
                .Select(entry => entry.ToDoCompleteSeq).DefaultIfEmpty((byte)0).Min();
            var spots = quest.TodoParams.Where(entry => entry.ToDoCompleteSeq == next)
                .SelectMany(entry => entry.ToDoLocation).Where(location => location.RowId > 0)
                .Select(location => location.ValueNullable).OfType<Level>().Where(level => level.Territory.RowId > 0)
                .Select(level => data.Pin(level, Loc.F("{0} · étape en cours", name)) with { Icon = MapIcons.Quest(data, quest) }).ToArray();
            if (spots.Length > 0)
                return (Loc.F("{0} · prochaine étape", name), spots, null);
        }
        if (character.Completed(quest.RowId))
            return ("", [], Loc.F("{0} est déjà terminée.", name));
        return quest.IssuerLocation.ValueNullable is { } start && start.Territory.RowId > 0
            ? (Loc.F("{0} · départ", name), [WithAetheryte(data.Pin(start, Loc.F("Départ de {0}", name)), start) with { Icon = MapIcons.Quest(data, quest) }], null)
            : ("", [], Loc.F("Lieu de départ de {0} inconnu dans les données du client.", name));
    }

    /// <summary>Adds the nearest aetheryte to a pin's text ("… · éthérite Glas des revenants"): where to teleport.</summary>
    private MapPin WithAetheryte(MapPin pin, Level level) =>
        ZoneIndex.Nearest(level, data.Zones.TeleportsFor(level.Territory.RowId).ToArray()) is { } aetheryte
            ? pin with { Label = Loc.F("{0} · éthérite {1}", pin.Label, aetheryte.Name) }
            : pin;

    private Quest? ResolveQuest(string query, out string? error)
    {
        error = null;
        var graph = data.Graph;
        if (uint.TryParse(query.Trim().TrimStart('#'), out var id))
        {
            if (id is > 0 and < 65_536)
                id += 65_536;
            if (graph.Quests.ContainsKey(id))
                return data.Sheet<Quest>().GetRow(id);
            error = Loc.F("Quête #{0} introuvable.", id);
            return null;
        }
        var results = Guide.Matches(graph.Quests.Values, row => row.Name, query).Take(12).ToArray();
        if (results.Length == 1)
            return data.Sheet<Quest>().GetRow(results[0].Id);
        error = results.Length == 0
            ? Loc.F("Aucune quête trouvée pour « {0} ».", query)
            : Loc.F("Plusieurs quêtes correspondent, relance avec un ID : {0}", string.Join(" · ", results.Select(row => graph.Display(row.Id))));
        return null;
    }

    private (string, MapPin[], string?) Item(string query)
    {
        var sheet = data.Sheet<Item>();
        var items = uint.TryParse(query.Trim().TrimStart('#'), out var id)
            ? sheet.Where(item => item.RowId == id && id > 0).ToArray()
            : Guide.Matches(sheet.Where(item => item.RowId > 0), item => item.Name.ExtractText(), query).Take(12).ToArray();
        if (items.Length != 1)
            return ("", [], items.Length == 0 ? Loc.F("Aucun objet trouvé pour « {0} ».", query)
                : Loc.F("Plusieurs objets correspondent, relance avec un ID : {0}", string.Join(" · ", items.Select(item => $"{item.Name.ExtractText()} [#{item.RowId}]"))));
        var target = items[0];
        var name = target.Name.ExtractText();
        var pins = new List<MapPin>();

        var index = data.Sources;
        var exported = data.Sheet<ExportedGatheringPoint>();
        foreach (var basis in index.BasesByItem[target.RowId])
        {
            if (index.PointsByBase[basis.RowId].FirstOrDefault() is not { RowId: > 0 } point ||
                exported.GetRowOrDefault(basis.RowId) is not { } spot || (spot.X == 0 && spot.Y == 0))
                continue;
            var type = data.Sheet<GatheringType>().GetRowOrDefault(basis.GatheringType.RowId)?.Name.ExtractText() ?? Loc.T("Récolte");
            var area = data.Place(point.PlaceName.RowId);
            if (data.Pin(point.TerritoryType.RowId, new Vector2(spot.X, spot.Y), Loc.F("{0} niv. {1}{2} · {3}", type, basis.GatheringLevel, string.IsNullOrWhiteSpace(area) ? "" : $" · {area}", name), spot.Radius) is { } pin)
                pins.Add(pin with { Icon = MapIcons.Gathering(data, basis.GatheringType.RowId) });
        }

        foreach (var spot in index.FishingSpots[target.RowId])
            if (data.FishingSpotWorld(spot) is { } world && data.Pin(spot.TerritoryType.RowId, world, Loc.F("Pêche niv. {0} · {1}", spot.GatheringLevel, data.Place(spot.PlaceName.RowId)), spot.Radius / FishingRadiusScale) is { } pin)
                pins.Add(pin with { Icon = MapIcons.Fishing });

        foreach (var vendor in data.Vendors(target.RowId).Take(MaxPins))
            pins.Add(vendor);

        return ($"{name}", pins.ToArray(), null);
    }

    private (string, MapPin[], string?) Currents(string query)
    {
        var regions = data.Flights.Regions;
        FlightRegion? region;
        uint territory;
        var key = QuestGraph.Normalize(query);
        if (key is "" or "ici")
        {
            territory = character.TerritoryId;
            var set = data.Sheet<TerritoryType>().GetRowOrDefault(territory)?.AetherCurrentCompFlgSet.RowId;
            region = regions.FirstOrDefault(row => row.Set.RowId == set);
            if (region is null)
                return ("", [], Loc.T("Aucune progression du vol répertoriée pour la zone actuelle. Indique un nom de zone."));
        }
        else
        {
            var entries = regions.SelectMany(row => row.TerritoryIds.Select(id => (Region: row, Territory: id, Name: data.Zone(id) ?? ""))).ToArray();
            var matches = Guide.Matches(entries, entry => entry.Name, query).ToArray();
            if (matches.Length == 0)
                return ("", [], Loc.F("Aucune zone de vol trouvée pour « {0} ».", query));
            if (matches.Select(entry => entry.Name).Distinct().Skip(1).Any())
                return ("", [], Loc.F("Précise la zone : {0}", string.Join(", ", matches.Select(entry => entry.Name).Distinct().Take(12))));
            (region, territory) = (matches[0].Region, matches[0].Territory);
        }
        var zone = data.Zone(territory) ?? Loc.F("Zone #{0}", territory);
        if (character.FlyingZones.Contains(region.Set.RowId))
            return ("", [], Loc.F("Le vol est déjà débloqué dans {0}.", zone));
        var pins = new List<MapPin>();
        foreach (var current in region.Currents.Where(row => row.QuestId == 0 && !character.AttunedCurrents.Contains(row.Row.RowId)))
            if (current.Location is { } level)
                pins.Add(data.Pin(level, Loc.F("Vent éthéré n°{0}", current.FieldNumber)) with { Icon = MapIcons.AetherCurrent });
        foreach (var current in region.Currents.Where(row => row.QuestId != 0 && !character.AttunedCurrents.Contains(row.Row.RowId)))
            if (!character.Completed(current.QuestId) && data.Sheet<Quest>().GetRowOrDefault(current.QuestId) is { } quest &&
                quest.IssuerLocation.ValueNullable is { } start && start.Territory.RowId > 0 && character.Sequence(current.QuestId) is null)
                pins.Add(data.Pin(start, Loc.F("Quête de vol {0}", quest.Name.ExtractText())) with { Icon = MapIcons.Quest(data, quest) });
        return pins.Count == 0
            ? ("", [], Loc.F("Aucun vent manquant localisé dans {0}.", zone))
            : (Loc.F("Vents éthérés manquants · {0}", zone), pins.ToArray(), null);
    }

    private (string, MapPin[], string?) Hunt()
    {
        if (character.HuntBills.Count == 0)
            return ("", [], Loc.T("Aucun billet de chasse en cours."));
        var targets = new HuntGuide(data, character).Targets().Where(target => target.Kills < target.Needed).ToArray();
        if (targets.Length == 0)
            return ("", [], Loc.T("Toutes les cibles de tes billets sont terminées. Va valider ta chasse."));
        var pins = targets.SelectMany(target => target.Pins).ToArray();
        if (pins.Length == 0)
            return ("", [], Loc.F("Les positions précises des cibles ne sont pas répertoriées. Ouvre le billet en jeu pour voir la zone d’apparition : {0}",
                string.Join(" · ", targets.Select(target => $"{target.Name} ({data.Zone(target.TerritoryId) ?? Loc.T("zone inconnue")})"))));
        return (Loc.T("Cibles de chasse"), pins, null);
    }
}
