namespace DeepDungeon.Fsd.Core;

public readonly record struct FarmingAttemptResult(int EntryFloor, bool DutyCompleted, bool DutyFailed, bool HarvestCompleted, bool Aborted)
{
    public bool InactivityExpelled { get; init; }
}
