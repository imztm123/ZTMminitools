using System;
using System.Collections.Generic;
using System.Numerics;
using DeepDungeon.Fsd.Dalamud.Map;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;

namespace DeepDungeon.Fsd.Dalamud.GameState;

public sealed class PalantirProvider
{
	private const float RoomRadius = 30f;

	private const float RoomLayerTolerance = 8f;

	private byte _cachedFloor = byte.MaxValue;

	private ushort _cachedTerritory;

	private int _indexedRevision = -1;
	private long _retryEmptyIndexAt;
	private long _retryImportAt;
	private ushort _retryTerritory;

	internal int SourceCount { get; private set; }

	// Palantir may populate SQLite after the territory change notification.
	// Only the blind-search planner initiates retries, never an overlay draw.
	internal void RefreshForSearch()
	{
		ushort territory = (ushort)Service.ClientState.TerritoryType;
		long now = Environment.TickCount64;
		if (territory == 0 || PalantirData.Snapshot(territory).Count > 0
			|| (territory == _retryTerritory && now < _retryImportAt)) return;
		_retryTerritory = territory;
		_retryImportAt = now + 3000;
		try
		{
			PalantirData.OnEnterDeepDungeon();
			int count = PalantirData.Snapshot(territory).Count;
			if (count > 0) Service.Log.Info($"[Hoard] Palantir late import territory={territory} markers={count}");
		}
		catch (Exception error)
		{
			_retryImportAt = now + 15000;
			Service.Log.Warning($"[Hoard] Palantir retry territory={territory} failed: {error.Message}");
		}
	}

	internal static bool NeedsReindex(bool sameMap, int indexedRevision, int revision, bool empty, long now, long retryAt) =>
		!sameMap || indexedRevision != revision || (empty && now >= retryAt);

	private int _cachedLayout = -1;

	private readonly Dictionary<int, List<Vector3>> _trapsByRoom = new Dictionary<int, List<Vector3>>();

	public unsafe IReadOnlyList<Vector3> GetTrapPositionsForRoom(InstanceContentDeepDungeon* dd, int roomIndex)
	{
		EnsureRoomIndex(dd);
		if (!_trapsByRoom.TryGetValue(roomIndex, out List<Vector3> value))
		{
			return Array.Empty<Vector3>();
		}
		return value;
	}

	public unsafe IReadOnlyList<Vector3> GetCandidatePositionsForRoom(InstanceContentDeepDungeon* dd, int roomIndex)
	{
		EnsureRoomIndex(dd);
		if (!_trapsByRoom.TryGetValue(roomIndex, out List<Vector3> value))
		{
			return Array.Empty<Vector3>();
		}
		return value;
	}

	private unsafe void EnsureRoomIndex(InstanceContentDeepDungeon* dd)
	{
		if (dd != null)
		{
			ushort num = (ushort)Service.ClientState.TerritoryType;
			var (revision, count) = PalantirData.Snapshot(num);
			bool sameMap = _cachedFloor == dd->Floor && _cachedTerritory == num && _cachedLayout == dd->ActiveLayoutIndex;
			long now = Environment.TickCount64;
			if (NeedsReindex(sameMap, _indexedRevision, revision, _trapsByRoom.Count == 0, now, _retryEmptyIndexAt))
			{
				_indexedRevision = revision;
				_retryEmptyIndexAt = now + 2000;
				SourceCount = count;
				_cachedFloor = dd->Floor;
				_cachedTerritory = num;
				_cachedLayout = dd->ActiveLayoutIndex;
				RebuildRoomIndex(dd);
			}
		}
	}

	private unsafe void RebuildRoomIndex(InstanceContentDeepDungeon* dd)
	{
		_trapsByRoom.Clear();
		if (SourceCount == 0) return;
		// Capture the same map for all markers, including a late import.
		Span<Vector3?> centers = stackalloc Vector3?[25];
		for (int room = 0; room < centers.Length; room++)
			centers[room] = MapPos.TryGetRoomCenter(dd, room, out var center) ? center : null;
		IndexPositions(centers, PalantirData.GetCandidatePositionsCurrentTerritory(), _trapsByRoom);
	}

	internal static void IndexPositions(ReadOnlySpan<Vector3?> centers, IReadOnlyList<Vector3> positions, Dictionary<int, List<Vector3>> target)
	{
		for (int i = 0; i < positions.Count; i++)
		{
			int num = FindRoomContaining(centers, positions[i]);
			if (num < 0)
			{
				continue;
			}
			if (!target.TryGetValue(num, out List<Vector3> value))
			{
				value = (target[num] = new List<Vector3>());
			}
			bool flag = false;
			for (int j = 0; j < value.Count; j++)
			{
				if (Vector3.DistanceSquared(value[j], positions[i]) <= 0.0100002f)
				{
					flag = true;
					break;
				}
			}
			if (!flag)
			{
				value.Add(positions[i]);
			}
		}
	}

	private static int FindRoomContaining(ReadOnlySpan<Vector3?> centers, Vector3 position)
	{
		for (int i = 0; i < centers.Length; i++)
		{
			if (centers[i] is Vector3 center)
			{
				float num = position.X - center.X;
				float num2 = position.Z - center.Z;
				if (!(MathF.Abs(position.Y - center.Y) > RoomLayerTolerance) && num * num + num2 * num2 <= RoomRadius * RoomRadius)
				{
					return i;
				}
			}
		}
		return -1;
	}
}
