namespace DeepDungeon.Fsd.Core;

public readonly record struct RoomFinishPomanderDecision
{
	public RoomFinishPomanderDecisionKind Kind { get; init; }

	public uint? SlotIndex { get; init; }

	public string? Reason { get; init; }
}
