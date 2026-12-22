namespace DeepDungeon.Fsd.Core;

public enum ObjectiveOutcomeApplyStatus
{
	Accepted,
	StaleFloorGeneration,
	UnknownObjective,
	StaleAttempt,
	DuplicateTerminalOutcome,
	ObjectiveNotPending,
	InvalidOutcome
}
