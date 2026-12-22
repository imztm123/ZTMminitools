using System;
using DeepDungeon.Fsd.Dalamud.Runtime;

namespace NewFolder3;

internal sealed class CompositeRunTelemetryObserver : IRunTelemetryObserver
{
	private readonly IRunTelemetryObserver[] _observers;

	internal CompositeRunTelemetryObserver(params IRunTelemetryObserver[] observers)
	{
		_observers = observers ?? throw new ArgumentNullException("observers");
	}

	public void ObserveWaypointTerminal(in RunWaypointTerminalTelemetry observation)
	{
		IRunTelemetryObserver[] observers = _observers;
		for (int i = 0; i < observers.Length; i++)
		{
			observers[i].ObserveWaypointTerminal(in observation);
		}
	}

	public void ObserveFloorBoundary(in RunFloorBoundaryTelemetry observation)
	{
		IRunTelemetryObserver[] observers = _observers;
		for (int i = 0; i < observers.Length; i++)
		{
			observers[i].ObserveFloorBoundary(in observation);
		}
	}

	public void ObserveFloorTerminal(in RunFloorTerminalTelemetry observation)
	{
		IRunTelemetryObserver[] observers = _observers;
		for (int i = 0; i < observers.Length; i++)
		{
			observers[i].ObserveFloorTerminal(in observation);
		}
	}

	public void ObserveFloorState(RunFloorStateTelemetry observation)
	{
		IRunTelemetryObserver[] observers = _observers;
		for (int i = 0; i < observers.Length; i++)
		{
			observers[i].ObserveFloorState(observation);
		}
	}

	public void ObserveRunRecordingClosed(in RunRecordingClosedTelemetry observation)
	{
		IRunTelemetryObserver[] observers = _observers;
		for (int i = 0; i < observers.Length; i++)
		{
			observers[i].ObserveRunRecordingClosed(in observation);
		}
	}

	void IRunTelemetryObserver.ObserveWaypointTerminal(in RunWaypointTerminalTelemetry observation)
	{
		ObserveWaypointTerminal(in observation);
	}

	void IRunTelemetryObserver.ObserveFloorBoundary(in RunFloorBoundaryTelemetry observation)
	{
		ObserveFloorBoundary(in observation);
	}

	void IRunTelemetryObserver.ObserveFloorTerminal(in RunFloorTerminalTelemetry observation)
	{
		ObserveFloorTerminal(in observation);
	}

	void IRunTelemetryObserver.ObserveRunRecordingClosed(in RunRecordingClosedTelemetry observation)
	{
		ObserveRunRecordingClosed(in observation);
	}
}
