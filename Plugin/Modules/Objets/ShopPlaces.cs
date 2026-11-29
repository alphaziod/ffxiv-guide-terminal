// Where a shop stands: the NPC (or NPCs) holding a SpecialShop or a Grand Company shop, with zone,
// map coordinates and nearest aetheryte. Built once per catalog from the NPC sheet; read by the
// `objet`, `equipement` and `monnaie` relations.

using System.Runtime.CompilerServices;
using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

/// <summary>Where an NPC stands. Every part may be null when the sheets do not give it.</summary>
internal sealed record ShopPlace(string? Pnj, string? Zone, double? X, double? Y, string? Etherite);

internal sealed class ShopPlaces
{
    /// <summary>NPCs of each shop (names-free, shared) and the places in the names of each answer language.</summary>
    private sealed class Holder
    {
        public Dictionary<uint, List<uint>>? Npcs;
        public readonly Dictionary<string, ShopPlaces> ByLanguage = [];
    }

    private static readonly ConditionalWeakTable<GameCatalog, Holder> Cache = [];
    private const int MaxPerShop = 3;

    private readonly GameCatalog data;
    private readonly Dictionary<uint, List<uint>> npcsByShop;
    private readonly Dictionary<uint, ShopPlace[]> places = [];

    internal static ShopPlaces For(GameCatalog data)
    {
        var holder = Cache.GetValue(data, _ => new Holder());
        lock (holder)
        {
            if (!holder.ByLanguage.TryGetValue(Loc.Lang, out var found))
            {
                holder.Npcs ??= BuildNpcs(data);
                holder.ByLanguage[Loc.Lang] = found = new ShopPlaces(data, holder.Npcs);
            }
            return found;
        }
    }

    private ShopPlaces(GameCatalog data, Dictionary<uint, List<uint>> npcsByShop)
    {
        this.data = data;
        this.npcsByShop = npcsByShop;
    }

    private static Dictionary<uint, List<uint>> BuildNpcs(GameCatalog data)
    {
        var npcsByShop = new Dictionary<uint, List<uint>>();
        var shops = data.Sheet<SpecialShop>().Select(row => row.RowId).ToHashSet();
        var topics = data.Sheet<TopicSelect>().ToDictionary(row => row.RowId);
        var handlers = data.Sheet<PreHandler>().ToDictionary(row => row.RowId);
        var talks = data.Sheet<CustomTalk>().ToDictionary(row => row.RowId);
        var inclusions = data.Sheet<InclusionShop>().ToDictionary(row => row.RowId);
        var categories = data.Sheet<InclusionShopCategory>().ToDictionary(row => row.RowId);
        var series = data.Subrows<InclusionShopSeries>().ToLookup(row => row.RowId);

        void Add(uint shop, uint npc)
        {
            if (!npcsByShop.TryGetValue(shop, out var list))
                npcsByShop[shop] = list = [];
            if (!list.Contains(npc))
                list.Add(npc);
        }

        // Follows what an NPC offers: a shop, a menu of shops, a pre-handler, a scripted talk or an inclusion shop.
        void Follow(uint npc, Lumina.Excel.RowRef reference, int depth)
        {
            if (reference.RowId == 0 || depth > 3)
                return;
            if (reference.Is<SpecialShop>())
            {
                if (shops.Contains(reference.RowId))
                    Add(reference.RowId, npc);
            }
            else if (reference.Is<GCShop>())
                Add(reference.RowId, npc);
            else if (reference.Is<TopicSelect>() && topics.TryGetValue(reference.RowId, out var topic))
                foreach (var shop in topic.Shop)
                    Follow(npc, shop, depth + 1);
            else if (reference.Is<PreHandler>() && handlers.TryGetValue(reference.RowId, out var handler))
                Follow(npc, handler.Target, depth + 1);
            else if (reference.Is<InclusionShop>() && inclusions.TryGetValue(reference.RowId, out var inclusion))
            {
                foreach (var category in inclusion.Category)
                    if (categories.TryGetValue(category.RowId, out var row))
                        foreach (var entry in series[row.InclusionShopSeries.RowId])
                            if (shops.Contains(entry.SpecialShop.RowId))
                                Add(entry.SpecialShop.RowId, npc);
            }
            else if (reference.Is<CustomTalk>() && talks.TryGetValue(reference.RowId, out var talk))
            {
                Follow(npc, talk.SpecialLinks, depth + 1);
                // Scripted shop menus: an argument of a SHOP… instruction is a SpecialShop row.
                foreach (var script in talk.Script)
                    if (shops.Contains(script.ScriptArg) && script.ScriptInstruction.ExtractText().Contains("SHOP", StringComparison.Ordinal))
                        Add(script.ScriptArg, npc);
            }
        }
        foreach (var npc in data.Sheet<ENpcBase>())
            foreach (var entry in npc.ENpcData)
                Follow(npc.RowId, entry, 0);
        return npcsByShop;
    }

    /// <summary>Up to three NPCs holding the shop, in sheet order. Empty when the sheets do not link the shop to an NPC.</summary>
    internal IReadOnlyList<ShopPlace> Of(uint shopId)
    {
        if (places.TryGetValue(shopId, out var known))
            return known;
        var npcs = NpcIndex.For(data);
        var found = new List<ShopPlace>();
        // Sheet links first, then the community table (Allagan Tools) for shops the sheets do not place.
        foreach (var npc in (npcsByShop.GetValueOrDefault(shopId) ?? []).Concat(data.Supplemental.NpcsOfShop(shopId)).Distinct())
        {
            var (name, _, level) = npcs.Describe(npc);
            ShopPlace place;
            if (level is { Territory.RowId: > 0 } spot)
            {
                var (x, y) = StructuredPoints.At(data, level);
                place = new ShopPlace(name, data.Zone(spot.Territory.RowId), x, y,
                    ZoneIndex.Nearest(level, data.Zones.TeleportsFor(spot.Territory.RowId).ToArray())?.Name);
            }
            else if (data.Supplemental.NpcPlace(npc) is { } listed)
                place = new ShopPlace(name, data.Zone(listed.TerritoryId), Math.Round(listed.Position.X, 1), Math.Round(listed.Position.Y, 1), NearestAetheryte(listed.TerritoryId, listed.Position));
            else
                place = new ShopPlace(name, null, null, null, null);
            if (!found.Contains(place))
                found.Add(place);
            if (found.Count == MaxPerShop)
                break;
        }
        return places[shopId] = [.. found];
    }

    /// <summary>Nearest aetheryte to a point given in map coordinates.</summary>
    private string? NearestAetheryte(uint territory, System.Numerics.Vector2 mapPoint)
    {
        var points = data.Zones.TeleportsFor(territory).ToArray();
        if (points.Length == 1)
            return points[0].Name;
        if (data.MapToWorld(territory, mapPoint) is not { } world)
            return null;
        return points.Where(point => point.TerritoryId == territory && point.Position.HasValue)
            .OrderBy(point => System.Numerics.Vector2.DistanceSquared(world, point.Position!.Value)).ThenBy(point => point.Id).FirstOrDefault()?.Name;
    }
}
