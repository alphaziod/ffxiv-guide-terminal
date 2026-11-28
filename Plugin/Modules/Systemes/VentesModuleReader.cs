// Game-thread entry of `ventes` (shares the retainer reading with `inventaire`).

namespace GuideFFXIVTerminal;

internal sealed partial class VentesModule
{
    public object? ReadGame(GameReadContext context, GuideRequest request) => InventaireReader.Read(context);
}
