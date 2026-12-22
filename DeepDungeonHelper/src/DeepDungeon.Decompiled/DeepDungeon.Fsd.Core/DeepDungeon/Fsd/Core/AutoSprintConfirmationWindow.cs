using System;

namespace DeepDungeon.Fsd.Core;

public sealed class AutoSprintConfirmationWindow
{
	public const double TimeoutSeconds = 3.0;

	public bool IsAwaiting { get; private set; }

	private double _submittedAtSeconds;

	private bool _paused;

	private double _pausedAtSeconds;

	public void ObserveSubmission(double nowSeconds)
	{
		IsAwaiting = true;
		_submittedAtSeconds = nowSeconds;
		_paused = false;
		_pausedAtSeconds = 0.0;
	}

	public bool Refresh(double nowSeconds, bool sprintStatusActive, out bool timedOut, bool paused = false)
	{
		timedOut = false;
		if (!IsAwaiting)
		{
			return false;
		}
		if (sprintStatusActive)
		{
			IsAwaiting = false;
			_paused = false;
			return false;
		}
		if (paused)
		{
			if (!_paused)
			{
				_paused = true;
				_pausedAtSeconds = nowSeconds;
			}
			return true;
		}
		if (_paused)
		{
			_submittedAtSeconds += nowSeconds - _pausedAtSeconds;
			_paused = false;
		}
		if (nowSeconds - _submittedAtSeconds < TimeoutSeconds)
		{
			return true;
		}
		IsAwaiting = false;
		timedOut = true;
		return false;
	}

	public void Reset()
	{
		IsAwaiting = false;
		_submittedAtSeconds = 0.0;
		_paused = false;
		_pausedAtSeconds = 0.0;
	}
}
