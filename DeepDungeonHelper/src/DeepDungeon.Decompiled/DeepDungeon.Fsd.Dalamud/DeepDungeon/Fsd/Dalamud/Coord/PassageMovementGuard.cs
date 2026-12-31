using System.Numerics;
using DeepDungeon.Fsd.Core;

namespace DeepDungeon.Fsd.Dalamud.Coord;

// Shared by travel to a map search point, to an observed lamp and re-entry.
// A few steps sideways or back and forth must not starve the deadline.
internal sealed class PassageMovementGuard
{
	private Vector3? _destination;
	private Vector3 _origin;
	private float _bestDistance;
	private float _bestPath;
	private float _stationary;
	private float _withoutProgress;

	internal int Replans { get; private set; }

	internal bool Stalled(in FloorFacts facts, INativeBoundary native, in OpAuthority authority,
		Vector3 destination, float radius)
	{
		if (!authority.Held || facts.InCombat || facts.PlayerDead || new NavigationRange(radius).HasArrived(facts.PlayerPosition, destination))
		{
			_destination = null;
			return false;
		}
		float distance = NavigationRange.Point.Distance(facts.PlayerPosition, destination);
		float path = native.RemainingDistance(destination, radius) ?? float.PositiveInfinity;
		if (!_destination.HasValue || NavigationRange.Point.Distance(_destination.Value, destination) > 0.5f)
		{
			_destination = destination;
			_origin = facts.PlayerPosition;
			_bestDistance = distance;
			_bestPath = path;
			_stationary = _withoutProgress = 0f;
			return false;
		}
		if (NavigationRange.Point.Distance(_origin, facts.PlayerPosition) > 0.5f)
		{
			_origin = facts.PlayerPosition;
			_stationary = 0f;
		}
		else _stationary += authority.HeldDt;

		if (distance < _bestDistance - 0.5f || path < _bestPath - 0.5f)
		{
			_withoutProgress = 0f;
			if (distance < _bestDistance) _bestDistance = distance;
			if (path < _bestPath) _bestPath = path;
		}
		else _withoutProgress += authority.HeldDt;
		return _stationary >= 8f || _withoutProgress >= 20f;
	}

	internal void Arrived()
	{
		// The next leg has its own destination and recovery budget.
		_destination = null;
		_stationary = _withoutProgress = 0f;
		Replans = 0;
	}

	internal bool RegisterFailure()
	{
		// The current sample already anchors the next interval. Keep its
		// destination so a retry cannot gain an extra uncounted tick.
		_stationary = _withoutProgress = 0f;
		_bestDistance = _bestPath = float.PositiveInfinity;
		return ++Replans >= 3;
	}
}
