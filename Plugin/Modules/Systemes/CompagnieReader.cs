// Game-thread part of `compagnie`: squadron timers from PlayerState (plain field reads, no game call).

using FFXIVClientStructs.FFXIV.Client.Game.UI;

namespace GuideFFXIVTerminal;

internal sealed partial class CompagnieModule
{
    public unsafe object? ReadGame(GameReadContext context, GuideRequest request)
    {
        try
        {
            var state = PlayerState.Instance();
            if (state is null)
                return null;
            static DateTimeOffset? At(int seconds) => seconds > 0 ? DateTimeOffset.FromUnixTimeSeconds(seconds) : null;
            return new CompagnieSnapshot(At(state->SquadronMissionCompletionTimestamp), At(state->SquadronTrainingCompletionTimestamp),
                state->ActiveGcArmyExpedition, state->ActiveGcArmyTraining);
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            return null;
        }
    }
}
