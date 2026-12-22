using System;

namespace DeepDungeon.Fsd.Core;

public sealed class AutoSprintAttemptGate
{
	public const double AttemptIntervalSeconds = 1.2;

	public const double FailureBackoffSeconds = 2.0;

	private double _nextAllowedAtSeconds = double.NegativeInfinity;

	public bool TryBeginAttempt(double nowSeconds)
	{
		if (nowSeconds < _nextAllowedAtSeconds)
		{
			return false;
		}
		_nextAllowedAtSeconds = nowSeconds + AttemptIntervalSeconds;
		return true;
	}

	public void RecordFailure(double nowSeconds)
	{
		double nextAllowed = nowSeconds + FailureBackoffSeconds;
		if (nextAllowed > _nextAllowedAtSeconds)
		{
			_nextAllowedAtSeconds = nextAllowed;
		}
	}

	public void ObserveAcceptedSprint(double nowSeconds)
	{
		Defer(nowSeconds, AttemptIntervalSeconds);
	}

	public void Defer(double nowSeconds, double seconds)
	{
		double nextAllowed = nowSeconds + Math.Max(0.0, seconds);
		if (nextAllowed > _nextAllowedAtSeconds)
		{
			_nextAllowedAtSeconds = nextAllowed;
		}
	}

	public void Reset()
	{
		_nextAllowedAtSeconds = double.NegativeInfinity;
	}
}
