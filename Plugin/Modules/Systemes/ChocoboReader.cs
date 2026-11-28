// Game-thread part of `chocobo`: UIState.Buddy.CompanionInfo plain fields, barding and command unlock flags.

using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

internal sealed partial class ChocoboModule
{
    public unsafe object? ReadGame(GameReadContext context, GuideRequest request)
    {
        try
        {
            var ui = UIState.Instance();
            if (ui is null)
                return null;
            ref var info = ref ui->Buddy.CompanionInfo;
            HashSet<uint>? barding = null;
            // Native function: only called when its address was resolved for this game version.
            if (CompanionInfo.Addresses.IsBuddyEquipUnlocked.Value != 0)
            {
                barding = [];
                foreach (var row in context.Data.Sheet<BuddyEquip>())
                    if (row.RowId > 0 && !row.Name.IsEmpty && info.IsBuddyEquipUnlocked(row.RowId))
                        barding.Add(row.RowId);
            }
            HashSet<uint>? commands = [];
            foreach (var row in context.Data.Sheet<BuddyAction>())
                if (row.RowId > 0 && !row.Name.IsEmpty && row.UnlockLink != 0)
                {
                    if (!ui->UnlockLinksBitArray.TryGet(row.UnlockLink, out var unlocked))
                    {
                        commands = null;
                        break;
                    }
                    if (unlocked)
                        commands.Add(row.RowId);
                }
            return new ChocoboSnapshot(info.Rank, info.CurrentXP, info.Stars, info.SkillPoints, info.TimeLeft, info.FavoriteFeed, barding, commands);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return null;
        }
    }
}
