namespace DeepDungeon.Fsd.Core;

public enum FloorItemUseConfirmationDecisionKind
{
	PendingConfirmation,
	Confirmed,
	WaitingToRetry,
	RetryReady,
	Exhausted
}
