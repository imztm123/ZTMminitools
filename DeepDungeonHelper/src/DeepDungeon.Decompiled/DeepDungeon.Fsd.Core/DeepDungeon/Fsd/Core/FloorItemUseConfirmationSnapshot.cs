namespace DeepDungeon.Fsd.Core;

public readonly record struct FloorItemUseConfirmationSnapshot(int CountBeforeDispatch, int CurrentCount, bool AuthoritativeConfirmationObserved, int AttemptNumber, int ElapsedMilliseconds);
