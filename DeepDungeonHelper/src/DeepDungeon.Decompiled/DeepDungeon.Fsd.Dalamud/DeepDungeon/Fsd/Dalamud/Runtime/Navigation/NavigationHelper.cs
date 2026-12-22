using System;
using System.Numerics;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.moveHelper;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Navigation;

public sealed class NavigationHelper
{
	private readonly INavigator _navigator;

	private readonly Func<bool> _isPathRunning;

	private readonly Func<bool> _isPathfindInProgress;

	private readonly Func<DateTime> _clock;

	private readonly Action<string> _logInfo;

	private readonly Action<string> _logWarning;

	private DateTime _nextNavCheck = DateTime.MinValue;

	private Vector3 _targetDest = Vector3.Zero;

	private bool _hasTarget;

	private Vector3 _lastPos;

	private DateTime _lastMoveCheckAt = DateTime.MinValue;

	private int _stuckCount;

	private int _navigationIssueCount;

	private bool _initialDispatchIssued;

	private DateTime _pathfindPendingSince = DateTime.MinValue;

	private const double PathfindPendingTimeoutSeconds = 12.0;

	public bool HasActiveTarget => _hasTarget;

	public int StuckRetryCount => _stuckCount;

	public int NavigationIssueCount => _navigationIssueCount;

	public NavigationHelper(INavigator navigator, Func<bool>? isPathRunning = null, Func<DateTime>? clock = null, Action<string>? logInfo = null, Action<string>? logWarning = null, Func<bool>? isPathfindInProgress = null)
	{
		_navigator = navigator ?? throw new ArgumentNullException("navigator");
		_isPathRunning = isPathRunning ?? new Func<bool>(VNav.Path.IsRunning);
		_isPathfindInProgress = isPathfindInProgress ?? new Func<bool>(VNav.SimpleMove.PathfindInProgress);
		_clock = clock ?? ((Func<DateTime>)(() => DateTime.Now));
		_logInfo = logInfo ?? ((Action<string>)((string message) =>
		{
			Service.Log.Info(message);
		}));
		_logWarning = logWarning ?? ((Action<string>)((string message) =>
		{
			Service.Log.Warning(message);
		}));
	}

	public void BeginIssueTrackingScope()
	{
		_navigationIssueCount = 0;
		_initialDispatchIssued = false;
	}

	public NavigationState Navigate(Vector3 dest, Vector3 playerPos, float arrivalRadius = 0.1f, double retryIntervalSeconds = 1.0)
	{
		return Navigate(dest, playerPos, new NavigationRange(arrivalRadius), retryIntervalSeconds);
	}

	public NavigationState Navigate(Vector3 dest, Vector3 playerPos, NavigationRange range, double retryIntervalSeconds = 1.0)
	{
		DateTime dateTime = _clock();
		if (retryIntervalSeconds < 0.1)
		{
			retryIntervalSeconds = 0.1;
		}
		if (range.HasArrived(playerPos, dest))
		{
			if (_hasTarget)
			{
				try
				{
					_navigator.CancelAll();
				}
				catch
				{
				}
			}
			Reset();
			return NavigationState.Arrived;
		}
		if (!_hasTarget || !NavigationRange.Point.Contains(_targetDest, dest))
		{
			_targetDest = dest;
			_hasTarget = true;
			_nextNavCheck = DateTime.MinValue;
			_lastPos = playerPos;
			_lastMoveCheckAt = dateTime;
			_stuckCount = 0;
		}
		if (dateTime >= _nextNavCheck)
		{
			_nextNavCheck = dateTime.AddSeconds(retryIntervalSeconds);
			bool flag = _isPathRunning();
			bool flag2 = _isPathfindInProgress();
			if (flag2 && !flag)
			{
				if (_pathfindPendingSince == DateTime.MinValue)
				{
					_pathfindPendingSince = dateTime;
				}
				else if ((dateTime - _pathfindPendingSince).TotalSeconds > 12.0)
				{
					_logWarning($"[NavigationHelper] Pathfind pending >{12.0:F0}s; cancelling dead request");
					try
					{
						_navigator.CancelAll();
					}
					catch
					{
					}
					_pathfindPendingSince = DateTime.MinValue;
					flag2 = false;
				}
			}
			else
			{
				_pathfindPendingSince = DateTime.MinValue;
			}
			if (!flag && !flag2)
			{
				if (_initialDispatchIssued)
				{
					_navigationIssueCount++;
				}
				_initialDispatchIssued = true;
				if (!_navigator.PathfindAndMoveTo(dest, alignCamera: false))
				{
					return NavigationState.Failed;
				}
			}
		}
		float num = playerPos.X - _lastPos.X;
		float num2 = playerPos.Z - _lastPos.Z;
		if (num * num + num2 * num2 > 0.25f)
		{
			_lastPos = playerPos;
			_lastMoveCheckAt = dateTime;
			_stuckCount = 0;
			return NavigationState.Moving;
		}
		if ((dateTime - _lastMoveCheckAt).TotalSeconds >= 3.0)
		{
			_stuckCount++;
			if (_stuckCount >= 3)
			{
				_logWarning($"[NavigationHelper] Stuck 3 times, giving up on destination ({dest.X:F1}, {dest.Y:F1}, {dest.Z:F1})");
				Reset();
				return NavigationState.StuckGiveUp;
			}
			_navigationIssueCount++;
			_logInfo($"[NavigationHelper] Stuck detected (attempt {_stuckCount}/3), repathing to ({dest.X:F1}, {dest.Y:F1}, {dest.Z:F1})");
			_navigator.RepathTo(dest, alignCamera: false);
			_lastPos = playerPos;
			_lastMoveCheckAt = dateTime;
			_nextNavCheck = DateTime.MinValue;
			return NavigationState.StuckRepathing;
		}
		return NavigationState.Moving;
	}

	public void Reset()
	{
		_hasTarget = false;
		_nextNavCheck = DateTime.MinValue;
		_stuckCount = 0;
		_lastMoveCheckAt = DateTime.MinValue;
		_pathfindPendingSince = DateTime.MinValue;
	}

	public void Cancel()
	{
		try
		{
			_navigator.CancelAll();
		}
		catch
		{
		}
		Reset();
	}
}
