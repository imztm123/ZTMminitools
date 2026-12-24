// Deep Dungeon Helper modification notice:
// Navigation bridge-layer and continuation safety policies for the FSD coordinate runtime.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
#nullable enable
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;

namespace DeepDungeon.Fsd.Core;

public readonly record struct NavigationCliffCheck(bool Allowed, int StepIndex, float FromY, float ToY, bool EndpointMismatch, string Reason)
{
	public static NavigationCliffCheck Ok => new(true, -1, 0f, 0f, false, "continuous");
}

public delegate float? NavigationGroundHeightProjector(Vector3 seed, float referenceY);

/// <summary>
/// Pure policies shared by coordinated 2D navigation and its unit tests. The 2D navigation grid
/// intentionally does not carry a height layer, so region paths are checked against real ground
/// heights sampled from the player's current position.
/// </summary>
public static class NavigationBridgeSafety
{
	public const float MaxStepHeightDelta = 1.5f;
	public const float CorrectionMaxHeightDelta = 1.0f;
	public const float ContinuationDeviationLimit = 0.6f;
	public const float ContinuationMaxLayerDelta = 1.5f;
	public const float AbruptDisplacementLimit = 1.0f;
	public const float PathSampleSpacing = 0.5f;
	public const string BlockedApproachFailureReason = "no-progress:blocked-approach";

	public static bool ShouldFailBlockedApproach(int recoveryAttempts, int consecutiveSkips, double elapsedSeconds)
	{
		return recoveryAttempts >= NavigationMovementWatchdog.MaxRecoveries
			|| consecutiveSkips >= 6
			|| elapsedSeconds >= 1.0;
	}

	/// <summary>
	/// A background attack-approach route has no Region and is not layer-validated. Once the
	/// matching attack region has a found ground path, hold the background route instead of
	/// adopting it; the normal region path must pass ValidateRegionRouteLayer first.
	/// </summary>
	public static bool ShouldHoldBackgroundApproachForRegion(ulong approachTargetId, ulong? activeRegionTargetId, bool activeRegionHasPath)
	{
		return approachTargetId != 0L && activeRegionTargetId.HasValue && activeRegionTargetId.Value == approachTargetId && activeRegionHasPath;
	}

	/// <summary>
	/// Only a confirmed height cliff or invalid path data may reject a region route. A missing
	/// ground projection is inconclusive evidence: the 2D route may run over a collision seam or
	/// narrow terrain window, so it must not discard an otherwise valid prepared route.
	/// </summary>
	public static bool ShouldRejectRegionRoute(NavigationCliffCheck check)
	{
		if (check.Allowed)
		{
			return false;
		}
		return check.Reason switch
		{
			"step-height-cliff" or "endpoint-layer-mismatch" or "non-finite-waypoint" or "non-finite-height" => true,
			_ => false
		};
	}

	public static bool StepHeightAllowed(float fromY, float toY, float maxStepHeightDelta = MaxStepHeightDelta)
	{
		return float.IsFinite(fromY) && float.IsFinite(toY) && maxStepHeightDelta > 0f && MathF.Abs(toY - fromY) <= maxStepHeightDelta;
	}

	public static NavigationCliffCheck CheckHeightContinuity(IReadOnlyList<float>? heights, float maxStepHeightDelta = MaxStepHeightDelta, float? intendedEndY = null, float endTolerance = MaxStepHeightDelta)
	{
		if (heights == null || heights.Count == 0)
		{
			return new NavigationCliffCheck(false, 0, float.NaN, float.NaN, false, "no-height-samples");
		}
		if (!float.IsFinite(heights[0]))
		{
			return new NavigationCliffCheck(false, 0, float.NaN, heights[0], false, "non-finite-height");
		}
		for (int i = 1; i < heights.Count; i++)
		{
			float fromY = heights[i - 1];
			float toY = heights[i];
			if (!float.IsFinite(toY))
			{
				return new NavigationCliffCheck(false, i, fromY, toY, false, "non-finite-height");
			}
			if (!StepHeightAllowed(fromY, toY, maxStepHeightDelta))
			{
				return new NavigationCliffCheck(false, i, fromY, toY, false, "step-height-cliff");
			}
		}
		float lastY = heights[heights.Count - 1];
		if (intendedEndY.HasValue && (!float.IsFinite(intendedEndY.Value) || MathF.Abs(lastY - intendedEndY.Value) > endTolerance))
		{
			return new NavigationCliffCheck(false, heights.Count - 1, lastY, intendedEndY.Value, true, "endpoint-layer-mismatch");
		}
		return NavigationCliffCheck.Ok;
	}

	/// <summary>
	/// Walks a 2D path from the player's current position and samples ground height at
	/// at most <paramref name="sampleSpacing"/> intervals. Each sample is projected relative to
	/// the previously sampled ground height, so a continuous ramp may exceed the total delta
	/// while every adjacent step stays within the allowed step height.
	/// </summary>
	public static NavigationCliffCheck CheckPath(Vector3 playerPosition, IReadOnlyList<Vector2>? waypoints, NavigationGroundHeightProjector? groundProjector, float sampleSpacing = PathSampleSpacing, float maxStepHeightDelta = MaxStepHeightDelta, float? intendedEndY = null, float? endTolerance = null)
	{
		if (waypoints == null || waypoints.Count == 0)
		{
			return new NavigationCliffCheck(false, 0, playerPosition.Y, playerPosition.Y, false, "no-waypoints");
		}
		if (groundProjector == null || !float.IsFinite(playerPosition.Y) || !float.IsFinite(playerPosition.X) || !float.IsFinite(playerPosition.Z))
		{
			return new NavigationCliffCheck(false, 0, playerPosition.Y, float.NaN, false, "projection-unavailable");
		}
		if (!float.IsFinite(sampleSpacing) || sampleSpacing <= 0f)
		{
			sampleSpacing = PathSampleSpacing;
		}
		List<float> heights = new List<float> { playerPosition.Y };
		Vector3 previous = playerPosition;
		int sampleIndex = 0;
		int consecutiveMissing = 0;
		int attemptedSamples = 0;
		int validSamples = 0;
		bool hadConsecutiveMissing = false;
		int firstMissingStepIndex = -1;
		float firstMissingFromY = float.NaN;
		int runFirstMissingStepIndex = -1;
		float runFirstMissingFromY = float.NaN;
		for (int i = 0; i < waypoints.Count; i++)
		{
			Vector2 target = waypoints[i];
			if (!float.IsFinite(target.X) || !float.IsFinite(target.Y))
			{
				return new NavigationCliffCheck(false, sampleIndex, previous.Y, float.NaN, false, "non-finite-waypoint");
			}
			float dx = target.X - previous.X;
			float dz = target.Y - previous.Z;
			float segment = MathF.Sqrt(dx * dx + dz * dz);
			if (segment <= 1e-5f)
			{
				continue;
			}
			Vector3 segmentStart = previous;
			int steps = Math.Max(1, (int)MathF.Ceiling(segment / sampleSpacing));
			for (int step = 1; step <= steps; step++)
			{
				float fraction = (float)step / steps;
				float x = segmentStart.X + dx * fraction;
				float z = segmentStart.Z + dz * fraction;
				sampleIndex++;
				attemptedSamples++;
				float fromY = previous.Y;
				float? projected = groundProjector(new Vector3(x, fromY, z), fromY);
				if (!projected.HasValue || !float.IsFinite(projected.Value))
				{
					consecutiveMissing++;
					if (consecutiveMissing == 1)
					{
						runFirstMissingStepIndex = sampleIndex;
						runFirstMissingFromY = fromY;
						if (firstMissingStepIndex < 0)
						{
							firstMissingStepIndex = sampleIndex;
							firstMissingFromY = fromY;
						}
					}
					if (consecutiveMissing >= 2)
					{
						if (!hadConsecutiveMissing)
						{
							hadConsecutiveMissing = true;
							firstMissingStepIndex = runFirstMissingStepIndex;
							firstMissingFromY = runFirstMissingFromY;
						}
					}
					// Keep the last valid ground height and continue scanning: a valid sample
					// later in the path may still reveal a confirmed height cliff, and the final
					// ground height check may confirm an endpoint layer mismatch.
					continue;
				}
				consecutiveMissing = 0;
				validSamples++;
				float nextY = projected.Value;
				if (!StepHeightAllowed(fromY, nextY, maxStepHeightDelta))
				{
					return new NavigationCliffCheck(false, sampleIndex, fromY, nextY, false, "step-height-cliff");
				}
				heights.Add(nextY);
				previous = new Vector3(x, nextY, z);
			}
			// Preserve path geometry across an isolated miss at the end of a segment while
			// retaining the last valid ground height in previous.Y.
			previous = new Vector3(target.X, previous.Y, target.Y);
		}
		NavigationCliffCheck continuity = CheckHeightContinuity(heights, maxStepHeightDelta, intendedEndY, endTolerance ?? maxStepHeightDelta);
		if (!continuity.Allowed)
		{
			return continuity;
		}
		if (hadConsecutiveMissing || (attemptedSamples > 0 && validSamples == 0))
		{
			return new NavigationCliffCheck(false, firstMissingStepIndex, firstMissingFromY, float.NaN, false, "ground-projection-missing");
		}
		return continuity;
	}

	public static bool IsCorrectionLayerAllowed(float playerY, float endpointY, float maxHeightDelta = CorrectionMaxHeightDelta)
	{
		return float.IsFinite(playerY) && float.IsFinite(endpointY) && maxHeightDelta >= 0f && MathF.Abs(playerY - endpointY) <= maxHeightDelta;
	}

	/// <summary>
	/// The player must still be on the current leg segment (or within the tolerance of its
	/// start/end) and on that leg's ground layer before the planner may reuse the continuation.
	/// </summary>
	public static bool IsPlayerOnLeg(Vector2 player, Vector2 from, Vector2 to, float playerY, float fromY, float toY, float maxDistance = ContinuationDeviationLimit, float maxLayerDelta = ContinuationMaxLayerDelta)
	{
		if (!float.IsFinite(player.X) || !float.IsFinite(player.Y) || !float.IsFinite(from.X) || !float.IsFinite(from.Y) || !float.IsFinite(to.X) || !float.IsFinite(to.Y))
		{
			return false;
		}
		Vector2 delta = to - from;
		float lengthSquared = delta.LengthSquared();
		float t;
		if (lengthSquared <= 1e-8f)
		{
			t = 0f;
		}
		else
		{
			t = Vector2.Dot(player - from, delta) / lengthSquared;
			t = Math.Clamp(t, 0f, 1f);
		}
		Vector2 closest = from + delta * t;
		if (Vector2.Distance(player, closest) > maxDistance)
		{
			return false;
		}
		if (!float.IsFinite(playerY) || !float.IsFinite(fromY) || !float.IsFinite(toY))
		{
			return false;
		}
		float expectedY = fromY + (toY - fromY) * t;
		return MathF.Abs(playerY - expectedY) <= maxLayerDelta;
	}

	public static bool IsAbruptDisplacement(Vector3 previous, Vector3 current, float threshold = AbruptDisplacementLimit)
	{
		return float.IsFinite(previous.X) && float.IsFinite(previous.Y) && float.IsFinite(previous.Z)
			&& float.IsFinite(current.X) && float.IsFinite(current.Y) && float.IsFinite(current.Z)
			&& Vector3.Distance(previous, current) > threshold;
	}
}

/// <summary>
/// Short-lived negative memory for a failed attack approach. Keys are bound to the attack
/// target and the failed leg endpoint/requested destination; matching is intentionally local
/// in XZ so the same wall-facing waypoint is not immediately reused after a watchdog retreat.
/// </summary>
public sealed class NavigationBlockedApproachTracker
{
	public static readonly TimeSpan DefaultTtl = TimeSpan.FromSeconds(7.0);
	public const float EndpointMatchDistance = 0.5f;

	private readonly Dictionary<ulong, List<(Vector2 Endpoint, DateTime ExpiresAtUtc)>> _entries = new Dictionary<ulong, List<(Vector2 Endpoint, DateTime ExpiresAtUtc)>>();

	public void Block(ulong targetId, Vector2 endpoint, DateTime nowUtc, TimeSpan? ttl = null)
	{
		if (targetId == 0L || !float.IsFinite(endpoint.X) || !float.IsFinite(endpoint.Y))
		{
			return;
		}
		TimeSpan lifetime = ttl ?? DefaultTtl;
		if (lifetime <= TimeSpan.Zero)
		{
			return;
		}
		Prune(nowUtc);
		if (!_entries.TryGetValue(targetId, out List<(Vector2 Endpoint, DateTime ExpiresAtUtc)>? list))
		{
			list = new List<(Vector2 Endpoint, DateTime ExpiresAtUtc)>();
			_entries[targetId] = list;
		}
		list.RemoveAll(entry => Vector2.DistanceSquared(entry.Endpoint, endpoint) <= EndpointMatchDistance * EndpointMatchDistance);
		list.Add((endpoint, nowUtc + lifetime));
	}

	public bool IsBlocked(ulong targetId, Vector2 endpoint, DateTime nowUtc)
	{
		if (targetId == 0L || !_entries.TryGetValue(targetId, out List<(Vector2 Endpoint, DateTime ExpiresAtUtc)>? list) || list == null)
		{
			return false;
		}
		Prune(nowUtc);
		float limit = EndpointMatchDistance * EndpointMatchDistance;
		foreach ((Vector2 endpoint2, DateTime expiresAtUtc) in list)
		{
			if (expiresAtUtc > nowUtc && Vector2.DistanceSquared(endpoint2, endpoint) <= limit)
			{
				return true;
			}
		}
		return false;
	}

	public bool IsBlockedInPoints(ulong targetId, IReadOnlyList<Vector2> points, DateTime nowUtc)
	{
		if (targetId == 0L || points == null || points.Count == 0)
		{
			return false;
		}
		Prune(nowUtc);
		for (int i = 0; i < points.Count; i++)
		{
			if (IsBlocked(targetId, points[i], nowUtc))
			{
				return true;
			}
		}
		return false;
	}

	public void ClearTarget(ulong targetId)
	{
		_entries.Remove(targetId);
	}

	public void Reset()
	{
		_entries.Clear();
	}

	public void Prune(DateTime nowUtc)
	{
		List<ulong>? emptyTargets = null;
		foreach (KeyValuePair<ulong, List<(Vector2 Endpoint, DateTime ExpiresAtUtc)>> entry in _entries)
		{
			entry.Value.RemoveAll(blocked => blocked.ExpiresAtUtc <= nowUtc);
			if (entry.Value.Count == 0)
			{
				(emptyTargets ?? (emptyTargets = new List<ulong>())).Add(entry.Key);
			}
		}
		if (emptyTargets != null)
		{
			foreach (ulong target in emptyTargets)
			{
				_entries.Remove(target);
			}
		}
	}
}

/// <summary>
/// Target-independent, short-lived obstacle at a physical collision point. Only a small
/// circle directly ahead of the player is blocked; the player's foot and retreat point are
/// always exempt so a TTL obstacle can never trap the player at its own origin.
/// </summary>
public sealed class TemporaryCollisionObstacleTracker
{
	public static readonly TimeSpan DefaultTtl = TimeSpan.FromSeconds(12.0);
	public const float ForwardDistance = 0.65f;
	public const float ObstacleRadius = 0.48f;
	public const float ExemptionRadius = 0.35f;

	private readonly struct CollisionObstacle
	{
		internal readonly Vector2 Center;
		internal readonly Vector2 Player;
		internal readonly Vector2? Retreat;
		internal readonly DateTime ExpiresAtUtc;

		internal CollisionObstacle(Vector2 center, Vector2 player, Vector2? retreat, DateTime expiresAtUtc)
		{
			Center = center;
			Player = player;
			Retreat = retreat;
			ExpiresAtUtc = expiresAtUtc;
		}
	}

	private readonly object _gate = new object();
	private volatile CollisionObstacle[] _snapshot = Array.Empty<CollisionObstacle>();
	private long _version;

	public long Version => Volatile.Read(ref _version);

	public bool BlockCollision(Vector2 playerPos, Vector2 towardTarget, DateTime nowUtc, Vector2? retreatPoint = null)
	{
		Vector2 direction = towardTarget - playerPos;
		if (!float.IsFinite(direction.X) || !float.IsFinite(direction.Y) || direction.LengthSquared() <= 1e-6f)
		{
			return false;
		}
		direction = Vector2.Normalize(direction);
		Vector2 center = playerPos + direction * ForwardDistance;
		lock (_gate)
		{
			PruneLocked(nowUtc);
			CollisionObstacle[] current = _snapshot;
			CollisionObstacle[] next = new CollisionObstacle[current.Length + 1];
			Array.Copy(current, next, current.Length);
			next[current.Length] = new CollisionObstacle(center, playerPos, retreatPoint, nowUtc + DefaultTtl);
			_version++;
			_snapshot = next;
		}
		return true;
	}

	public bool IsBlocked(Vector2 worldPoint, DateTime nowUtc)
	{
		// Lock-free read of one immutable snapshot. Expired entries are ignored here without
		// mutating state; the owning thread prunes and republishes separately.
		CollisionObstacle[] snapshot = _snapshot;
		for (int i = 0; i < snapshot.Length; i++)
		{
			CollisionObstacle obstacle = snapshot[i];
			if (obstacle.ExpiresAtUtc <= nowUtc)
			{
				continue;
			}
			if (Vector2.DistanceSquared(worldPoint, obstacle.Center) > ObstacleRadius * ObstacleRadius)
			{
				continue;
			}
			if (Vector2.DistanceSquared(worldPoint, obstacle.Player) <= ExemptionRadius * ExemptionRadius)
			{
				continue;
			}
			if (obstacle.Retreat.HasValue && Vector2.DistanceSquared(worldPoint, obstacle.Retreat.Value) <= ExemptionRadius * ExemptionRadius)
			{
				continue;
			}
			return true;
		}
		return false;
	}

	public bool HasActiveObstacles(DateTime nowUtc)
	{
		CollisionObstacle[] snapshot = _snapshot;
		for (int i = 0; i < snapshot.Length; i++)
		{
			if (snapshot[i].ExpiresAtUtc > nowUtc)
			{
				return true;
			}
		}
		return false;
	}

	public void Prune(DateTime nowUtc)
	{
		lock (_gate)
		{
			PruneLocked(nowUtc);
		}
	}

	public void Reset()
	{
		lock (_gate)
		{
			if (_snapshot.Length > 0)
			{
				_snapshot = Array.Empty<CollisionObstacle>();
				_version++;
			}
		}
	}

	private void PruneLocked(DateTime nowUtc)
	{
		CollisionObstacle[] current = _snapshot;
		int kept = 0;
		for (int i = 0; i < current.Length; i++)
		{
			if (current[i].ExpiresAtUtc > nowUtc)
			{
				kept++;
			}
		}
		if (kept == current.Length)
		{
			return;
		}
		if (kept == 0)
		{
			_snapshot = Array.Empty<CollisionObstacle>();
		}
		else
		{
			CollisionObstacle[] next = new CollisionObstacle[kept];
			int index = 0;
			for (int i = 0; i < current.Length; i++)
			{
				if (current[i].ExpiresAtUtc > nowUtc)
				{
					next[index++] = current[i];
				}
			}
			_snapshot = next;
		}
		_version++;
	}
}
