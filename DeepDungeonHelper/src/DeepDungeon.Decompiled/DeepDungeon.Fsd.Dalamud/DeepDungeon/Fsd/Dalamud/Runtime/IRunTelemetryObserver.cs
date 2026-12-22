namespace DeepDungeon.Fsd.Dalamud.Runtime;

public interface IRunTelemetryObserver
{
	void ObserveWaypointTerminal(in RunWaypointTerminalTelemetry observation);

	void ObserveFloorBoundary(in RunFloorBoundaryTelemetry observation);

	void ObserveFloorTerminal(in RunFloorTerminalTelemetry observation);

	void ObserveFloorState(RunFloorStateTelemetry observation);

	void ObserveRunRecordingClosed(in RunRecordingClosedTelemetry observation);
}
