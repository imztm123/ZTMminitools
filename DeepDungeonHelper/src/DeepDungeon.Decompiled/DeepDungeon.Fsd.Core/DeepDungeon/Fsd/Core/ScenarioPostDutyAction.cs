namespace DeepDungeon.Fsd.Core;

public enum ScenarioPostDutyAction
{
	ContinueEntry,
	WaitForDutyExit,
	WaitForTransition,
	RunCleanup,
	CompleteBeforeEntryError
}
