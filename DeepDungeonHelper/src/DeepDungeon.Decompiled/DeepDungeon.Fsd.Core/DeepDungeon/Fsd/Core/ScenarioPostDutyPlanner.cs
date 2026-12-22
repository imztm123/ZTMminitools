namespace DeepDungeon.Fsd.Core;

public static class ScenarioPostDutyPlanner
{
	public static ScenarioPostDutyDecision Decide(in ScenarioPostDutySnapshot snapshot)
	{
		ScenarioRunOutcome outcome = ResolveOutcome(in snapshot);
		if (!snapshot.WasEverInDuty && snapshot.StatusIsError && !snapshot.IsInDuty)
		{
			return new ScenarioPostDutyDecision
			{
				Action = ScenarioPostDutyAction.CompleteBeforeEntryError,
				Outcome = outcome
			};
		}
		if (snapshot.IsInDuty)
		{
			return new ScenarioPostDutyDecision
			{
				Action = ScenarioPostDutyAction.WaitForDutyExit,
				Outcome = outcome
			};
		}
		if (!snapshot.WasEverInDuty)
		{
			return new ScenarioPostDutyDecision
			{
				Action = ScenarioPostDutyAction.ContinueEntry,
				Outcome = outcome
			};
		}
		if (snapshot.IsTransitioning)
		{
			return new ScenarioPostDutyDecision
			{
				Action = ScenarioPostDutyAction.WaitForTransition,
				Outcome = outcome
			};
		}
		return new ScenarioPostDutyDecision
		{
			Action = ScenarioPostDutyAction.RunCleanup,
			Outcome = outcome
		};
	}

	private static ScenarioRunOutcome ResolveOutcome(in ScenarioPostDutySnapshot snapshot)
	{
		if (snapshot.DutyFailureObserved)
		{
			return ScenarioRunOutcome.Failed;
		}
		if (!snapshot.DutyCompletionObserved)
		{
			return ScenarioRunOutcome.Incomplete;
		}
		return ScenarioRunOutcome.Completed;
	}
}
