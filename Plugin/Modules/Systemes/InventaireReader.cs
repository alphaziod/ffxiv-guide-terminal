// Game-thread part of `inventaire`, `ventes` and the `objet` breakdown: copies the player's
// containers and, for the retainer whose inventory is open, its pages and market listings.
// Read-only: only container lookups and plain field reads.

using Dalamud.Game.Inventory;
using FFXIVClientStructs.FFXIV.Client.Game;
using GameInventoryType = Dalamud.Game.Inventory.GameInventoryType;

namespace GuideFFXIVTerminal;

internal static class InventaireReader
{
    private static readonly (GameInventoryType Type, string Space)[] Own =
    [
        (GameInventoryType.Inventory1, "sacs"), (GameInventoryType.Inventory2, "sacs"),
        (GameInventoryType.Inventory3, "sacs"), (GameInventoryType.Inventory4, "sacs"),
        (GameInventoryType.EquippedItems, "équipement porté"),
        (GameInventoryType.ArmoryMainHand, "arsenal"), (GameInventoryType.ArmoryOffHand, "arsenal"),
        (GameInventoryType.ArmoryHead, "arsenal"), (GameInventoryType.ArmoryBody, "arsenal"),
        (GameInventoryType.ArmoryHands, "arsenal"), (GameInventoryType.ArmoryWaist, "arsenal"),
        (GameInventoryType.ArmoryLegs, "arsenal"), (GameInventoryType.ArmoryFeets, "arsenal"),
        (GameInventoryType.ArmoryEar, "arsenal"), (GameInventoryType.ArmoryNeck, "arsenal"),
        (GameInventoryType.ArmoryWrist, "arsenal"), (GameInventoryType.ArmoryRings, "arsenal"),
        (GameInventoryType.ArmorySoulCrystal, "arsenal"),
        (GameInventoryType.SaddleBag1, "sacoche"), (GameInventoryType.SaddleBag2, "sacoche"),
        (GameInventoryType.PremiumSaddleBag1, "sacoche premium"), (GameInventoryType.PremiumSaddleBag2, "sacoche premium"),
        (GameInventoryType.Crystals, "cristaux"), (GameInventoryType.KeyItems, "objets-clés"),
    ];

    private static readonly (GameInventoryType Type, InventoryType Native)[] RetainerPages =
    [
        (GameInventoryType.RetainerPage1, InventoryType.RetainerPage1), (GameInventoryType.RetainerPage2, InventoryType.RetainerPage2),
        (GameInventoryType.RetainerPage3, InventoryType.RetainerPage3), (GameInventoryType.RetainerPage4, InventoryType.RetainerPage4),
        (GameInventoryType.RetainerPage5, InventoryType.RetainerPage5), (GameInventoryType.RetainerPage6, InventoryType.RetainerPage6),
        (GameInventoryType.RetainerPage7, InventoryType.RetainerPage7), (GameInventoryType.RetainerEquippedItems, InventoryType.RetainerEquippedItems),
        (GameInventoryType.RetainerCrystals, InventoryType.RetainerCrystals),
    ];

    internal static InventorySnapshot Read(GameReadContext context) => new(ReadOwn(context), ReadRetainers(context));

    private static List<SpaceStack>? ReadOwn(GameReadContext context)
    {
        try
        {
            var stacks = new List<SpaceStack>();
            foreach (var (type, space) in Own)
                foreach (var slot in context.Inventory.GetInventoryItems(type))
                    if (slot.BaseItemId > 0 && slot.Quantity > 0)
                        stacks.Add(new SpaceStack(slot.BaseItemId, (int)slot.Quantity, slot.IsHq, space));
            return stacks;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return null;
        }
    }

    private static unsafe List<RetainerRead>? ReadRetainers(GameReadContext context)
    {
        try
        {
            var manager = RetainerManager.Instance();
            if (manager is null || !manager->IsReady)
                return null;
            var items = InventoryManager.Instance();
            var list = new List<RetainerRead>();
            for (var index = 0u; index < manager->GetRetainerCount(); index++)
            {
                var retainer = manager->GetRetainerBySortedIndex(index);
                if (retainer is null || retainer->RetainerId == 0)
                    continue;
                // Retainer containers hold the last retainer that was opened.
                var opened = items is not null && retainer->RetainerId == manager->LastSelectedRetainerId;
                list.Add(new RetainerRead(retainer->RetainerId.ToString(), retainer->NameString, retainer->ItemCount,
                    opened ? ReadPages(context, items) : null, opened ? ReadListings(context, items) : null));
            }
            return list;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return null;
        }
    }

    private static unsafe List<RetainerStack>? ReadPages(GameReadContext context, InventoryManager* items)
    {
        var first = items->GetInventoryContainer(InventoryType.RetainerPage1);
        if (first is null || !first->IsLoaded)
            return null;
        var stacks = new List<RetainerStack>();
        foreach (var (type, native) in RetainerPages)
        {
            var container = items->GetInventoryContainer(native);
            if (container is null || !container->IsLoaded)
                continue;
            foreach (var slot in context.Inventory.GetInventoryItems(type))
                if (slot.BaseItemId > 0 && slot.Quantity > 0)
                    stacks.Add(new RetainerStack(slot.BaseItemId, (int)slot.Quantity, slot.IsHq));
        }
        return stacks;
    }

    private static unsafe List<RetainerListing>? ReadListings(GameReadContext context, InventoryManager* items)
    {
        var market = items->GetInventoryContainer(InventoryType.RetainerMarket);
        if (market is null || !market->IsLoaded)
            return null;
        var prices = items->RetainerMarketPrices;
        var listings = new List<RetainerListing>();
        foreach (var slot in context.Inventory.GetInventoryItems(GameInventoryType.RetainerMarket))
            if (slot.BaseItemId > 0 && slot.Quantity > 0 && slot.InventorySlot < (uint)prices.Length)
                listings.Add(new RetainerListing(slot.BaseItemId, (int)slot.Quantity, slot.IsHq, (uint)Math.Min(prices[(int)slot.InventorySlot], uint.MaxValue)));
        return listings;
    }
}
