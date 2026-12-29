using System;

namespace DeepDungeon.Fsd.Core;

public static class FloorItemUseConfirmationPolicy
{
	public const int ConfirmationWindowMilliseconds = 2000;

	public const int RetryDelayMilliseconds = 3000;

	public const int MaximumAttempts = 2;

	public static FloorItemUseConfirmationDecisionKind Decide(in FloorItemUseConfirmationSnapshot snapshot)
	{
		if ((snapshot.CurrentCount >= 0 && snapshot.CurrentCount < snapshot.CountBeforeDispatch) || snapshot.AuthoritativeConfirmationObserved)
		{
			return FloorItemUseConfirmationDecisionKind.Confirmed;
		}
		int num = Math.Max(0, snapshot.ElapsedMilliseconds);
		if (num < 2000)
		{
			return FloorItemUseConfirmationDecisionKind.PendingConfirmation;
		}
		if (snapshot.AttemptNumber >= 2)
		{
			return FloorItemUseConfirmationDecisionKind.Exhausted;
		}
		if (num >= 3000)
		{
			return FloorItemUseConfirmationDecisionKind.RetryReady;
		}
		return FloorItemUseConfirmationDecisionKind.WaitingToRetry;
	}
}
