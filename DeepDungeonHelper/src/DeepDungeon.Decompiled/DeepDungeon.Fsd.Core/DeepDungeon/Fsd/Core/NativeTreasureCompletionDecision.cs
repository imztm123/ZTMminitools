namespace DeepDungeon.Fsd.Core;

public readonly record struct NativeTreasureCompletionDecision(NativeTreasureCompletionStatus Status, bool Complete, bool RetryInteraction = false);
