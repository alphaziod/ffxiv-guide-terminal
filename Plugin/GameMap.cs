// Draws the guide's markers on the in-game map.
//
// The game keeps one "flag" marker and up to 12 temporary markers (the ones the gathering
// log uses). Every call first clears both, so a new `carte` command always replaces the
// previous one. Native functions are only called when their address was resolved for the
// running game version; otherwise the command reports an error instead of risking a crash.

using System.Numerics;
using Dalamud.Plugin.Services;
using AgentMap = FFXIVClientStructs.FFXIV.Client.UI.Agent.AgentMap;
using GameMapType = FFXIVClientStructs.FFXIV.Client.UI.Agent.MapType;

namespace GuideFFXIVTerminal;

internal sealed unsafe class GameMap(IFramework framework) : IMapDisplay
{
    /// <summary>Style flag the gathering log uses for its circled temporary markers.</summary>
    private const uint CircleStyle = 4;

    public string? Show(IReadOnlyList<MapPin> pins, string title) => Translated(framework.RunOnFrameworkThread(() => Perf.OnGameThread(() =>
    {
        if (pins.Count == 0)
            return "Aucun point à marquer.";
        // Same guard as the farm: nothing is opened or written in a duty, during a zone change or a cutscene.
        if (FarmModule.OpenBlocker() is { } blocked)
            return blocked switch
            {
                "en instance" => "Carte non ouverte : tu es en instance. Réessaie une fois sorti.",
                "changement de zone" => "Carte non ouverte : changement de zone en cours. Réessaie dans un instant.",
                _ => "Carte non ouverte : cinématique en cours. Réessaie à la fin.",
            };
        if (AgentMap.Addresses.SetFlagMapMarker.Value == 0 || AgentMap.Addresses.OpenMap.Value == 0)
            return "Les fonctions de carte du jeu sont introuvables pour cette version. Mets Dalamud à jour.";
        var agent = AgentMap.Instance();
        if (agent is null)
            return "La carte du jeu est indisponible.";

        ClearMarkers(agent);
        var first = pins[0];
        agent->SetFlagMapMarker(first.TerritoryId, first.MapId, new Vector3(first.World.X, 0, first.World.Y), first.Icon);

        // Several points: add them as temporary markers (world coordinates, radius in world units).
        var several = pins.Count > 1 && AgentMap.Addresses.AddGatheringTempMarker.Value != 0;
        if (several)
            foreach (var pin in pins.Take(MapGuide.MaxPins))
                agent->AddGatheringTempMarker((int)MathF.Round(pin.World.X), (int)MathF.Round(pin.World.Y),
                    Math.Max(pin.Radius, 0), pin.Icon, CircleStyle, pin.Label);

        // An already open map does not refresh: close it first (as HuntBuddy and GatherBuddy do).
        agent->AgentInterface.Hide();
        agent->OpenMap(first.MapId, first.TerritoryId, title, several ? GameMapType.GatheringLog : GameMapType.FlagMarker);
        return null;
    })).GetAwaiter().GetResult());

    /// <summary>The French error text of the game thread, in the language of the answer (that thread does not know it).</summary>
    private static string? Translated(string? error) => error is null ? null : Loc.T(error);

    public string? Clear() => Translated(framework.RunOnFrameworkThread(() => Perf.OnGameThread(() =>
    {
        var agent = AgentMap.Instance();
        if (agent is null)
            return "La carte du jeu est indisponible.";
        ClearMarkers(agent);
        return (string?)null;
    })).GetAwaiter().GetResult());

    private static void ClearMarkers(AgentMap* agent)
    {
        agent->FlagMarkerCount = 0;
        agent->TempMapMarkerCount = 0;
    }
}
