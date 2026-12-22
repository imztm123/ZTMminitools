namespace DeepDungeon.Fsd.Core;

public readonly record struct RoomObjectiveOutcomeResult(ObjectiveOutcomeKind Hoard, ObjectiveOutcomeKind Chests, ObjectiveOutcomeKind Intel)
{
	public bool MarkHoardSearched => Hoard == ObjectiveOutcomeKind.Succeeded;

	public bool MarkChestsSearched
	{
		get
		{
			ObjectiveOutcomeKind chests = Chests;
			return chests == ObjectiveOutcomeKind.Succeeded || chests == ObjectiveOutcomeKind.Skipped;
		}
	}

	public bool MarkIntelVisited => Intel == ObjectiveOutcomeKind.Succeeded;
}
