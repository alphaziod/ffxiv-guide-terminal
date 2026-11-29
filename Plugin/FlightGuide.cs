// `vol` command: which zones still lack flying, and which aether currents and flight quests remain.

using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

internal sealed record FlightCurrent(AetherCurrent Row, uint QuestId, int FieldNumber, Level? Location);
internal sealed record FlightRegion(AetherCurrentCompFlgSet Set, uint[] TerritoryIds, FlightCurrent[] Currents);

internal sealed class FlightIndex
{
    internal FlightIndex(GameCatalog data)
    {
        var groups = data.Sheet<AetherCurrentCompFlgSet>().Where(row => row.RowId > 0 && row.Territory.RowId > 0).ToArray();
        var territoryRows = data.Sheet<TerritoryType>();
        var territories = territoryRows.Where(row => row.Map.RowId > 0 && row.TerritoryIntendedUse.RowId == 1 &&
                row.AetherCurrentCompFlgSet.RowId > 0)
            .ToLookup(row => row.AetherCurrentCompFlgSet.RowId, row => row.RowId);
        var currentIds = groups.SelectMany(group => group.AetherCurrents.Select(row => row.RowId)).Where(id => id > 0).ToHashSet();
        var entities = data.Sheet<EObj>().Where(row => currentIds.Contains(row.Data.RowId))
            .ToDictionary(row => row.RowId, row => row.Data.RowId);
        var locations = data.Sheet<Level>().Where(row => entities.ContainsKey(row.Object.RowId) && row.Territory.RowId > 0)
            .ToLookup(row => (entities[row.Object.RowId], row.Territory.RowId));
        Regions = groups.Select(group =>
        {
            var territoryId = group.Territory.RowId;
            var mapId = territoryRows.GetRowOrDefault(territoryId)?.Map.RowId;
            var fieldNumber = 0;
            var currents = group.AetherCurrents.Where(reference => reference.RowId > 0 && reference.ValueNullable.HasValue)
                .Select(reference => reference.Value)
                .DistinctBy(row => row.RowId)
                .Select(row => new FlightCurrent(row, row.Quest.RowId, row.Quest.RowId == 0 ? ++fieldNumber : 0,
                    locations[(row.RowId, territoryId)].OrderBy(level => level.Map.RowId != mapId)
                        .ThenBy(level => level.RowId).Select(level => (Level?)level).FirstOrDefault()))
                .ToArray();
            return new FlightRegion(group, territories[group.RowId].Append(territoryId).Distinct().ToArray(), currents);
        }).Where(group => group.Currents.Length > 0).ToArray();
    }

    internal FlightRegion[] Regions { get; }
}

/// <summary>`Data` of `vol` without zone: one row per flight progression.</summary>
internal sealed record FlightRegionData(string Zone, uint Territoire, string? Extension, bool VolDebloque,
    int VentsObtenus, int VentsTotal, int QuetesFaites, int QuetesTotal);
internal sealed record FlightSummaryData(FlightRegionData[] Regions);

/// <summary>`Data` of `vol ZONE`: every aether current of the progression with its state.</summary>
internal sealed record FlightCurrentData(string Nom, bool Obtenu, double? X, double? Y, uint? Quete);
internal sealed record FlightDetailData(string Zone, uint Territoire, string? Extension, bool VolDebloque, FlightCurrentData[] Vents);

internal sealed class FlightGuide(GameCatalog data, ICharacter character, QuestAvailability? shared = null)
{
    private readonly QuestAvailability availability = shared ?? new(data, character);
    private const uint RealmRebornFlightSet = 19;

    internal GuideReply Run(string query)
    {
        var regions = data.Flights.Regions;
        if (string.IsNullOrWhiteSpace(query))
            return Summary(regions);

        if (QuestGraph.Normalize(query) == "ici")
        {
            var set = data.Sheet<TerritoryType>().GetRowOrDefault(character.TerritoryId)?.AetherCurrentCompFlgSet.RowId;
            var region = regions.FirstOrDefault(region => region.Set.RowId == set);
            return region is null
                ? GuideReply.Error(Loc.T("Aucune progression du vol répertoriée pour la zone actuelle."))
                : Details(region, character.TerritoryId);
        }

        var entries = regions.SelectMany(region => region.TerritoryIds.Select(territory =>
            (Region: region, Territory: territory, Name: data.Zone(territory) ?? ""))).ToArray();
        var matches = Guide.Matches(entries, entry => entry.Name, query).ToArray();
        if (matches.Length == 0)
            return GuideReply.Error(Loc.F("Aucune zone de vol trouvée pour « {0} ».", query));
        if (matches.Select(entry => entry.Name).Distinct().Skip(1).Any())
            return GuideReply.Error([Loc.T("Précise le nom de la zone :"), .. matches.Select(entry => entry.Name).Distinct().Take(12)]);
        return Details(matches[0].Region, matches[0].Territory);
    }

    private GuideReply Summary(FlightRegion[] regions)
    {
        var remaining = regions.Where(region => !character.FlyingZones.Contains(region.Set.RowId)).ToArray();
        var lines = new List<string> { Loc.F("Vol — {0} progression(s) restante(s), {1} débloquée(s).", remaining.Length, regions.Length - remaining.Length) };
        foreach (var region in remaining.OrderBy(region => region.Set.RowId == RealmRebornFlightSet ? 0 : region.Set.RowId))
        {
            var name = region.Set.RowId == RealmRebornFlightSet ? Loc.T("A Realm Reborn (zones de départ)") :
                data.Zone(region.Set.Territory.RowId) ?? Loc.F("Zone #{0}", region.Set.Territory.RowId);
            var missing = Remaining(region);
            var blues = region.Set.RowId == RealmRebornFlightSet ? "" : Loc.F(" · {0} bleue(s) restante(s) dans la zone", RemainingBlue(region.Set.Territory.RowId));
            lines.Add(Loc.F("  - {0} : {1}{2}", name, Counts(region, missing), blues));
        }
        if (remaining.Length > 0)
            lines.Add(Loc.T("Pour voir les coordonnées et les quêtes précises, lance « vol » avec le nom d’une zone."));
        var rows = regions.OrderBy(region => region.Set.RowId == RealmRebornFlightSet ? 0 : region.Set.RowId).Select(region =>
        {
            var missing = Remaining(region);
            var fields = region.Currents.Count(row => row.QuestId == 0);
            var quests = region.Currents.Length - fields;
            var territory = region.Set.Territory.RowId;
            return new FlightRegionData(
                region.Set.RowId == RealmRebornFlightSet ? Loc.T("A Realm Reborn (zones de départ)") : data.Zone(territory) ?? Loc.F("Zone #{0}", territory),
                territory, StructuredPoints.ExtensionOf(data, territory), character.FlyingZones.Contains(region.Set.RowId),
                fields - missing.Count(row => row.QuestId == 0), fields, quests - missing.Count(row => row.QuestId != 0), quests);
        }).ToArray();
        return new GuideReply(true, lines) { Data = new FlightSummaryData(rows) };
    }

    private GuideReply Details(FlightRegion region, uint territory)
    {
        var name = data.Zone(territory) ?? Loc.F("Zone #{0}", territory);
        var lines = new List<string>();
        var missing = Remaining(region);
        var unlocked = character.FlyingZones.Contains(region.Set.RowId);
        var state = unlocked ? Loc.T("vol débloqué") : missing.Length > 0 ? Loc.T("vol à débloquer") : Loc.T("état du vol à confirmer");
        lines.Add(Loc.F("{0} — {1}", name, state));
        lines.Add(Loc.F("Quêtes bleues restantes dans la zone : {0}.", RemainingBlue(territory)));
        var structured = new FlightDetailData(name, territory, StructuredPoints.ExtensionOf(data, territory), unlocked,
            region.Currents.OrderBy(current => current.QuestId != 0).Select(current => CurrentData(current, unlocked)).ToArray());
        if (unlocked)
            return new GuideReply(true, lines) { Data = structured };

        lines.Add(Loc.F("Progression : {0}.", Counts(region, missing)));
        if (region.Set.RowId == RealmRebornFlightSet)
            lines.Add(Loc.T("Ce déblocage par l’épopée est commun aux zones de départ d’A Realm Reborn."));
        foreach (var current in missing.Where(row => row.QuestId == 0))
        {
            var line = Loc.F("  - Vent du terrain n°{0} [#{1}]", current.FieldNumber, current.Row.RowId);
            if (current.Location is { } location && data.Position(location) is { } position)
            {
                line += $" — {position}";
                var points = data.Zones.TeleportsFor(location.Territory.RowId).ToArray();
                var nearest = ZoneIndex.Nearest(location, points.Where(point => character.UnlockedAetherytes.Contains(point.Id)).ToArray())
                    ?? ZoneIndex.Nearest(location, points);
                if (nearest is not null)
                    line += Loc.F(" · TP {0}{1}", nearest.Name, character.UnlockedAetherytes.Contains(nearest.Id) ? "" : Loc.T(" (à harmoniser)"));
            }
            else
                line += Loc.T(" — coordonnées indisponibles. Utilise la boussole éthéréenne dans cette zone");
            lines.Add(line + ".");
        }
        foreach (var current in missing.Where(row => row.QuestId != 0))
            AddQuest(lines, current.QuestId);
        if (missing.Any(row => row.QuestId == 0 && row.Location is not null))
            lines.Add(Loc.F("Sur la carte du jeu : carte vents {0}", territory == character.TerritoryId ? "ici" : $"\"{name}\""));
        return new GuideReply(true, lines) { Data = structured };
    }

    private FlightCurrentData CurrentData(FlightCurrent current, bool unlocked)
    {
        var obtained = unlocked || character.AttunedCurrents.Contains(current.Row.RowId);
        if (current.QuestId == 0)
        {
            var (x, y) = StructuredPoints.At(data, current.Location);
            return new FlightCurrentData(Loc.F("Vent du terrain n°{0}", current.FieldNumber), obtained, x, y, null);
        }
        var start = data.Sheet<Quest>().GetRowOrDefault(current.QuestId)?.IssuerLocation.ValueNullable;
        var (qx, qy) = StructuredPoints.At(data, start);
        return new FlightCurrentData(data.Graph.Name(current.QuestId), obtained, qx, qy, current.QuestId);
    }

    private FlightCurrent[] Remaining(FlightRegion region) =>
        character.FlyingZones.Contains(region.Set.RowId) ? [] :
            region.Currents.Where(row => !character.AttunedCurrents.Contains(row.Row.RowId)).ToArray();

    private string Counts(FlightRegion region, FlightCurrent[] missing)
    {
        var field = missing.Count(row => row.QuestId == 0);
        var blue = missing.Count(row => row.QuestId != 0 && IsBlue(row.QuestId));
        var maximumFields = region.Currents.Count(row => row.QuestId == 0);
        var maximumQuests = region.Currents.Length - maximumFields;
        var questsLeft = missing.Length - field;
        // Written as what the player HAS ("2/4 obtenus"): "remaining/total" read backwards on the overview page.
        return Loc.F("vents du terrain {0}/{1} obtenus · quêtes de vol {2}/{3} faites ({4} restantes, dont {5} bleues)",
            maximumFields - field, maximumFields, maximumQuests - questsLeft, maximumQuests, questsLeft, blue);
    }

    private bool IsBlue(uint id) =>
        data.Sheet<Quest>().GetRowOrDefault(id) is { } quest && data.Sheet<EventIconType>().GetRowOrDefault(quest.EventIconType.RowId)?.MapIconAvailable == ZoneIndex.BlueQuestMapIcon;

    private int RemainingBlue(uint territory) => data.Zones.Quests(territory)
        .Count(row => row.Blue && ZoneIndex.IsRemaining(row.Quest, character.Sequence(row.Quest.RowId), character));

    private void AddQuest(List<string> lines, uint id)
    {
        var row = data.Sheet<Quest>().GetRowOrDefault(id);
        var kind = IsBlue(id) ? Loc.T("Quête bleue de vol") : row?.EventIconType.RowId == 3 ? Loc.T("Épopée") : Loc.T("Quête de vol");
        var step = character.Sequence(id);
        var completed = character.Completed(id);
        var access = !step.HasValue && !completed && row is { } pending ? availability.Check(pending) : null;
        var state = step.HasValue ? Loc.T("en cours") : completed ? Loc.T("quête terminée, vent à confirmer") : access?.StatusLabel ?? Loc.T("accessibilité à confirmer");
        lines.Add(Loc.F("  - {0} : {1} · {2}.", kind, data.Graph.Display(id), state));
        if (row is not { } quest)
            return;
        if (step is byte sequence)
        {
            foreach (var target in data.ActiveObjectives(quest, sequence))
                lines.Add(Loc.F("    Objectif : {0}.", target));
            return;
        }
        if (character.Completed(id))
            return;
        if (data.StartingPoint(quest) is { } start)
            lines.Add(Loc.F("    Départ : {0}.", start));
        if (access is not null)
        {
            lines.AddRange(access.Blockers.Select(reason => $"    - {reason}"));
            if (access.JobSwitch is { } jobHint)
                lines.Add($"    - {jobHint}");
            lines.AddRange(access.Unknowns.Select(reason => Loc.F("    - À vérifier : {0}", reason)));
        }
    }
}
