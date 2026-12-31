namespace DeepDungeon.Fsd.Core;

public readonly record struct SaveSlotSnapshot(int Index, bool Empty, int StartFloor, string Progress, string Identity = "", bool Enterable = true)
{
	// Separate reset-list evidence. Never grants entry, slot ownership or a reset by itself.
    public bool CompletedSelectable { get; init; }
    public string? RowFingerprint { get; init; } = null;
}
