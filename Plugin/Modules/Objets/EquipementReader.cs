// Game-thread part of `equipement`: copies the worn gear (item, quality, melded materia, condition,
// spiritbond) and the average item level shown by the game. Plain field reads only.

using Dalamud.Game.Inventory;
using FFXIVClientStructs.FFXIV.Client.Game.UI;

namespace GuideFFXIVTerminal;

internal sealed partial class EquipementModule
{
    public object? ReadGame(GameReadContext context, GuideRequest request) => Read(context);

    private static unsafe EquipementSnapshot? Read(GameReadContext context)
    {
        try
        {
            var pieces = new List<WornPiece>();
            foreach (var slot in context.Inventory.GetInventoryItems(GameInventoryType.EquippedItems))
            {
                if (slot.BaseItemId == 0)
                    continue;
                var materia = new List<WornMateria>();
                var ids = slot.Materia;
                var grades = slot.MateriaGrade;
                for (var index = 0; index < ids.Length && index < grades.Length; index++)
                    if (ids[index] != 0)
                        materia.Add(new WornMateria(ids[index], grades[index]));
                pieces.Add(new WornPiece((int)slot.InventorySlot, slot.BaseItemId, slot.IsHq, materia,
                    (int)Math.Round(slot.Condition / 300.0), slot.IsCollectable ? (int?)null : (int)(slot.SpiritbondOrCollectability / 100)));
            }
            var ui = UIState.Instance();
            return new EquipementSnapshot(pieces, ui is null ? null : (int)ui->CurrentItemLevel);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return null;
        }
    }
}
