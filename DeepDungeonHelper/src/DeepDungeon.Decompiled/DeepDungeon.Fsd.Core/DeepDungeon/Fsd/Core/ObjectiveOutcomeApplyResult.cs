namespace DeepDungeon.Fsd.Core;

public readonly record struct ObjectiveOutcomeApplyResult(ObjectiveOutcomeApplyStatus Status, ObjectiveRecord Objective, bool RetryableFailure, int FailureCount);
