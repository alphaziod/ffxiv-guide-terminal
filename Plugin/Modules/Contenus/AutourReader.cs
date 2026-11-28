// Game-thread part of `autour`: which vistas the character has already seen (same read as `exploration`).

using Lumina.Excel.Sheets;

namespace GuideFFXIVTerminal;

internal sealed partial class AutourModule
{
    public void Prepare(GameCatalog data, GuideRequest request) => _ = VistaCatalog.For(data);

    public object? ReadGame(GameReadContext context, GuideRequest request)
    {
        try
        {
            var sheet = context.Data.Sheet<Adventure>();
            return new AutourSnapshot(VistaCatalog.For(context.Data).All
                .Where(vista => sheet.GetRowOrDefault(vista.Id) is { } row && context.Unlocks.IsAdventureComplete(row)).Select(vista => vista.Id).ToHashSet());
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return new AutourSnapshot(null);
        }
    }
}
