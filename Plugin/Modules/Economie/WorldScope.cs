// Which worlds the character can buy from: same data center (world visit) and same region (data center travel),
// read from the World and WorldDCGroupType sheets.

using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

/// <param name="HomeName">Name of the home world.</param>
/// <param name="DcName">Data center name as Universalis writes it.</param>
/// <param name="RegionName">Universalis region name ("Europe"…), or null when the region has no Universalis scope.</param>
/// <param name="Names">World id → name for every public world of the region.</param>
/// <param name="DcWorlds">Public worlds of the home data center (home world included).</param>
/// <param name="RegionWorlds">Public worlds of the region (home data center included).</param>
/// <param name="Approximate">True when Universalis' data-center list was unavailable: the game sheets put the Chaos and Light worlds
/// in one group, so the "data center" then covers both.</param>
internal sealed record WorldScope(uint HomeId, string HomeName, string DcName, string? RegionName,
    IReadOnlyDictionary<uint, string> Names, IReadOnlySet<uint> DcWorlds, IReadOnlySet<uint> RegionWorlds, bool Approximate = false)
{
    /// <summary>Universalis region names by WorldDCGroupType.Region.</summary>
    private static readonly Dictionary<int, string> Regions = new() { [1] = "Japan", [2] = "North-America", [3] = "Europe", [4] = "Oceania" };

    internal string DisplayName(uint worldId) => Names.GetValueOrDefault(worldId) ?? Loc.F("monde #{0}", worldId);

    /// <summary>The widest scope that exists (region, else data center).</summary>
    internal string WidestScope => RegionName ?? DcName;

    /// <param name="centers">Universalis' data centers (exact split of the worlds); empty = deduce from the sheets, approximately.</param>
    internal static WorldScope? Resolve(GameCatalog data, uint homeWorldId, IReadOnlyList<MarketDataCenter>? centers = null)
    {
        var worlds = data.Sheet<World>();
        if (homeWorldId == 0 || worlds.GetRowOrDefault(homeWorldId) is not { } home || data.Sheet<WorldDCGroupType>().GetRowOrDefault(home.DataCenter.RowId) is not { } center)
            return null;
        var groups = data.Sheet<WorldDCGroupType>();
        var region = center.Region.RowId;
        var regionWorlds = worlds.Where(world => world.IsPublic && !world.Name.IsEmpty
            && groups.GetRowOrDefault(world.DataCenter.RowId) is { } group && group.Region.RowId == region).ToArray();
        if (centers?.FirstOrDefault(known => known.Worlds.Contains(homeWorldId)) is { } own)
        {
            // Public worlds of every data center of the same region (World.IsPublic); names come from the sheet.
            var inRegion = centers.Where(known => known.Region == own.Region).SelectMany(known => known.Worlds).Distinct()
                .Select(id => worlds.GetRowOrDefault(id)).OfType<World>().Where(world => world.IsPublic && !world.Name.IsEmpty).ToArray();
            return new WorldScope(homeWorldId, home.Name.ExtractText(), own.Name, own.Region,
                inRegion.ToDictionary(world => world.RowId, world => world.Name.ExtractText()),
                inRegion.Where(world => own.Worlds.Contains(world.RowId)).Select(world => world.RowId).ToHashSet(),
                inRegion.Select(world => world.RowId).ToHashSet());
        }
        return new WorldScope(homeWorldId, home.Name.ExtractText(), center.Name.ExtractText(),
            Regions.GetValueOrDefault((int)region),
            regionWorlds.ToDictionary(world => world.RowId, world => world.Name.ExtractText()),
            regionWorlds.Where(world => world.DataCenter.RowId == home.DataCenter.RowId).Select(world => world.RowId).ToHashSet(),
            regionWorlds.Select(world => world.RowId).ToHashSet(), Approximate: true);
    }
}
