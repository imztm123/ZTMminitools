// Deep Dungeon Helper modification notice:
// Temporary collision-point blocked grid wrapper for editable navigation requests.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
#nullable enable
using System;
using System.Numerics;
using DeepDungeon.Fsd.Core;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Coord;

/// <summary>
/// A stable-topology view of an inner navigation grid with a short-lived local collision
/// obstacle subtracted. The wrapper's Topology is itself and is only replaced by the surface
/// when the underlying map or obstacle version changes.
/// </summary>
internal sealed class TemporaryBlockedNavigationGrid : INavigationGrid
{
	private readonly INavigationGrid _inner;
	private readonly TemporaryCollisionObstacleTracker _obstacles;
	private readonly Func<DateTime> _clock;

	internal INavigationGrid InnerGrid => _inner;

	internal long Version { get; }

	public INavigationGrid Topology => this;

	public int Width => _inner.Width;

	public int Height => _inner.Height;

	internal TemporaryBlockedNavigationGrid(INavigationGrid inner, TemporaryCollisionObstacleTracker obstacles, long version, Func<DateTime> clock)
	{
		_inner = inner;
		_obstacles = obstacles;
		Version = version;
		_clock = clock;
	}

	public (int x, int y) WorldToGrid(Vector3 point)
	{
		return _inner.WorldToGrid(point);
	}

	public Vector3 GridToWorld(int x, int y)
	{
		return _inner.GridToWorld(x, y);
	}

	public bool IsFree(int x, int y)
	{
		return _inner.IsFree(x, y) && !IsBlockedWorld(_inner.GridToWorld(x, y));
	}

	public bool CanStand(Vector3 position)
	{
		return _inner.CanStand(position) && !IsBlockedWorld(position);
	}

	public bool CanTraverse(Vector3 from, Vector3 to)
	{
		if (!_inner.CanTraverse(from, to))
		{
			return false;
		}
		Vector2 start = new Vector2(from.X, from.Z);
		Vector2 end = new Vector2(to.X, to.Z);
		float distance = Vector2.Distance(start, end);
		if (distance <= 1e-4f)
		{
			return !IsBlockedWorld(to);
		}
		// GridAStar/string-pulling may test long straight segments, so check the whole segment
		// against the small temporary obstacle rather than only the endpoints.
		int steps = Math.Max(1, (int)MathF.Ceiling(distance / 0.1f));
		for (int i = 0; i <= steps; i++)
		{
			Vector3 point = Vector3.Lerp(from, to, (float)i / steps);
			if (IsBlockedWorld(point))
			{
				return false;
			}
		}
		return true;
	}

	private bool IsBlockedWorld(Vector3 point)
	{
		return _obstacles.IsBlocked(new Vector2(point.X, point.Z), _clock());
	}
}
