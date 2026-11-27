// Icon ids used by the map markers.

using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

/// <summary>
/// Small game map icons (ui/icon/060000 to 071000), checked against the client files.
/// They reuse the map legend style so the markers stay discreet.
/// </summary>
internal static class MapIcons
{
    internal const uint Flag = 60561;          // default red flag
    internal const uint Vendor = 60412;        // coin purse (shop)
    internal const uint Fishing = 60465;       // small golden fish
    internal const uint AetherCurrent = 60653; // green aether current swirl
    internal const uint SideQuest = 71021;     // golden "!"
    internal const uint BlueQuest = 71141;     // blue "!" with a plus
    internal const uint MainQuest = 71001;     // main scenario meteor
    internal const uint Hunt = 60571;          // mark bill poster
    internal const uint EliteHunt = 63855;     // elite mark
    internal const uint Fate = 61710;          // FATE star

    /// <summary>Quest icon from the client's EventIconType ("available" icon = base + 1).</summary>
    internal static uint Quest(GameCatalog data, Quest quest) =>
        data.Sheet<EventIconType>().GetRowOrDefault(quest.EventIconType.RowId)?.MapIconAvailable switch
        {
            71000 => MainQuest,
            71140 => BlueQuest,
            _ => SideQuest,
        };

    /// <summary>Gathering icon (pickaxe, hammer, hatchet, sickle) of a gathering point type.</summary>
    internal static uint Gathering(GameCatalog data, uint gatheringType) =>
        data.Sheet<GatheringType>().GetRowOrDefault(gatheringType) is { IconMain: > 0 } type ? (uint)type.IconMain : Flag;
}
