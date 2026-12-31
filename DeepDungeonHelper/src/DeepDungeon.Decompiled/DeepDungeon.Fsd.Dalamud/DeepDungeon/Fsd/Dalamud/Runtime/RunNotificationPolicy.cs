// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-23.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
#nullable enable
using DeepDungeon.Fsd.Runtime;

namespace DeepDungeon.Fsd.Dalamud.Runtime;

public enum RunNotificationKind
{
	None,
	ErrorStopped,
	AllLoopsCompleted,
	PlayerDeath
}

public readonly record struct FsdRunStopEvent(RunNotificationKind Kind, string Reason);

internal sealed class FsdPlayerDeathEdge
{
	private bool _confirmedAlive;

	internal void Reset()
	{
		_confirmedAlive = false;
	}

	internal bool Observe(bool isDead)
	{
		if (!isDead)
		{
			_confirmedAlive = true;
			return false;
		}
		if (!_confirmedAlive)
		{
			return false;
		}
		_confirmedAlive = false;
		return true;
	}
}

internal sealed class RunNotificationState
{
	internal long LastErrorSessionGeneration { get; set; } = -1L;

	internal long LastCompletedSessionGeneration { get; set; } = -1L;

	internal long LastDeathEventId { get; set; } = -1L;

	internal long LastDeathSessionGeneration { get; set; } = -1L;

	internal bool DeathSuppressesNextError { get; set; }
}

internal static class RunNotificationPolicy
{
	internal static bool ShouldNotify(FsdNotificationSettings settings, RunNotificationKind kind)
	{
		return kind switch
		{
			RunNotificationKind.ErrorStopped => settings.NotifyOnErrorStop,
			RunNotificationKind.AllLoopsCompleted => settings.NotifyOnAllLoopsCompleted,
			RunNotificationKind.PlayerDeath => settings.NotifyOnPlayerDeath,
			_ => false
		};
	}

	internal static RunNotificationKind ClassifyStop(string reason, string caller, bool statusIsError, bool lastStatusIsError, bool infinite, bool lastStopWasError)
	{
		if (caller is "Dispose" or "StopDeepDungeonFsd" or "StopFullSelfDelving" or "StartPilgrimsTraverseFsd")
		{
			return RunNotificationKind.None;
		}
		if (caller == "StartFsd" && reason == "requested")
		{
			return RunNotificationKind.None;
		}
		if (reason is "rotation-control-failure" or "duty-observation-incompatible" or "start-exception" or "update-exception")
		{
			return RunNotificationKind.ErrorStopped;
		}
		if ((reason == "terminal-reward-confirmed" || reason == "fsd-final-loop-complete") && lastStopWasError)
		{
			return RunNotificationKind.ErrorStopped;
		}
		if (statusIsError || lastStatusIsError)
		{
			return RunNotificationKind.ErrorStopped;
		}
		if (reason=="target-hoard-complete" && !lastStopWasError) return RunNotificationKind.AllLoopsCompleted;
        if (reason == "terminal-reward-confirmed" && !infinite && !lastStopWasError)
		{
			return RunNotificationKind.AllLoopsCompleted;
		}
		if (reason == "fsd-final-loop-complete" && !infinite && !lastStopWasError)
		{
			return RunNotificationKind.AllLoopsCompleted;
		}
		return RunNotificationKind.None;
	}

	internal static void ClearDeathSuppression(RunNotificationState state)
	{
		state.DeathSuppressesNextError = false;
	}

	internal static bool TryBeginDeath(RunNotificationState state, long sessionGeneration, long deathEventId)
	{
		if (state.LastDeathSessionGeneration == sessionGeneration && state.LastDeathEventId == deathEventId)
		{
			return false;
		}
		state.LastDeathSessionGeneration = sessionGeneration;
		state.LastDeathEventId = deathEventId;
		state.DeathSuppressesNextError = true;
		return true;
	}

	internal static bool TryBeginStop(RunNotificationState state, RunNotificationKind kind, long sessionGeneration)
	{
		if (kind == RunNotificationKind.ErrorStopped)
		{
			if (state.DeathSuppressesNextError && state.LastDeathSessionGeneration == sessionGeneration)
			{
				state.DeathSuppressesNextError = false;
				state.LastErrorSessionGeneration = sessionGeneration;
				return false;
			}
			if (state.LastErrorSessionGeneration == sessionGeneration)
			{
				return false;
			}
			state.LastErrorSessionGeneration = sessionGeneration;
			return true;
		}
		if (kind == RunNotificationKind.AllLoopsCompleted)
		{
			if (state.LastCompletedSessionGeneration == sessionGeneration)
			{
				return false;
			}
			state.LastCompletedSessionGeneration = sessionGeneration;
			return true;
		}
		return false;
	}
}
