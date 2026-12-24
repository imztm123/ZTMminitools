// Deep Dungeon Helper modification notice:
// Monotonic forward-progress watchdog for coordinated navigation.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
#nullable enable
using System;
using System.Numerics;

namespace DeepDungeon.Fsd.Core;

public enum NavigationMovementWatchdogAction
{
	None,
	Recover,
	Fail
}

public readonly record struct NavigationMovementWatchdogDecision(NavigationMovementWatchdogAction Action, double ActiveStalledSeconds, float BestRemaining, int RecoveryAttempts);

/// <summary>
/// Tracks net progress toward the commanded destination only while a normal Move is actively
/// driving. Side-to-side jitter and endpoint rebound do not reset the timer. A net improvement
/// of at least MinProgress is required to start a new progress window.
/// </summary>
public sealed class NavigationMovementWatchdog
{
	public const double StallSeconds = 3.0;
	public const float MinProgress = 0.5f;
	public const int MaxRecoveries = 2;
	private const float TargetEpsilonSquared = 0.0025f;

	private Vector2? _progressTarget;

	private Vector2? _budgetGoal;

	private Vector2? _lastPosition;
	private float _bestRemaining = float.PositiveInfinity;
	private float _milestoneRemaining = float.PositiveInfinity;
	private DateTime? _activeSinceUtc;
	private int _recoveries;
	private NavigationMovementWatchdogAction _latchedFailure;

	public int RecoveryAttempts => _recoveries;

	public float BestRemaining => _bestRemaining;

	public bool FailureLatched => _latchedFailure == NavigationMovementWatchdogAction.Fail;

	/// <summary>
	/// Progress and the 3s stall window are tracked toward <paramref name="progressTarget"/>
	/// (the current commanded waypoint). Recovery budget and failure latch belong to the outer
	/// <paramref name="budgetGoal"/> (the final destination); changing only the intermediate
	/// waypoint resets the progress window without clearing the recovery budget.
	/// </summary>
	public NavigationMovementWatchdogDecision Observe(DateTime nowUtc, bool activeDriving, Vector2 position, Vector2 progressTarget, Vector2? budgetGoal = null)
	{
		if (!activeDriving)
		{
			ResetProgress();
			return new NavigationMovementWatchdogDecision(NavigationMovementWatchdogAction.None, 0.0, float.PositiveInfinity, _recoveries);
		}
		Vector2 effectiveBudgetGoal = budgetGoal ?? progressTarget;
		if (!float.IsFinite(position.X) || !float.IsFinite(position.Y) || !float.IsFinite(progressTarget.X) || !float.IsFinite(progressTarget.Y) || !float.IsFinite(effectiveBudgetGoal.X) || !float.IsFinite(effectiveBudgetGoal.Y))
		{
			ResetProgress();
			return new NavigationMovementWatchdogDecision(NavigationMovementWatchdogAction.None, 0.0, float.PositiveInfinity, _recoveries);
		}
		if (!_budgetGoal.HasValue || Vector2.DistanceSquared(_budgetGoal.Value, effectiveBudgetGoal) > TargetEpsilonSquared)
		{
			_budgetGoal = effectiveBudgetGoal;
			_recoveries = 0;
			_latchedFailure = NavigationMovementWatchdogAction.None;
			_progressTarget = null;
			ResetProgress();
		}
		if (!_progressTarget.HasValue || Vector2.DistanceSquared(_progressTarget.Value, progressTarget) > TargetEpsilonSquared)
		{
			_progressTarget = progressTarget;
			ResetProgress();
		}
		if (_latchedFailure == NavigationMovementWatchdogAction.Fail)
		{
			return new NavigationMovementWatchdogDecision(NavigationMovementWatchdogAction.Fail, 0.0, _bestRemaining, _recoveries);
		}
		float remaining = Vector2.Distance(position, progressTarget);
		if (!_activeSinceUtc.HasValue)
		{
			_activeSinceUtc = nowUtc;
			_bestRemaining = remaining;
			_milestoneRemaining = remaining;
			_lastPosition = position;
			return new NavigationMovementWatchdogDecision(NavigationMovementWatchdogAction.None, 0.0, _bestRemaining, _recoveries);
		}
		if (remaining < _bestRemaining)
		{
			_bestRemaining = remaining;
		}
		if (_milestoneRemaining - _bestRemaining >= MinProgress)
		{
			_milestoneRemaining = _bestRemaining;
			_activeSinceUtc = nowUtc;
		}
		_lastPosition = position;
		double stalled = Math.Max(0.0, (nowUtc - _activeSinceUtc.Value).TotalSeconds);
		if (stalled < StallSeconds)
		{
			return new NavigationMovementWatchdogDecision(NavigationMovementWatchdogAction.None, stalled, _bestRemaining, _recoveries);
		}
		if (_recoveries < MaxRecoveries)
		{
			_recoveries++;
			_activeSinceUtc = nowUtc;
			_bestRemaining = remaining;
			_milestoneRemaining = remaining;
			return new NavigationMovementWatchdogDecision(NavigationMovementWatchdogAction.Recover, 0.0, _bestRemaining, _recoveries);
		}
		_latchedFailure = NavigationMovementWatchdogAction.Fail;
		return new NavigationMovementWatchdogDecision(NavigationMovementWatchdogAction.Fail, stalled, _bestRemaining, _recoveries);
	}

	public void ResetProgress()
	{
		_activeSinceUtc = null;
		_lastPosition = null;
		_bestRemaining = float.PositiveInfinity;
		_milestoneRemaining = float.PositiveInfinity;
	}

	public void Reset()
	{
		ResetProgress();
		_progressTarget = null;
		_budgetGoal = null;
		_recoveries = 0;
		_latchedFailure = NavigationMovementWatchdogAction.None;
	}
}
