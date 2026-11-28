// Game-thread part of `nettoyage`: the items saved in gear sets (never proposed for sale).

using FFXIVClientStructs.FFXIV.Client.UI.Misc;

namespace GuideFFXIVTerminal;

internal sealed partial class NettoyageModule
{
    public unsafe object? ReadGame(GameReadContext context, GuideRequest request)
    {
        try
        {
            var module = RaptureGearsetModule.Instance();
            if (module is null)
                return new NettoyageSnapshot(null);
            var items = new HashSet<uint>();
            foreach (ref var entry in module->Entries)
            {
                if (!entry.Flags.HasFlag(RaptureGearsetModule.GearsetFlag.Exists))
                    continue;
                foreach (ref var item in entry.Items)
                    if (item.ItemId > 0)
                        items.Add(item.ItemId % 1_000_000);   // HQ items are stored as id + 1 000 000
            }
            return new NettoyageSnapshot(items);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return new NettoyageSnapshot(null);
        }
    }
}
