// What the game thread copies for `equipement`: the worn gear, slot by slot. Plain records.

namespace GuideFFXIVTerminal;

/// <summary>One materia melded on a piece: the Materia sheet row and its grade (0 = first grade).</summary>
internal sealed record WornMateria(ushort Materia, byte Grade);

/// <param name="Slot">Position in the equipped container (0 main hand, 1 off hand, 2 head, 3 body, 4 hands, 6 legs, 7 feet, 8 ears, 9 neck, 10 wrists, 11-12 rings, 13 soul crystal).</param>
/// <param name="ConditionPercent">Durability in percent, or null when not read.</param>
/// <param name="SpiritbondPercent">Spiritbond in percent, or null when not read.</param>
internal sealed record WornPiece(int Slot, uint ItemId, bool Hq, IReadOnlyList<WornMateria> Materia, int? ConditionPercent, int? SpiritbondPercent);

/// <param name="Pieces">Worn items (empty slots left out).</param>
/// <param name="GameItemLevel">Average item level shown by the game, or null when not read.</param>
internal sealed record EquipementSnapshot(IReadOnlyList<WornPiece> Pieces, int? GameItemLevel);
