namespace DeepDungeon.Fsd.Core;

public readonly record struct FloorInitDecision
{
	public uint? SlotIndex { get; init; }

	public string? Reason { get; init; }

	public bool ShouldUse => SlotIndex.HasValue;
}
