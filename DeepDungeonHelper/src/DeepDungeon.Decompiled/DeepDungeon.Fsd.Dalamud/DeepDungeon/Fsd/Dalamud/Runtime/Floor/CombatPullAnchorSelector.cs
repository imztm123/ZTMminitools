using System;
using System.Collections.Generic;
using System.Numerics;
using DeepDungeon.Fsd.Dalamud.Coord;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

/// <summary>
/// Selects reachable pulling anchors from the already-opened NavBitmap.
/// All distances are measured on the eroded navigation bitmap; this class
/// never evaluates or modifies the configured height offset.
/// </summary>
internal static class CombatPullAnchorSelector
{
	private const float MinTargetDistanceMeters = CombatPullRecoveryState.AnchorMinPathMeters;
	private const float MaxTargetDistanceMeters = 25.0f;
	private const float TriedAnchorExclusionSquared =
		CombatPullRecoveryState.TriedAnchorExclusionMeters * CombatPullRecoveryState.TriedAnchorExclusionMeters;
	private const int CorridorRadius = 2;
	private const int CorridorFreeCellThreshold = 7;

	public static List<CombatPullAnchor> Select(
		NavBitmap? map,
		Vector3 player,
		Vector3 target,
		IReadOnlyList<Vector3>? triedAnchors = null)
	{
		if (map == null)
		{
			return new List<CombatPullAnchor>();
		}
		return Select(
			map.Width,
			map.Height,
			map.PixelSize,
			map.IsFree,
			map.WorldToGrid,
			map.GridToWorld,
			map.RoomAnchors,
			map.OpenDoorAnchors,
			player,
			target,
			triedAnchors);
	}

	internal static List<CombatPullAnchor> Select(
		int width,
		int height,
		float pixelSize,
		Func<int, int, bool> isFree,
		Func<Vector3, (int x, int y)> worldToGrid,
		Func<int, int, Vector3> gridToWorld,
		IReadOnlyList<(int Room, Vector3 Pos)> roomAnchors,
		IReadOnlyList<NavBitmap.DoorAnchor> openDoorAnchors,
		Vector3 player,
		Vector3 target,
		IReadOnlyList<Vector3>? triedAnchors = null)
	{
		List<CombatPullAnchor> result = new List<CombatPullAnchor>();
		if (width <= 0 || height <= 0 || pixelSize <= 0f || isFree == null || worldToGrid == null || gridToWorld == null)
		{
			return result;
		}
		triedAnchors ??= Array.Empty<Vector3>();
		float maxPath = CombatPullRecoveryState.AnchorMaxPathMeters;
		float minPath = CombatPullRecoveryState.AnchorMinPathMeters;
		var (startX, startY) = worldToGrid(player);
		if (!FindReachableStart(width, height, isFree, ref startX, ref startY))
		{
			return result;
		}
		int count = width * height;
		float[] distance = new float[count];
		Array.Fill(distance, float.PositiveInfinity);
		int startIndex = startY * width + startX;
		distance[startIndex] = 0f;
		PriorityQueue<int, float> queue = new PriorityQueue<int, float>();
		queue.Enqueue(startIndex, 0f);
		float diagonal = pixelSize * 1.41421356f;
		int[] dx8 = { 1, -1, 0, 0, 1, 1, -1, -1 };
		int[] dy8 = { 0, 0, 1, -1, 1, -1, 1, -1 };
		while (queue.TryDequeue(out int index, out float currentDistance))
		{
			if (currentDistance > distance[index] + 1E-04f)
			{
				continue;
			}
			int cx = index % width;
			int cy = index / width;
			for (int direction = 0; direction < 8; direction++)
			{
				int nx = cx + dx8[direction];
				int ny = cy + dy8[direction];
				if (nx < 0 || ny < 0 || nx >= width || ny >= height || !isFree(nx, ny))
				{
					continue;
				}
				if (dx8[direction] != 0 && dy8[direction] != 0
					&& (!isFree(cx + dx8[direction], cy) || !isFree(cx, cy + dy8[direction])))
				{
					continue;
				}
				float nextDistance = currentDistance + ((dx8[direction] != 0 && dy8[direction] != 0) ? diagonal : pixelSize);
				if (nextDistance > maxPath + diagonal)
				{
					continue;
				}
				int nextIndex = ny * width + nx;
				if (nextDistance + 1E-04f < distance[nextIndex])
				{
					distance[nextIndex] = nextDistance;
					queue.Enqueue(nextIndex, nextDistance);
				}
			}
		}

		// Open doors are the strongest corridor anchors: they are already opened
		// by the live room graph and are never painted as closed doors.
		float path = 0f;
		float targetDistance = 0f;
		foreach (NavBitmap.DoorAnchor door in openDoorAnchors)
		{
			Vector3 candidate = door.Pos;
			bool hasClearance = HasThreeByThreeClearance(candidate, isFree, worldToGrid, width, height);
			bool measured = TryMeasureCandidate(
				candidate, isFree, worldToGrid, distance, width, height, target, triedAnchors,
				out path, out targetDistance);
			if (!hasClearance)
			{
				if (TryFindClearDoorCell(
					door.Pos, isFree, worldToGrid, gridToWorld, distance, width, height, target, triedAnchors,
					out Vector3 snapped, out float snappedPath, out float snappedTargetDistance))
				{
					candidate = snapped;
					path = snappedPath;
					targetDistance = snappedTargetDistance;
					measured = true;
				}
			}
			if (measured)
			{
				Add(result, new CombatPullAnchor(candidate, path, targetDistance, "open-door", -1, door.Cell));
			}
		}
		if (result.Count > 0)
		{
			Sort(result);
			return TakeMax(result);
		}

		foreach ((int room, Vector3 pos) in roomAnchors)
		{
			if (TryMeasureCandidate(
				pos, isFree, worldToGrid, distance, width, height, target, triedAnchors,
				out path, out targetDistance))
			{
				Add(result, new CombatPullAnchor(pos, path, targetDistance, "room-center", room, -1));
			}
		}
		if (result.Count > 0)
		{
			Sort(result);
			return TakeMax(result);
		}

		// Corridor fallback: walkable cells with a locally wide cross-section.
		for (int y = 0; y < height; y++)
		{
			for (int x = 0; x < width; x++)
			{
				int index = y * width + x;
				float cellPath = distance[index];
				if (!float.IsFinite(cellPath) || cellPath < minPath || cellPath > maxPath)
				{
					continue;
				}
				if (CountFreeNeighbors(isFree, width, height, x, y, CorridorRadius) < CorridorFreeCellThreshold)
				{
					continue;
				}
				Vector3 pos = gridToWorld(x, y);
				if (TryMeasureCandidate(
					pos, isFree, worldToGrid, distance, width, height, target, triedAnchors,
					out path, out targetDistance))
				{
					Add(result, new CombatPullAnchor(pos, path, targetDistance, "corridor", -1, -1));
				}
			}
		}
		Sort(result);
		return TakeMax(result);
	}

	private static bool TryMeasureCandidate(
		Vector3 position,
		Func<int, int, bool> isFree,
		Func<Vector3, (int x, int y)> worldToGrid,
		float[] distance,
		int width,
		int height,
		Vector3 target,
		IReadOnlyList<Vector3> triedAnchors,
		out float pathDistance,
		out float targetDistance)
	{
		pathDistance = 0f;
		targetDistance = 0f;
		var (gx, gy) = worldToGrid(position);
		if (gx < 0 || gy < 0 || gx >= width || gy >= height || !isFree(gx, gy))
		{
			return false;
		}
		pathDistance = distance[gy * width + gx];
		if (!float.IsFinite(pathDistance)
			|| pathDistance < CombatPullRecoveryState.AnchorMinPathMeters
			|| pathDistance > CombatPullRecoveryState.AnchorMaxPathMeters)
		{
			return false;
		}
		targetDistance = XZDistance(position, target);
		if (targetDistance < MinTargetDistanceMeters || targetDistance > MaxTargetDistanceMeters)
		{
			return false;
		}
		for (int i = 0; i < triedAnchors.Count; i++)
		{
			if (XZDistanceSquared(position, triedAnchors[i]) < TriedAnchorExclusionSquared)
			{
				return false;
			}
		}
		return true;
	}

	private static bool TryFindClearDoorCell(
		Vector3 doorPosition,
		Func<int, int, bool> isFree,
		Func<Vector3, (int x, int y)> worldToGrid,
		Func<int, int, Vector3> gridToWorld,
		float[] distance,
		int width,
		int height,
		Vector3 target,
		IReadOnlyList<Vector3> triedAnchors,
		out Vector3 candidate,
		out float pathDistance,
		out float targetDistance)
	{
		candidate = default;
		pathDistance = 0f;
		targetDistance = 0f;
		var (doorX, doorY) = worldToGrid(doorPosition);
		float bestGridDistance = float.MaxValue;
		bool found = false;
		for (int dy = -3; dy <= 3; dy++)
		{
			for (int dx = -3; dx <= 3; dx++)
			{
				if ((dx == 0 && dy == 0) || dx * dx + dy * dy > 9)
				{
					continue;
				}
				int nx = doorX + dx;
				int ny = doorY + dy;
				if (nx < 0 || ny < 0 || nx >= width || ny >= height || !isFree(nx, ny))
				{
					continue;
				}
				Vector3 pos = gridToWorld(nx, ny);
				if (!HasThreeByThreeClearance(pos, isFree, worldToGrid, width, height))
				{
					continue;
				}
				if (!TryMeasureCandidate(
					pos, isFree, worldToGrid, distance, width, height, target, triedAnchors,
					out float path, out float targetDist))
				{
					continue;
				}
				float gridDistance = dx * dx + dy * dy;
				if (gridDistance < bestGridDistance)
				{
					bestGridDistance = gridDistance;
					candidate = pos;
					pathDistance = path;
					targetDistance = targetDist;
					found = true;
				}
			}
		}
		return found;
	}

	private static bool HasThreeByThreeClearance(
		Vector3 position,
		Func<int, int, bool> isFree,
		Func<Vector3, (int x, int y)> worldToGrid,
		int width,
		int height)
	{
		var (x, y) = worldToGrid(position);
		if (x < 0 || y < 0 || x >= width || y >= height)
		{
			return false;
		}
		return CountFreeNeighbors(isFree, width, height, x, y, 1) == 9;
	}

	private static bool FindReachableStart(
		int width,
		int height,
		Func<int, int, bool> isFree,
		ref int x,
		ref int y)
	{
		if (x >= 0 && y >= 0 && x < width && y < height && isFree(x, y))
		{
			return true;
		}
		int originalX = x;
		int originalY = y;
		for (int radius = 1; radius <= 4; radius++)
		{
			for (int dy = -radius; dy <= radius; dy++)
			{
				for (int dx = -radius; dx <= radius; dx++)
				{
					int nx = originalX + dx;
					int ny = originalY + dy;
					if (nx >= 0 && ny >= 0 && nx < width && ny < height && isFree(nx, ny))
					{
						x = nx;
						y = ny;
						return true;
					}
				}
			}
		}
		return false;
	}

	private static int CountFreeNeighbors(
		Func<int, int, bool> isFree,
		int width,
		int height,
		int x,
		int y,
		int radius)
	{
		int free = 0;
		for (int dy = -radius; dy <= radius; dy++)
		{
			for (int dx = -radius; dx <= radius; dx++)
			{
				int nx = x + dx;
				int ny = y + dy;
				if (nx >= 0 && ny >= 0 && nx < width && ny < height && isFree(nx, ny))
				{
					free++;
				}
			}
		}
		return free;
	}

	private static void Sort(List<CombatPullAnchor> anchors)
	{
		anchors.Sort((a, b) =>
		{
			int kind = KindOrder(a.Kind).CompareTo(KindOrder(b.Kind));
			if (kind != 0)
			{
				return kind;
			}
			int distance = a.PathDistanceMeters.CompareTo(b.PathDistanceMeters);
			if (distance != 0)
			{
				return distance;
			}
			return string.CompareOrdinal(a.Kind, b.Kind);
		});
	}

	private static int KindOrder(string kind)
	{
		return kind switch
		{
			"open-door" => 0,
			"room-center" => 1,
			_ => 2
		};
	}

	private static void Add(List<CombatPullAnchor> anchors, CombatPullAnchor candidate)
	{
		for (int i = 0; i < anchors.Count; i++)
		{
			if (XZDistanceSquared(anchors[i].Position, candidate.Position) < 1.5f * 1.5f)
			{
				return;
			}
		}
		anchors.Add(candidate);
	}

	private static List<CombatPullAnchor> TakeMax(List<CombatPullAnchor> anchors)
	{
		if (anchors.Count > CombatPullRecoveryState.MaxPullAnchors)
		{
			anchors.RemoveRange(CombatPullRecoveryState.MaxPullAnchors, anchors.Count - CombatPullRecoveryState.MaxPullAnchors);
		}
		return anchors;
	}

	private static float XZDistance(Vector3 a, Vector3 b)
	{
		return MathF.Sqrt(XZDistanceSquared(a, b));
	}

	private static float XZDistanceSquared(Vector3 a, Vector3 b)
	{
		float dx = a.X - b.X;
		float dz = a.Z - b.Z;
		return dx * dx + dz * dz;
	}
}
