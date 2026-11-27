// Where items come from: vendors, gathering points, fishing spots and rewards.

using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

/// <summary>
/// Item source lookups, built once. The objet, carte and transfo commands use it instead of
/// scanning the large game tables on every request.
/// </summary>
internal sealed class SourceIndex
{
    internal SourceIndex(GameCatalog data)
    {
        var shopRows = data.GilShopItems().Where(row => row.Item.RowId > 0).ToArray();
        ShopItems = shopRows.ToLookup(row => row.Item.RowId);
        var shopIds = shopRows.Select(row => row.RowId).ToHashSet();
        NpcsByShop = data.Sheet<ENpcBase>()
            .SelectMany(npc => npc.ENpcData.Where(entry => entry.RowId > 0 && shopIds.Contains(entry.RowId) && entry.Is<GilShop>())
                .Select(entry => (Shop: entry.RowId, Npc: npc.RowId)))
            .Distinct().ToLookup(pair => pair.Shop, pair => pair.Npc);
        var npcIds = NpcsByShop.SelectMany(group => group).ToHashSet();
        NpcLevels = data.Sheet<Level>().Where(row => npcIds.Contains(row.Object.RowId) && row.Territory.RowId > 0)
            .ToLookup(row => row.Object.RowId);

        var gatheringItems = data.Sheet<GatheringItem>().Where(row => row.Item.RowId > 0)
            .ToLookup(row => row.Item.RowId, row => row.RowId);
        var gatheringToItem = gatheringItems.SelectMany(group => group.Select(gathering => (Gathering: gathering, Item: group.Key)))
            .ToLookup(pair => pair.Gathering, pair => pair.Item);
        var basesByItem = data.Sheet<GatheringPointBase>()
            .SelectMany(basis => basis.Item.Where(entry => entry.RowId > 0 && entry.Is<GatheringItem>())
                .SelectMany(entry => gatheringToItem[entry.RowId]).Distinct().Select(item => (Item: item, Base: basis)))
            .ToLookup(pair => pair.Item, pair => pair.Base);
        BasesByItem = basesByItem;
        PointsByBase = data.Sheet<GatheringPoint>().Where(row => data.IsMappedZone(row.TerritoryType.RowId))
            .ToLookup(row => row.GatheringPointBase.RowId);
        FishingSpots = data.Sheet<FishingSpot>().Where(spot => spot.TerritoryType.RowId > 0)
            .SelectMany(spot => spot.Item.Where(fish => fish.RowId > 0).Select(fish => (Item: fish.RowId, Spot: spot)))
            .ToLookup(pair => pair.Item, pair => pair.Spot);
        QuestRewards = data.Sheet<Quest>().Where(row => row.RowId >= 65_536)
            .SelectMany(row => row.Reward.Where(reward => reward.RowId > 0 && reward.Is<Item>()).Select(reward => reward.RowId)
                .Concat(row.OptionalItemReward.Where(reward => reward.RowId > 0).Select(reward => reward.RowId))
                .Distinct().Select(item => (Item: item, Quest: row.RowId)))
            .ToLookup(pair => pair.Item, pair => pair.Quest);
        AchievementRewards = data.Sheet<Achievement>().Where(row => row.Item.RowId > 0)
            .ToLookup(row => row.Item.RowId, row => row.RowId);
    }

    internal ILookup<uint, GilShopItem> ShopItems { get; }
    internal ILookup<uint, uint> NpcsByShop { get; }
    internal ILookup<uint, Level> NpcLevels { get; }
    internal ILookup<uint, GatheringPointBase> BasesByItem { get; }
    internal ILookup<uint, GatheringPoint> PointsByBase { get; }
    internal ILookup<uint, FishingSpot> FishingSpots { get; }
    internal ILookup<uint, uint> QuestRewards { get; }
    internal ILookup<uint, uint> AchievementRewards { get; }

    internal bool SoldByVendor(uint itemId) => ShopItems.Contains(itemId);
    internal bool Gatherable(uint itemId) => BasesByItem.Contains(itemId) || FishingSpots.Contains(itemId);
}
