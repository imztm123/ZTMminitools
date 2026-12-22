namespace DeepDungeon.Fsd.Core;

public readonly record struct OutsideDutyOperationDecision
{
	public bool Allowed { get; init; }

	public OutsideDutyOperationConflict Conflict { get; init; }
}
