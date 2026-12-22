namespace DeepDungeon.Fsd.Core;

public readonly record struct ObjectiveRestartResult(ObjectiveRestartStatus Status, ObjectiveRecord Objective, int FailureCount);
