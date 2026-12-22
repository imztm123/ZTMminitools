namespace DeepDungeon.Fsd.Core;

public readonly record struct ObjectiveRecord(ObjectiveIdentity Identity, FloorObjectiveKind Kind, bool Required, ObjectiveOutcomeKind Outcome, int FailureCount)
{
	public bool IsResolved
	{
		get
		{
			ObjectiveOutcomeKind outcome = Outcome;
			return outcome == ObjectiveOutcomeKind.Succeeded || outcome == ObjectiveOutcomeKind.Skipped;
		}
	}

	public bool IsUnresolved
	{
		get
		{
			ObjectiveOutcomeKind outcome = Outcome;
			return outcome == ObjectiveOutcomeKind.Pending || outcome == ObjectiveOutcomeKind.Preempted;
		}
	}
}
