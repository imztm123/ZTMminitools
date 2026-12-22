namespace DeepDungeon.Fsd.Runtime;

public sealed record FsdStartRequest(int? StopAfterFloor = null, int? DiagnosticStartFloor = null, int? ResumeSlot = null, bool HoldOnFailure = false, FsdStartScenario? Scenario = null)
{
	public bool HoldAfterClear { get; init; }
}
