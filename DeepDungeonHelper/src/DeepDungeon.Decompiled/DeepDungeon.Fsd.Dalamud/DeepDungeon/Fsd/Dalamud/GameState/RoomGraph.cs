using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Game.ClientState.Objects.SubKinds;
using DeepDungeon.Fsd.Dalamud.Map;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;

namespace DeepDungeon.Fsd.Dalamud.GameState;

internal static class RoomGraph
{
	public const int MaxRooms = 25;

	public unsafe static void EnumerateNeighbors(InstanceContentDeepDungeon* dd, int roomIndex, Span<int> neighbors, out int count)
	{
		count = 0;
		Span<InstanceContentDeepDungeon.RoomFlags> mapData = dd->MapData;
		int num = roomIndex / 5;
		int num2 = roomIndex % 5;
		InstanceContentDeepDungeon.RoomFlags num3 = mapData[roomIndex];
		if ((num3 & InstanceContentDeepDungeon.RoomFlags.ConnectionN) != 0 && num > 0)
		{
			int num4 = roomIndex - 5;
			if ((mapData[num4] & InstanceContentDeepDungeon.RoomFlags.ConnectionS) != 0)
			{
				neighbors[count++] = num4;
			}
		}
		if ((num3 & InstanceContentDeepDungeon.RoomFlags.ConnectionS) != 0 && num < 4)
		{
			int num5 = roomIndex + 5;
			if ((mapData[num5] & InstanceContentDeepDungeon.RoomFlags.ConnectionN) != 0)
			{
				neighbors[count++] = num5;
			}
		}
		if ((num3 & InstanceContentDeepDungeon.RoomFlags.ConnectionW) != 0 && num2 > 0)
		{
			int num6 = roomIndex - 1;
			if ((mapData[num6] & InstanceContentDeepDungeon.RoomFlags.ConnectionE) != 0)
			{
				neighbors[count++] = num6;
			}
		}
		if ((num3 & InstanceContentDeepDungeon.RoomFlags.ConnectionE) != 0 && num2 < 4)
		{
			int num7 = roomIndex + 1;
			if ((mapData[num7] & InstanceContentDeepDungeon.RoomFlags.ConnectionW) != 0)
			{
				neighbors[count++] = num7;
			}
		}
	}

	public unsafe static int GetHomeRoomIndex(InstanceContentDeepDungeon* dd)
	{
		if (dd == null)
		{
			return -1;
		}
		try
		{
			Span<InstanceContentDeepDungeon.RoomFlags> mapData = dd->MapData;
			for (int i = 0; i < mapData.Length; i++)
			{
				if ((mapData[i] & InstanceContentDeepDungeon.RoomFlags.Home) != 0)
				{
					return i;
				}
			}
		}
		catch
		{
		}
		return -1;
	}

	public unsafe static int GetLocalPlayerRoomIndex(InstanceContentDeepDungeon* dd)
	{
		if (dd == null)
		{
			return -1;
		}
		try
		{
			IPlayerCharacter localPlayer = Service.LocalPlayer;
			if (localPlayer != null)
			{
				uint num = (uint)localPlayer.GameObjectId;
				Span<InstanceContentDeepDungeon.DeepDungeonPartyInfo> party = dd->Party;
				for (int i = 0; i < party.Length; i++)
				{
					if (party[i].EntityId == num)
					{
						return party[i].RoomIndex;
					}
				}
			}
		}
		catch
		{
		}
		return -1;
	}

	public unsafe static int GetPassageRoomIndex(InstanceContentDeepDungeon* dd)
	{
		if (dd == null)
		{
			return -1;
		}
		try
		{
			Span<InstanceContentDeepDungeon.RoomFlags> mapData = dd->MapData;
			for (int i = 0; i < mapData.Length; i++)
			{
				if ((mapData[i] & InstanceContentDeepDungeon.RoomFlags.Passage) != 0)
				{
					return i;
				}
			}
		}
		catch
		{
		}
		return -1;
	}

	public unsafe static List<int> BuildReachableRoomOrder(InstanceContentDeepDungeon* dd, int startRoom)
	{
		List<int> list = new List<int>(25);
		if (dd == null)
		{
			return list;
		}
		if (startRoom < 0 || startRoom >= 25)
		{
			startRoom = 0;
		}
		try
		{
			Span<bool> span = stackalloc bool[25];
			Span<int> neighbors = stackalloc int[4];
			Queue<int> queue = new Queue<int>();
			span[startRoom] = true;
			queue.Enqueue(startRoom);
			while (queue.Count > 0)
			{
				int num = queue.Dequeue();
				list.Add(num);
				EnumerateNeighbors(dd, num, neighbors, out var count);
				for (int i = 0; i < count; i++)
				{
					int num2 = neighbors[i];
					if (!span[num2])
					{
						span[num2] = true;
						queue.Enqueue(num2);
					}
				}
			}
		}
		catch
		{
		}
		return list;
	}

	public unsafe static bool IsRoomReachable(InstanceContentDeepDungeon* dd, int fromRoom, int toRoom)
	{
		if (dd == null)
		{
			return false;
		}
		if (fromRoom == toRoom)
		{
			return true;
		}
		if (fromRoom < 0 || fromRoom >= 25 || toRoom < 0 || toRoom >= 25)
		{
			return false;
		}
		try
		{
			Span<bool> span = stackalloc bool[25];
			Span<int> neighbors = stackalloc int[4];
			Queue<int> queue = new Queue<int>();
			span[fromRoom] = true;
			queue.Enqueue(fromRoom);
			while (queue.Count > 0)
			{
				int num = queue.Dequeue();
				if (num == toRoom)
				{
					return true;
				}
				EnumerateNeighbors(dd, num, neighbors, out var count);
				for (int i = 0; i < count; i++)
				{
					int num2 = neighbors[i];
					if (!span[num2])
					{
						span[num2] = true;
						queue.Enqueue(num2);
					}
				}
			}
		}
		catch
		{
		}
		return false;
	}

	public unsafe static bool TryBuildRoomRoute(InstanceContentDeepDungeon* dd, int startRoom, int targetRoom, List<int> route)
	{
		route.Clear();
		if (dd == null)
		{
			return false;
		}
		if (startRoom < 0 || startRoom >= 25 || targetRoom < 0 || targetRoom >= 25)
		{
			return false;
		}
		if (startRoom == targetRoom)
		{
			route.Add(startRoom);
			return true;
		}
		try
		{
			Span<int> span = stackalloc int[25];
			Span<int> neighbors = stackalloc int[4];
			for (int i = 0; i < 25; i++)
			{
				span[i] = -1;
			}
			Queue<int> queue = new Queue<int>();
			span[startRoom] = startRoom;
			queue.Enqueue(startRoom);
			while (queue.Count > 0)
			{
				int num = queue.Dequeue();
				if (num == targetRoom)
				{
					break;
				}
				EnumerateNeighbors(dd, num, neighbors, out var count);
				for (int j = 0; j < count; j++)
				{
					int num2 = neighbors[j];
					if (span[num2] == -1)
					{
						span[num2] = num;
						queue.Enqueue(num2);
					}
				}
			}
			if (span[targetRoom] == -1)
			{
				return false;
			}
			Stack<int> stack = new Stack<int>();
			int num3 = targetRoom;
			while (num3 != startRoom)
			{
				stack.Push(num3);
				num3 = span[num3];
				if (num3 == -1)
				{
					break;
				}
			}
			if (num3 != startRoom)
			{
				return false;
			}
			stack.Push(startRoom);
			while (stack.Count > 0)
			{
				route.Add(stack.Pop());
			}
			return true;
		}
		catch
		{
			return false;
		}
	}

	public unsafe static int[,] BuildDistanceCache(InstanceContentDeepDungeon* dd, List<int> reachableRooms)
	{
		int[,] array = new int[25, 25];
		if (dd == null || reachableRooms.Count == 0)
		{
			return array;
		}
		for (int i = 0; i < 25; i++)
		{
			for (int j = 0; j < 25; j++)
			{
				array[i, j] = ((i != j) ? 999 : 0);
			}
		}
		Span<int> neighbors = stackalloc int[4];
		foreach (int reachableRoom in reachableRooms)
		{
			EnumerateNeighbors(dd, reachableRoom, neighbors, out var count);
			for (int k = 0; k < count; k++)
			{
				int num = neighbors[k];
				array[reachableRoom, num] = 1;
				array[num, reachableRoom] = 1;
			}
		}
		foreach (int reachableRoom2 in reachableRooms)
		{
			foreach (int reachableRoom3 in reachableRooms)
			{
				foreach (int reachableRoom4 in reachableRooms)
				{
					int num2 = array[reachableRoom3, reachableRoom2] + array[reachableRoom2, reachableRoom4];
					if (num2 < array[reachableRoom3, reachableRoom4])
					{
						array[reachableRoom3, reachableRoom4] = num2;
					}
				}
			}
		}
		return array;
	}

	public unsafe static int GetRoomIndexForPosition(InstanceContentDeepDungeon* dd, Vector3 position, IReadOnlyList<int> reachableRooms, int fallbackRoom)
	{
		if (dd == null || reachableRooms == null || reachableRooms.Count == 0)
		{
			return fallbackRoom;
		}
		int num = -1;
		float num2 = float.MaxValue;
		foreach (int reachableRoom in reachableRooms)
		{
			if (MapPos.TryGetRoomCenter(dd, reachableRoom, out var center))
			{
				float num3 = position.X - center.X;
				float num4 = position.Z - center.Z;
				float num5 = num3 * num3 + num4 * num4;
				if (num5 < num2)
				{
					num2 = num5;
					num = reachableRoom;
				}
			}
		}
		if (num < 0)
		{
			return fallbackRoom;
		}
		return num;
	}
}
