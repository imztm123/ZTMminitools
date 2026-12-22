using System;
using System.Numerics;
using DeepDungeon.Fsd.Core;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Coord;

internal sealed class NavigateOp : FloorOperation
{
	private Vector3 _destination;

	private readonly Func<Vector3?> _repositionAnchor;

	private DateTime _repositionUntilUtc = DateTime.MinValue;

	private static readonly TimeSpan RepositionWindow = TimeSpan.FromSeconds(6L);

	private static readonly NavigationRange RepositionRange = new NavigationRange(2.5f);

	private DateTime _lastFailAt = DateTime.MinValue;

	private float _bestRemaining = float.PositiveInfinity;

	private float _heldSec;

	private static readonly TimeSpan FailCooldown = TimeSpan.FromSeconds(1L);

	private const float NavDeadlineSec = 30f;

	internal float ArrivalRadius { get; private set; }

	internal Vector3 Destination => _destination;

	internal NavigationPath? PreparedPath { get; set; }

	internal NavigateOp(Vector3 destination, int priority = 10, int maxAttempts = 6, float arrivalRadius = 0.1f, Func<Vector3?>? repositionAnchor = null)
		: base(FloorObjectiveKind.None, priority, maxAttempts)
	{
		_destination = destination;
		ArrivalRadius = arrivalRadius;
		_repositionAnchor = repositionAnchor ?? ((Func<Vector3?>)(() => (Vector3?)null));
	}

	internal void Retarget(Vector3 destination, float arrivalRadius)
	{
		if (!(_destination == destination) || ArrivalRadius != arrivalRadius)
		{
			_destination = destination;
			ArrivalRadius = arrivalRadius;
			PreparedPath = null;
			_bestRemaining = float.PositiveInfinity;
			_heldSec = 0f;
			Failure = null;
			Attempts = 0;
			_repositionUntilUtc = DateTime.MinValue;
			Claim = MoveClaim.None;
		}
	}

	internal override OpStatus Tick(in FloorFacts facts, INativeBoundary native, DateTime now, in OpAuthority authority)
	{
		Vector3 playerPosition = facts.PlayerPosition;
		if (new NavigationRange(ArrivalRadius).HasArrived(playerPosition, _destination))
		{
			Claim = MoveClaim.None;
			return OpStatus.Succeeded;
		}
		if (Failure.HasValue)
		{
			return OpStatus.Failed;
		}
		if (_repositionUntilUtc > now)
		{
			Vector3? vector = _repositionAnchor();
			if (vector.HasValue)
			{
				Vector3 valueOrDefault = vector.GetValueOrDefault();
				if (!RepositionRange.HasArrived(playerPosition, valueOrDefault))
				{
					Claim = MoveClaim.To(Priority, valueOrDefault, RepositionRange.Radius);
					return OpStatus.Running;
				}
			}
			_repositionUntilUtc = DateTime.MinValue;
		}
		if (authority.HeldDt > 0f)
		{
			float? num = native.RemainingDistance(_destination, ArrivalRadius);
			if (num.HasValue)
			{
				float valueOrDefault2 = num.GetValueOrDefault();
				if (valueOrDefault2 < _bestRemaining - 0.1f)
				{
					_bestRemaining = valueOrDefault2;
					_heldSec = 0f;
					goto IL_0116;
				}
			}
			_heldSec += authority.HeldDt;
		}
		goto IL_0116;
		IL_0116:
		if (_heldSec >= 30f)
		{
			_heldSec = 0f;
			NotifyNavFailed(now);
			if (Failure.HasValue)
			{
				return OpStatus.Failed;
			}
		}
		Claim = MoveClaim.To(Priority, _destination, ArrivalRadius, PreparedPath);
		return OpStatus.Running;
	}

	internal override void OnNavFailed(DateTime now)
	{
		NotifyNavFailed(now);
	}

	private void NotifyNavFailed(DateTime now)
	{
		if (!(now - _lastFailAt < FailCooldown))
		{
			_lastFailAt = now;
			int attempts = Attempts + 1;
			Attempts = attempts;
			if (Attempts >= MaxAttempts)
			{
				Failure = FailureKind.Unreachable;
				Claim = MoveClaim.None;
			}
			else
			{
				_repositionUntilUtc = now + RepositionWindow;
			}
		}
	}
}
