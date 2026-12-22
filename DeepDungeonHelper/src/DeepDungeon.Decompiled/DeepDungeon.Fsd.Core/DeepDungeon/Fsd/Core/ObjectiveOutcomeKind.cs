namespace DeepDungeon.Fsd.Core;

public enum ObjectiveOutcomeKind
{
	NotRequested,
	Pending,
	Succeeded,
	Failed,
	TimedOut,
	Invalidated,
	Deferred,
	Skipped,
	Preempted
}
