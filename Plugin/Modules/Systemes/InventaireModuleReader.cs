// Game-thread entry of `inventaire` (the reading itself lives in InventaireReader).

namespace GuideFFXIVTerminal;

internal sealed partial class InventaireModule
{
    public object? ReadGame(GameReadContext context, GuideRequest request) => InventaireReader.Read(context);
}
