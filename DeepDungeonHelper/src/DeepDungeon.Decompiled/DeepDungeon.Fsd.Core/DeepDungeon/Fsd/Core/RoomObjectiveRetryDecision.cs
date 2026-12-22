namespace DeepDungeon.Fsd.Core;

public readonly record struct RoomObjectiveRetryDecision(int MandatoryFailureCount, bool RetryMandatory, bool BlockMandatory, bool SkipOptionalChests);
