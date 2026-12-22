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
			if (_cachedFloor != dd->Floor || _cachedTerritory != num || _cachedLayout != dd->ActiveLayoutIndex)
			{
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
		IndexPositions(dd, PalantirData.GetCandidatePositionsCurrentTerritory(), _trapsByRoom);
	}

	private unsafe static void IndexPositions(InstanceContentDeepDungeon* dd, IReadOnlyList<Vector3> positions, Dictionary<int, List<Vector3>> target)
	{
		for (int i = 0; i < positions.Count; i++)
		{
			int num = FindRoomContaining(dd, positions[i]);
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

	private unsafe static int FindRoomContaining(InstanceContentDeepDungeon* dd, Vector3 position)
	{
		for (int i = 0; i < 25; i++)
		{
			if (MapPos.TryGetRoomCenter(dd, i, out var center))
			{
				float num = position.X - center.X;
				float num2 = position.Z - center.Z;
				if (!(MathF.Abs(position.Y - center.Y) > 8f) && num * num + num2 * num2 <= 900f)
				{
					return i;
				}
			}
		}
		return -1;
	}
}
