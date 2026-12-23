// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-22.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;
using System.Numerics;
using DeepDungeon.Fsd.Dalamud.Utilities;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Entry;

internal enum OutsideApproachDecision
{
	UseVNav,
	WaitingForVNav,
	MovingDirect,
	Arrived,
	Stopped,
	Failed
}

internal interface IStraightLineMover : IDisposable
{
	bool MoveTo(Vector3 destination);
	void Refresh();
	void Stop();
}

internal sealed class DirectMovementStraightLineMover : IStraightLineMover
{
	private DirectMovementController? _controller;

	public bool MoveTo(Vector3 destination)
	{
		try
		{
			_controller ??= new DirectMovementController("outside approach");
			_controller.DesiredPosition = destination;
			_controller.Enabled = true;
			_controller.Refresh();
			bool available = _controller.ControlsAvailable;
			if (!available)
			{
				Stop();
			}
			return available;
		}
		catch
		{
			Stop();
			return false;
		}
	}

	public void Refresh()
	{
		_controller?.Refresh();
	}

	public void Stop()
	{
		_controller?.Release();
	}

	public void Dispose()
	{
		_controller?.Dispose();
		_controller = null;
	}
}

internal sealed class OutsideApproachController : IDisposable
{
	private const double NavGraceSeconds = 1.8;

	private const float MaxDirectDistance = 20f;

	private const double DirectTimeoutSeconds = 8.0;

	private const double StuckSeconds = 1.8;

	private const float StuckDistance = 0.25f;

	private readonly IStraightLineMover _mover;

	private bool _hasTarget;

	private Vector3 _targetPosition;

	private bool _navGraceStarted;

	private DateTime _navGraceStartedAtUtc;

	private bool _directActive;

	private DateTime _directStartedAtUtc;

	private DateTime _lastProgressAtUtc;

	private Vector3 _lastProgressPosition;

	private DateTime _nextAttemptAtUtc;

	internal OutsideApproachController(IStraightLineMover? mover = null)
	{
		_mover = mover ?? new DirectMovementStraightLineMover();
	}

	internal OutsideApproachDecision Update(
		Vector3 targetPosition,
		Vector3 playerPosition,
		float arrivalRange,
		bool inCombat,
		bool playerDead,
		bool transitioning,
		bool vnavReady,
		DateTime nowUtc,
		out string status)
	{
		status = string.Empty;
		if (!_hasTarget || Vector3.Distance(targetPosition, _targetPosition) > 0.05f)
		{
			Reset();
			_targetPosition = targetPosition;
			_hasTarget = true;
		}

		if (inCombat || playerDead || transitioning)
		{
			Reset();
			status = "接近已中止：战斗、死亡或过图状态。";
			return OutsideApproachDecision.Stopped;
		}

		if (arrivalRange >= 0f
			&& new DeepDungeon.Fsd.Core.NavigationRange(arrivalRange, DeepDungeon.Fsd.Core.NavigationDistanceMetric.Spatial)
				.HasArrived(playerPosition, targetPosition))
		{
			Reset();
			return OutsideApproachDecision.Arrived;
		}

		if (_directActive)
		{
			if ((nowUtc - _directStartedAtUtc).TotalSeconds >= DirectTimeoutSeconds)
			{
				StopDirect();
				_nextAttemptAtUtc = nowUtc.AddSeconds(1.5);
				status = "原生直线接近超时，已释放移动控制。";
				return OutsideApproachDecision.Failed;
			}

			float progressDistance = HorizontalDistance(playerPosition, _lastProgressPosition);
			if (progressDistance >= StuckDistance)
			{
				_lastProgressPosition = playerPosition;
				_lastProgressAtUtc = nowUtc;
			}
			else if ((nowUtc - _lastProgressAtUtc).TotalSeconds >= StuckSeconds)
			{
				StopDirect();
				_nextAttemptAtUtc = nowUtc.AddSeconds(1.5);
				status = "原生直线接近卡墙，已释放移动控制。";
				return OutsideApproachDecision.Failed;
			}

			_mover.Refresh();
			if (!_mover.MoveTo(targetPosition))
			{
				StopDirect();
				_nextAttemptAtUtc = nowUtc.AddSeconds(1.5);
				status = "原生直线移动控制不可用。";
				return OutsideApproachDecision.Failed;
			}
			status = "原生直线前往目标。";
			return OutsideApproachDecision.MovingDirect;
		}

		if (nowUtc < _nextAttemptAtUtc)
		{
			status = "等待下一次接近尝试。";
			return OutsideApproachDecision.WaitingForVNav;
		}

		if (vnavReady)
		{
			_navGraceStarted = false;
			return OutsideApproachDecision.UseVNav;
		}

		if (!_navGraceStarted)
		{
			_navGraceStarted = true;
			_navGraceStartedAtUtc = nowUtc;
		}

		if ((nowUtc - _navGraceStartedAtUtc).TotalSeconds < NavGraceSeconds)
		{
			status = "等待入口导航网格。";
			return OutsideApproachDecision.WaitingForVNav;
		}

		if (Vector3.Distance(playerPosition, targetPosition) > MaxDirectDistance)
		{
			status = "目标距离过远，等待入口导航网格。";
			return OutsideApproachDecision.WaitingForVNav;
		}

		if (!_mover.MoveTo(targetPosition))
		{
			_nextAttemptAtUtc = nowUtc.AddSeconds(1.0);
			status = "入口导航网格不可用，原生直线移动控制也不可用。";
			return OutsideApproachDecision.WaitingForVNav;
		}

		_directActive = true;
		_directStartedAtUtc = nowUtc;
		_lastProgressAtUtc = nowUtc;
		_lastProgressPosition = playerPosition;
		status = "原生直线前往目标。";
		return OutsideApproachDecision.MovingDirect;
	}

	internal void RefreshDirectMovement()
	{
		if (_directActive)
		{
			_mover.Refresh();
		}
	}

	internal bool RefreshDirectMovement(Vector3 targetPosition, Vector3 playerPosition, float arrivalRange)
	{
		if (!_directActive)
		{
			return false;
		}
		if (new DeepDungeon.Fsd.Core.NavigationRange(arrivalRange, DeepDungeon.Fsd.Core.NavigationDistanceMetric.Spatial)
			.HasArrived(playerPosition, targetPosition))
		{
			Reset();
			return true;
		}
		_mover.Refresh();
		return false;
	}

	internal void Reset()
	{
		StopDirect();
		_hasTarget = false;
		_targetPosition = default(Vector3);
		_navGraceStarted = false;
		_navGraceStartedAtUtc = default(DateTime);
		_nextAttemptAtUtc = default(DateTime);
	}

	private void StopDirect()
	{
		_directActive = false;
		_directStartedAtUtc = default(DateTime);
		_lastProgressAtUtc = default(DateTime);
		_lastProgressPosition = default(Vector3);
		_mover.Stop();
	}

	private static float HorizontalDistance(Vector3 left, Vector3 right)
	{
		float dx = left.X - right.X;
		float dz = left.Z - right.Z;
		return MathF.Sqrt(dx * dx + dz * dz);
	}

	public void Dispose()
	{
		Reset();
		_mover.Dispose();
	}
}
