namespace DeepDungeon.Fsd.Core;

public readonly record struct ScenarioPostDutySnapshot
{
	public bool WasEverInDuty { get; init; }

	public bool IsInDuty { get; init; }

	public bool IsTransitioning { get; init; }

	public bool StatusIsError { get; init; }

	public bool DutyCompletionObserved { get; init; }

	public bool DutyFailureObserved { get; init; }
}
