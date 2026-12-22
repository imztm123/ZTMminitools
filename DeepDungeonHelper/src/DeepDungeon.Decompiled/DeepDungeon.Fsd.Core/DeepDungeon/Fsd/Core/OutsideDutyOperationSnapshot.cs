namespace DeepDungeon.Fsd.Core;

public readonly record struct OutsideDutyOperationSnapshot
{
	public bool StartOrEnterActive { get; init; }

	public bool LeaveDutyActive { get; init; }

	public bool DeleteSaveActive { get; init; }
}
