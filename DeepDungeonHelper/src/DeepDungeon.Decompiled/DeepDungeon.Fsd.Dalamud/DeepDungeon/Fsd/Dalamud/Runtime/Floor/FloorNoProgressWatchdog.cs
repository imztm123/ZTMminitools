// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-23.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

internal enum FloorNoProgressAction
{
	None,
	Recalculate,
	Stop
}

internal readonly record struct FloorNoProgressConditions(
	bool FloorActive,
	bool ObjectiveNone,
	bool OperationAbsent,
	bool InCombat,
	bool PlayerAlive,
	bool Transitioning,
	bool WaitingForIntuition,
	bool Navigating,
	bool ActiveChestOperation,
	bool EvidenceValid,
	int RoomIndex,
	bool WaitingForUnlock = false,
	bool WaitingForLamp = false,
    bool Recovering = false)
{
	internal bool Eligible =>
		FloorActive
        && !Recovering
		&& ObjectiveNone
		&& OperationAbsent
		&& !InCombat
		&& PlayerAlive
		&& !Transitioning
		&& !WaitingForIntuition
		&& !Navigating
		&& !ActiveChestOperation
		&& EvidenceValid;
}

internal sealed class FloorNoProgressWatchdog
{
	internal const double RecalculateSeconds = 15.0;

	internal const double StopSeconds = 60.0;

	private DateTime _idleSinceUtc;

	private int _roomIndex = -1;

	private bool _waitingForUnlock;
	private bool _waitingForLamp;

	private bool _eligible;

	private bool _recalculated;

	private bool _stopped;

	internal double IdleSeconds(DateTime nowUtc)
	{
		return _eligible ? (nowUtc - _idleSinceUtc).TotalSeconds : 0.0;
	}

	internal FloorNoProgressAction Observe(in FloorNoProgressConditions conditions, DateTime nowUtc)
	{
		if (!conditions.Eligible)
		{
			Reset();
			_roomIndex = conditions.RoomIndex;
			return FloorNoProgressAction.None;
		}
		if (!_eligible || _roomIndex != conditions.RoomIndex || _waitingForUnlock != conditions.WaitingForUnlock || _waitingForLamp != conditions.WaitingForLamp)
		{
			_waitingForUnlock = conditions.WaitingForUnlock;
			_waitingForLamp = conditions.WaitingForLamp;
			_eligible = true;
			_idleSinceUtc = nowUtc;
			_roomIndex = conditions.RoomIndex;
			_recalculated = false;
			_stopped = false;
		}
		double elapsed = (nowUtc - _idleSinceUtc).TotalSeconds;
		if (elapsed >= (_waitingForUnlock ? 180.0 : StopSeconds) && !_stopped)
		{
			_stopped = true;
			return FloorNoProgressAction.Stop;
		}
		if (elapsed >= RecalculateSeconds && !_recalculated)
		{
			_recalculated = true;
			return FloorNoProgressAction.Recalculate;
		}
		return FloorNoProgressAction.None;
	}

	internal void Reset()
	{
		_idleSinceUtc = default(DateTime);
		_roomIndex = -1;
		_eligible = false;
		_recalculated = false;
		_stopped = false;
	}
}
