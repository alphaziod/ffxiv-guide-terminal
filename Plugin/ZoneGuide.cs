// `zone` command: quest progress per zone, per aetheryte, per expansion and for the whole game.

using System.Globalization;
using System.Numerics;
using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

internal sealed record TeleportPoint(uint Id, uint TerritoryId, byte Network, string Name, Vector2? Position);
internal sealed record LocatedQuest(Quest Quest, Level? Start, bool Blue);

internal sealed class ZoneIndex
{
    internal const uint BlueQuestMapIcon = 71140;
    private const byte AetheryteMarkerType = 3;
    private readonly ILookup<uint, LocatedQuest> quests;
    private readonly ILookup<uint, QuestNode> nextInSeries;
    private readonly ILookup<uint, byte> urbanNetworks;
    private readonly ILookup<uint, TeleportPoint> teleportsByTerritory;

    internal ZoneIndex(GameCatalog data)
    {
        var icons = data.Sheet<EventIconType>();
        quests = data.Sheet<Quest>()
            .Where(row => row.RowId >= 65_536 && data.Graph.Quests.ContainsKey(row.RowId))
            .Select(row => (Row: row, Start: row.IssuerLocation.ValueNullable, Icon: icons.GetRowOrDefault(row.EventIconType.RowId)))
            .Where(row => row.Start?.Territory.RowId > 0 || row.Row.JournalGenre.RowId > 0)
            .Select(row => new LocatedQuest(row.Row, row.Start, row.Icon?.MapIconAvailable == BlueQuestMapIcon))
            .ToLookup(row => row.Start?.Territory.RowId ?? 0);
        nextInSeries = data.Graph.Quests.Values.Where(node => node.Genre > 0)
            .SelectMany(node => node.Previous.Select(id => (Previous: id, Next: node)))
            .Where(pair => data.Graph.Quests.GetValueOrDefault(pair.Previous)?.Genre == pair.Next.Genre)
            .ToLookup(pair => pair.Previous, pair => pair.Next);

        var rows = data.Sheet<Aetheryte>().Where(aether => !aether.Invisible && aether.Territory.RowId > 0).ToArray();
        var markers = data.MapMarkers().Where(marker => marker.DataType == AetheryteMarkerType)
            .ToLookup(marker => (marker.RowId, marker.DataKey.RowId));
        var maps = data.Sheet<Map>();
        var territories = data.Sheet<TerritoryType>();
        Teleports = rows.Where(row => row.IsAetheryte)
            .Select(row => new TeleportPoint(row.RowId, row.Territory.RowId, row.AethernetGroup,
                data.Place(row.PlaceName.RowId) ?? "", Position(row)))
            .Where(row => row.Name.Length > 0).ToArray();
        teleportsByTerritory = Teleports.ToLookup(point => point.TerritoryId);

        urbanNetworks = rows.Where(row => !row.IsAetheryte && row.AethernetGroup != 0 &&
                data.Place(row.AethernetName.RowId) is { Length: > 0 } name && !name.Contains(" via ", StringComparison.OrdinalIgnoreCase))
            .ToLookup(row => row.Territory.RowId, row => row.AethernetGroup);
        TerritoryIds = quests.Select(group => group.Key).Where(id => id > 0).Union(Teleports.Select(point => point.TerritoryId)).ToArray();

        Vector2? Position(Aetheryte row)
        {
            var territory = territories.GetRowOrDefault(row.Territory.RowId);
            var mapIds = new[] { row.Map.RowId, territory?.Map.RowId ?? 0 }.Where(id => id > 0).Distinct();
            foreach (var mapId in mapIds)
                if (maps.GetRowOrDefault(mapId) is { SizeFactor: > 0 } map &&
                    markers[(map.MapMarkerRange, row.RowId)].FirstOrDefault() is { RowId: > 0 } marker)
                    return MarkerToWorld(marker, map);

            var level = row.Level.Select(location => location.ValueNullable)
                .FirstOrDefault(location => location?.Territory.RowId == row.Territory.RowId);
            return level.HasValue ? new Vector2(level.Value.X, level.Value.Z) : null;
        }
    }

    internal uint[] TerritoryIds { get; }
    internal TeleportPoint[] Teleports { get; }
    internal IEnumerable<LocatedQuest> Quests(uint territoryId) => quests[territoryId];
    internal IEnumerable<QuestNode> NextInSeries(uint questId) => nextInSeries[questId];

    internal IEnumerable<TeleportPoint> TeleportsFor(uint territoryId)
    {
        var direct = teleportsByTerritory[territoryId];
        if (direct.Any())
            return direct;
        var networks = urbanNetworks[territoryId].ToHashSet();
        return Teleports.Where(point => networks.Contains(point.Network));
    }

    internal static TeleportPoint? Nearest(Level? start, TeleportPoint[] points)
    {
        if (start is not { } location)
            return null;
        if (points.Length == 1)
            return points[0];
        var position = new Vector2(location.X, location.Z);
        return points.Where(point => point.TerritoryId == location.Territory.RowId && point.Position.HasValue)
            .OrderBy(point => Vector2.DistanceSquared(position, point.Position!.Value)).ThenBy(point => point.Id).FirstOrDefault();
    }

    internal static bool IsRemaining(Quest quest, byte? active, ICharacter character) =>
        active.HasValue || (!quest.HideOfferIcon && !character.Completed(quest.RowId));

    private static Vector2 MarkerToWorld(MapMarker marker, Map map)
    {
        // MapMarker positions are pixels on the 2048 × 2048 map texture.
        var scale = map.SizeFactor / 100f;
        return new Vector2((marker.X - 1024f) / scale - map.OffsetX, (marker.Y - 1024f) / scale - map.OffsetY);
    }
}

internal sealed class ZoneGuide(GameCatalog data, ICharacter character, QuestAvailability? shared = null)
{
    private readonly QuestAvailability availability = shared ?? new(data, character);

    internal GuideReply Run(GuideRequest request)
    {
        var colour = request.Couleur ?? "toutes";
        var global = QuestGraph.Normalize(request.Query) == "toutes";
        if (colour is not ("toutes" or "bleue" or "rouge"))
            return GuideReply.Error(Loc.T("Couleur inconnue. Choisis les quêtes bleues ou rouges."));
        if (string.IsNullOrWhiteSpace(request.Query) && string.IsNullOrWhiteSpace(request.Etherite) && character.TerritoryId == 0)
            return GuideReply.Error(Loc.T("La zone actuelle est inconnue. Indique un nom de zone."));

        var index = data.Zones;
        TeleportPoint? filter = null;
        if (!string.IsNullOrWhiteSpace(request.Etherite))
        {
            var choices = Guide.Matches(index.Teleports, point => point.Name, request.Etherite).ToArray();
            if (choices.Length == 0)
                return GuideReply.Error(Loc.F("Aucune éthérite nommée « {0} ».", request.Etherite));
            if (choices.Length > 1)
                return GuideReply.Error([Loc.T("Précise le nom de l’éthérite :"), .. choices.Take(12).Select(point => $"  - {point.Name} · {data.Zone(point.TerritoryId)}")]);
            filter = choices[0];
        }

        uint[] territories;
        if (global)
        {
            territories = filter is null ? [.. index.TerritoryIds, 0u] : index.TerritoryIds;
        }
        else if (string.IsNullOrWhiteSpace(request.Query))
        {
            territories = filter is null ? [character.TerritoryId] :
                index.TerritoryIds.Where(id => index.TeleportsFor(id).Any(point => point.Id == filter.Id)).ToArray();
        }
        else
        {
            var zones = index.TerritoryIds.Select(id => (Id: id, Name: data.Zone(id) ?? "")).Distinct().ToArray();
            var choices = Guide.Matches(zones, zone => zone.Name, request.Query).ToArray();
            if (choices.Length == 0)
                return GuideReply.Error(Loc.F("Zone introuvable pour « {0} ».", request.Query));
            if (choices.Select(zone => zone.Name).Distinct().Skip(1).Any())
                return GuideReply.Error([Loc.T("Précise le nom de la zone :"), .. choices.Select(zone => zone.Name).Distinct().Take(12)]);
            territories = choices.Select(zone => zone.Id).ToArray();
        }

        var scope = colour == "bleue" ? Loc.T("quêtes bleues uniques") : Loc.T("quêtes uniques");
        var lines = new List<string> { Loc.F("Bilan des {0} · hors quotidiennes, répétables, saisonnières et variantes verrouillées par un choix.", scope) };
        var job = data.Sheet<ClassJob>().GetRowOrDefault(character.CurrentJobId)?.Name.ExtractText();
        if (!string.IsNullOrWhiteSpace(job) && character.CurrentJobLevel > 0)
            lines.Add(Loc.F("Job actuel · {0} niveau {1}. Les états reposent sur les conditions répertoriées.", job, character.CurrentJobLevel));
        if (colour == "rouge")
            lines.Add(Loc.T("Le bilan inclut tous les états de la sélection. Le détail rouge affiche les blocages connus avec le type d’icône d’origine."));
        var firstSection = lines.Count;
        var sections = new List<(uint Territory, string Name, List<object> Quests)>();
        var breakdown = new List<(string Name, Progress Count)>();
        var everything = new List<Entry>();
        foreach (var territory in territories.OrderBy(id => data.Zone(id), StringComparer.Ordinal))
        {
            var points = global && filter is null ? [] : index.TeleportsFor(territory).ToArray();
            if (filter is not null && !points.Any(point => point.Id == filter.Id))
                continue;
            var all = Entries(index.Quests(territory), points, filter, colour).ToArray();
            var progress = CountProgress(all);
            var name = territory == 0 ? Loc.T("Lieu de départ indéterminé") :
                data.Zone(territory) is { Length: > 0 } label ? label : Loc.F("Zone #{0}", territory);
            if (global)
            {
                breakdown.Add((name, progress));
                everything.AddRange(all);
                continue;
            }

            var entries = all.Where(entry => ShouldList(entry, colour)).ToArray();
            lines.Add(Loc.F("{0} — {1} quête(s) dans le détail", name, entries.Length));
            var listed = new List<object>();
            sections.Add((territory, name, listed));
            AppendProgress(lines, progress);
            foreach (var group in entries.GroupBy(entry => entry.Nearest).OrderBy(group => group.Key?.Name, StringComparer.Ordinal))
            {
                var aether = group.Key;
                var network = aether is not null && aether.TerritoryId != territory ? Loc.T(" · via le réseau urbain") : "";
                var transport = aether is null ? "" : character.UnlockedAetherytes.Contains(aether.Id) ? Loc.T(" · TP disponible") : Loc.T(" · à harmoniser");
                lines.Add(aether is null ? Loc.T("Éthérite indéterminée") : $"{aether.Name}{transport}{network}");
                foreach (var entry in group.OrderBy(entry => entry.Sequence is null).ThenBy(entry => entry.Access?.Blockers.Length ?? 0)
                    .ThenBy(entry => entry.Located.Quest.ClassJobLevel[0]).ThenBy(entry => entry.Located.Quest.RowId))
                {
                    var quest = entry.Located.Quest;
                    var state = entry.Sequence.HasValue ? "en cours" : entry.Access!.Status;   // categories of the data, kept in French
                    var category = entry.Located.Blue ? "bleue" : "non bleue";
                    var shownState = entry.Sequence.HasValue ? Loc.T("en cours") : entry.Access!.StatusLabel;
                    lines.Add("  - " + Loc.F("[{0} · {1}] {2} [#{3}] · niv. {4}", Loc.T(category), shownState, quest.Name.ExtractText(), quest.RowId, quest.ClassJobLevel[0]));
                    var (x, y) = StructuredPoints.At(data, entry.Located.Start);
                    listed.Add(new { id = quest.RowId, nom = quest.Name.ExtractText(), etat = state, couleur = category, niveau = (int)quest.ClassJobLevel[0], x, y });
                    if (data.StartingPoint(quest) is { } start)
                        lines.Add("    " + Loc.F("Départ : {0}.", start));
                    if (entry.Alternative is { } alternate)
                        lines.Add("    " + Loc.F("Autre TP disponible : {0}.", alternate.Name));
                    if (entry.Access is { } access)
                    {
                        lines.AddRange(access.Blockers.Select(reason => $"    - {reason}"));
                        if (access.JobSwitch is { } jobHint)
                            lines.Add($"    - {jobHint}");
                        lines.AddRange(access.Unknowns.Select(reason => "    - " + Loc.F("À vérifier : {0}", reason)));
                    }
                    if (entry.Sequence is byte step)
                        foreach (var task in data.ActiveObjectives(quest, step))
                            lines.Add("    " + Loc.F("Objectif : {0}.", task));
                    var next = index.NextInSeries(quest.RowId).Where(node => !character.Completed(node.Id)).Take(4).ToArray();
                    if (next.Length > 0)
                        // The terminal recognises this line by its opening word ("Suite :", same key on its side).
                        lines.Add("    " + Loc.T("Suite :") + $" {string.Join(" · ", next.Take(3).Select(node => data.Graph.Display(node.Id)))}{(next.Length > 3 ? " · …" : "")}.");
                }
            }
        }

        if (global)
        {
            lines.Add(filter is null ? Loc.T("Progression globale") : Loc.F("Progression autour de {0}", filter.Name));
            var overall = SumProgress(breakdown.Select(zone => zone.Count));
            AppendProgress(lines, overall);
            lines.Add(Loc.F("{0} faites · {1} ({2}) · pas faites · {3} ({4}).", colour == "bleue" ? Loc.T("Quêtes bleues") : Loc.T("Quêtes"),
                overall.Done, Percent(overall.Done, overall.Total), overall.Remaining, Percent(overall.Remaining, overall.Total)));
            lines.Add(Loc.T("Par extension"));
            foreach (var expansion in everything.GroupBy(entry => entry.Located.Quest.Expansion.RowId).OrderBy(group => group.Key))
            {
                var count = CountProgress(expansion);
                if (count.Total == 0)
                    continue;
                var label = data.Sheet<ExVersion>().GetRowOrDefault(expansion.Key)?.Name.ExtractText();
                lines.Add(Loc.F("{0} — {1}/{2} faites ({3}) · {4} pas faites ({5}) · {6} accessibles · {7} bloquées · {8} en cours · {9} à confirmer",
                    string.IsNullOrWhiteSpace(label) ? Loc.F("Extension #{0}", expansion.Key) : label, count.Done, count.Total, Percent(count.Done, count.Total),
                    count.Remaining, Percent(count.Remaining, count.Total), count.Accessible, count.Blocked, count.Active, count.Unconfirmed));
            }
            lines.Add(Loc.T("Détail par zone"));
            foreach (var zone in breakdown.Where(zone => zone.Count.Total > 0).GroupBy(zone => zone.Name)
                .OrderBy(zone => zone.Key, StringComparer.Create(Gil.Culture, false)))
            {
                var count = SumProgress(zone.Select(part => part.Count));
                lines.Add(Loc.F("{0} — {1} · {2} accessibles · {3} {4} · {5} en cours · {6} à confirmer", zone.Key, Completion(count), count.Accessible, count.Blocked,
                    BlockedSplit(count), count.Active, count.Unconfirmed));
            }
        }

        if (lines.Count == firstSection)
            return GuideReply.Error(Loc.T("Cette éthérite ne dessert pas la zone demandée."));
        // One zone: structured quest list. The global balance (`zone toutes`) and multi-zone answers stay text only.
        return new GuideReply(true, lines)
        {
            Data = sections.Count == 1 && !global ? new { zone = sections[0].Name, territoire = sections[0].Territory, quetes = sections[0].Quests } : null,
        };
    }

    private sealed record Entry(LocatedQuest Located, bool Completed, byte? Sequence, QuestAccess? Access, TeleportPoint? Nearest, TeleportPoint? Alternative);

    private sealed record Progress(int Done, int Active, int Accessible, int BlockedBlue, int BlockedOther, int Unconfirmed)
    {
        internal int Blocked => BlockedBlue + BlockedOther;
        internal int Remaining => Active + Accessible + Blocked + Unconfirmed;
        internal int Total => Done + Remaining;
    }

    private static Progress CountProgress(IEnumerable<Entry> entries)
    {
        var unique = entries.Where(entry => IsUnique(entry.Located.Quest)).ToArray();
        return new Progress(unique.Count(entry => entry.Completed), unique.Count(entry => !entry.Completed && entry.Sequence.HasValue),
            unique.Count(entry => entry.Access is { Blockers.Length: 0, Unknowns.Length: 0 }),
            unique.Count(entry => entry.Located.Blue && entry.Access is { Blockers.Length: > 0 }),
            unique.Count(entry => !entry.Located.Blue && entry.Access is { Blockers.Length: > 0 }),
            unique.Count(entry => entry.Access is { Blockers.Length: 0, Unknowns.Length: > 0 }));
    }

    private static Progress SumProgress(IEnumerable<Progress> counts)
    {
        var rows = counts.ToArray();
        return new Progress(rows.Sum(row => row.Done), rows.Sum(row => row.Active), rows.Sum(row => row.Accessible),
            rows.Sum(row => row.BlockedBlue), rows.Sum(row => row.BlockedOther), rows.Sum(row => row.Unconfirmed));
    }

    private static bool IsUnique(Quest quest) => !quest.IsRepeatable && quest.DailyQuestPool == 0;

    private static string Percent(int count, int total) => total == 0 ? "—" : Loc.F("{0} %", Gil.Rate(100d * count / total));
    private static string Completion(Progress progress) => Loc.F("{0}/{1} terminées ({2})", progress.Done, progress.Total, Percent(progress.Done, progress.Total));
    private static string BlockedSplit(Progress progress) => Loc.F("bloquées ({0} bleues, {1} non bleues)", progress.BlockedBlue, progress.BlockedOther);

    private static void AppendProgress(List<string> lines, Progress progress)
    {
        lines.Add(Loc.F("Progression — {0}.", Completion(progress)));
        if (progress.Remaining == 0)
            return;
        string Share(int count) => $"{count} ({Percent(count, progress.Remaining)})";
        lines.Add(Loc.F("Parmi les {0} restantes — {1} accessibles · {2} {3} · {4} en cours · {5} à confirmer.", progress.Remaining, Share(progress.Accessible),
            Share(progress.Blocked), BlockedSplit(progress), Share(progress.Active), Share(progress.Unconfirmed)));
    }

    /// <summary>
    /// Quests shown in the zone detail. Daily and repeatable quests are left out (they are not in the
    /// totals either) unless one is in progress.
    /// </summary>
    private static bool ShouldList(Entry entry, string colour)
    {
        if (entry.Sequence.HasValue)
            return colour != "rouge";
        if (entry.Completed || entry.Located.Quest.HideOfferIcon || !IsUnique(entry.Located.Quest))
            return false;
        var blocked = entry.Access is { Blockers.Length: > 0 };
        return colour == "rouge" ? blocked : true;
    }

    private IEnumerable<Entry> Entries(IEnumerable<LocatedQuest> quests, TeleportPoint[] points, TeleportPoint? filter, string colour)
    {
        var available = points.Where(point => character.UnlockedAetherytes.Contains(point.Id)).ToArray();
        foreach (var located in quests)
        {
            if ((colour == "bleue" && !located.Blue) || located.Quest.Festival.RowId > 0)
                continue;
            var nearest = points.Length == 0 ? null : ZoneIndex.Nearest(located.Start, points);
            if (filter is not null && nearest?.Id != filter.Id)
                continue;
            var quest = located.Quest;
            var completed = character.Completed(quest.RowId);
            var active = character.Sequence(quest.RowId);
            var access = completed || active.HasValue ? null : availability.Check(quest);
            if (access is { Excluded: true })
                continue;
            var alternate = nearest is not null && !character.UnlockedAetherytes.Contains(nearest.Id) ? ZoneIndex.Nearest(located.Start, available) : null;
            yield return new Entry(located, completed, active, access, nearest, alternate);
        }
    }
}
