namespace DeepDungeon.Fsd.Core;

public readonly record struct ScenarioPostDutyDecision
{
	public ScenarioPostDutyAction Action { get; init; }

	public ScenarioRunOutcome Outcome { get; init; }
}
