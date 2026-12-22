namespace DeepDungeon.Fsd.Core;

public readonly record struct SaveSlotSnapshot(int Index, bool Empty, int StartFloor, string Progress, string Identity = "", bool Enterable = true)
{
	public string? RowFingerprint { get; init; } = null;
}
