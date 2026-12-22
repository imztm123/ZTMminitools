namespace DeepDungeon.Fsd.Core;

public readonly record struct RoomObjectiveRetrySnapshot(bool HoardRequested, ObjectiveOutcomeKind HoardOutcome, bool IntelRequested, ObjectiveOutcomeKind IntelOutcome, bool ChestsRequested, ObjectiveOutcomeKind ChestsOutcome, int PreviousMandatoryFailureCount);
