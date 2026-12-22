using System;

namespace DeepDungeon.Fsd.Core;

public sealed class AutoSprintTiming
{
	public const double SafetyBufferSeconds = 0.5;

	public AutoSprintAttemptGate Attempts { get; } = new AutoSprintAttemptGate();

	public bool HasContext { get; private set; }

	public uint DungeonId { get; private set; }

	public byte Floor { get; private set; }

	public bool WasZoneBlocked { get; private set; }

	public bool WasActionBlocked { get; private set; }

	public bool SprintStatusWasActive { get; private set; }

	private double _lastUpdateAtSeconds = double.NegativeInfinity;

	private double _zoneUnblockedAtSeconds;

	private double _actionUnblockedAtSeconds;

	public bool BeginFrame(double nowSeconds, uint dungeonId, byte floor)
	{
		bool sameFloor = DungeonId == dungeonId && Floor == floor && DungeonId != 0u;
		if (!sameFloor)
		{
			DungeonId = dungeonId;
			Floor = floor;
			HasContext = true;
			Attempts.Reset();
			ResetTransientState(nowSeconds);
			return true;
		}
		if (!HasContext || nowSeconds - _lastUpdateAtSeconds > SafetyBufferSeconds)
		{
			HasContext = true;
			ResetTransientState(nowSeconds);
			return false;
		}
		_lastUpdateAtSeconds = nowSeconds;
		return false;
	}

	public void ResetContext(double nowSeconds)
	{
		HasContext = false;
		_lastUpdateAtSeconds = double.NegativeInfinity;
		WasZoneBlocked = false;
		WasActionBlocked = false;
		SprintStatusWasActive = false;
		_zoneUnblockedAtSeconds = nowSeconds;
		_actionUnblockedAtSeconds = nowSeconds;
	}

	public void ObserveBlocked(double nowSeconds, bool zoneBlocked, bool actionBlocked)
	{
		if (zoneBlocked)
		{
			WasZoneBlocked = true;
		}
		else if (WasZoneBlocked)
		{
			WasZoneBlocked = false;
			_zoneUnblockedAtSeconds = nowSeconds;
		}
		if (actionBlocked)
		{
			WasActionBlocked = true;
		}
		else if (WasActionBlocked)
		{
			WasActionBlocked = false;
			_actionUnblockedAtSeconds = nowSeconds;
		}
	}

	public bool ObserveSprintStatus(double nowSeconds, bool active)
	{
		bool newlyActive = active && !SprintStatusWasActive;
		SprintStatusWasActive = active;
		if (newlyActive)
		{
			Attempts.ObserveAcceptedSprint(nowSeconds);
		}
		return newlyActive;
	}

	public double ZoneUnblockedSeconds(double nowSeconds)
	{
		return Math.Max(0.0, nowSeconds - _zoneUnblockedAtSeconds);
	}

	public double ActionUnblockedSeconds(double nowSeconds)
	{
		return Math.Max(0.0, nowSeconds - _actionUnblockedAtSeconds);
	}

	private void ResetTransientState(double nowSeconds)
	{
		_lastUpdateAtSeconds = nowSeconds;
		WasZoneBlocked = false;
		WasActionBlocked = false;
		SprintStatusWasActive = false;
		_zoneUnblockedAtSeconds = nowSeconds;
		_actionUnblockedAtSeconds = nowSeconds;
	}
}
