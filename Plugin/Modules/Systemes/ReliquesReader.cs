// Game-thread entry of `reliques`: the weapons owned or worn come from the same container read as `inventaire`.

namespace GuideFFXIVTerminal;

internal sealed partial class ReliquesModule
{
    public object? ReadGame(GameReadContext context, GuideRequest request) => InventaireReader.Read(context);
}
