using System;

namespace DeepDungeon.Fsd.Core;

public static class RoomObjectiveOutcomePlanner
{
	public const int MandatoryFailureLimit = 3;

	public const int RetryBackoffMilliseconds = 2000;

	public static RoomObjectiveOutcomeResult Decide(in RoomObjectiveOutcomeSnapshot snapshot)
	{
		return new RoomObjectiveOutcomeResult(DecideCategory(snapshot.Hoard, emptyIsResolved: false, allowSkipped: false), DecideCategory(snapshot.Chests, emptyIsResolved: true, allowSkipped: true), DecideCategory(snapshot.Intel, emptyIsResolved: false, allowSkipped: false));
	}

	public static RoomObjectiveOutcomeResult RequireAuthoritativeDirectHoard(in RoomObjectiveOutcomeResult outcome, bool intuitionDirect, bool authoritativeHoardResolved)
	{
		if (!intuitionDirect || authoritativeHoardResolved || outcome.Hoard != ObjectiveOutcomeKind.Succeeded)
		{
			return outcome;
		}
		return outcome with
		{
			Hoard = ObjectiveOutcomeKind.Deferred
		};
	}

	public static RoomObjectiveRetryDecision DecideRetry(in RoomObjectiveRetrySnapshot snapshot)
	{
		bool flag = (snapshot.HoardRequested && IsRetryableFailure(snapshot.HoardOutcome)) || (snapshot.IntelRequested && IsRetryableFailure(snapshot.IntelOutcome));
		bool flag2 = (snapshot.HoardRequested && snapshot.HoardOutcome == ObjectiveOutcomeKind.Preempted) || (snapshot.IntelRequested && snapshot.IntelOutcome == ObjectiveOutcomeKind.Preempted);
		int num = (flag ? (Math.Max(0, snapshot.PreviousMandatoryFailureCount) + 1) : (flag2 ? Math.Max(0, snapshot.PreviousMandatoryFailureCount) : 0));
		bool flag3 = flag && num >= 3;
		bool skipOptionalChests = snapshot.ChestsRequested && IsRetryableFailure(snapshot.ChestsOutcome);
		return new RoomObjectiveRetryDecision(num, flag && !flag3, flag3, skipOptionalChests);
	}

	private static ObjectiveOutcomeKind DecideCategory(in ObjectiveCategoryProgress progress, bool emptyIsResolved, bool allowSkipped)
	{
		if (!progress.Requested)
		{
			return ObjectiveOutcomeKind.NotRequested;
		}
		if (progress.AuthoritativelyResolved || (emptyIsResolved && progress.RequiredCount == 0 && !progress.Failed && !progress.Deferred && !progress.Preempted) || (progress.RequiredCount > 0 && progress.CompletedCount >= progress.RequiredCount && !progress.Failed && !progress.Deferred && !progress.Preempted))
		{
			return ObjectiveOutcomeKind.Succeeded;
		}
		if (allowSkipped && progress.RequiredCount > 0 && progress.CompletedCount + progress.SkippedCount >= progress.RequiredCount && !progress.Failed && !progress.Deferred && !progress.Preempted)
		{
			return ObjectiveOutcomeKind.Skipped;
		}
		if (progress.Failed)
		{
			return ObjectiveOutcomeKind.Failed;
		}
		if (progress.Deferred)
		{
			return ObjectiveOutcomeKind.Deferred;
		}
		if (progress.Preempted)
		{
			return ObjectiveOutcomeKind.Preempted;
		}
		if (progress.RequiredCount == 0)
		{
			return ObjectiveOutcomeKind.Deferred;
		}
		return ObjectiveOutcomeKind.Pending;
	}

	public static bool IsRetryableFailure(ObjectiveOutcomeKind outcome)
	{
		if ((uint)(outcome - 3) <= 3u)
		{
			return true;
		}
		return false;
	}
}
