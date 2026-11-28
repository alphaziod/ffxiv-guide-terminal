// What the game exposes about the adventurer squadron, copied on the game thread (null = not read).

namespace GuideFFXIVTerminal;

/// <param name="MissionDone">End of the running squadron mission (null = none running).</param>
/// <param name="TrainingDone">End of the running squadron training (null = none running).</param>
/// <param name="ExpeditionId">GcArmyExpedition row of the running mission (0 = none).</param>
/// <param name="TrainingId">GcArmyTraining row of the running training (0 = none).</param>
internal sealed record CompagnieSnapshot(DateTimeOffset? MissionDone, DateTimeOffset? TrainingDone, int ExpeditionId, int TrainingId);
