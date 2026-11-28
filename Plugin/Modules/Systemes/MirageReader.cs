// Game-thread part of `mirage`: prism box ids and armoire contents. Read-only: no restore, no withdraw.

using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using Lumina.Excel.Sheets;
using GameCabinet = FFXIVClientStructs.FFXIV.Client.Game.UI.Cabinet;
using CabinetRow = Lumina.Excel.Sheets.Cabinet;

namespace GuideFFXIVTerminal;

internal sealed partial class MirageModule
{
    public unsafe object? ReadGame(GameReadContext context, GuideRequest request)
    {
        List<uint>? prism = null;
        List<uint>? cabinetItems = null;
        try
        {
            var mirage = MirageManager.Instance();
            if (mirage is not null && mirage->PrismBoxLoaded)
            {
                prism = [];
                foreach (var id in mirage->PrismBoxItemIds)
                    if (id != 0)
                        prism.Add(Normalize(id));
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            prism = null;
        }
        try
        {
            var ui = UIState.Instance();
            // Native functions: only called when their address was resolved for this game version.
            if (ui is not null && GameCabinet.Addresses.IsItemInCabinet.Value != 0 && ui->Cabinet.IsCabinetLoaded())
            {
                cabinetItems = [];
                foreach (var row in context.Data.Sheet<CabinetRow>())
                    if (row.Item.RowId > 0 && ui->Cabinet.IsItemInCabinet(row.RowId))
                        cabinetItems.Add(row.Item.RowId);
            }
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            cabinetItems = null;
        }
        return new MirageSnapshot(prism, cabinetItems);
    }
}
