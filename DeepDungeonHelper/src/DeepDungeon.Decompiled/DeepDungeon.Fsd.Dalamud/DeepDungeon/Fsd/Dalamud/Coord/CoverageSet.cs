using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;

namespace DeepDungeon.Fsd.Dalamud.Coord;

internal sealed class CoverageSet
{
	private readonly List<(int room, Vector3 pos)> _anchors;

	private readonly int[] _order;

	private readonly bool[] _visited;

	private int _visitedCount;

	internal const float VisitRadius = 8f;

	internal int Total => _anchors.Count;

	internal int VisitedCount => _visitedCount;

	internal bool AllVisited => _visitedCount >= _anchors.Count;

	internal CoverageSet(List<(int room, Vector3 pos)> anchors, ushort[]? roomFlags = null, int startRoom = -1)
	{
		_anchors = anchors;
		_visited = new bool[anchors.Count];
		_order = BuildOrder(anchors, roomFlags, startRoom);
	}

	private static int[] BuildOrder(List<(int room, Vector3 pos)> anchors, ushort[]? roomFlags, int startRoom)
	{
		int[] roomRank = new int[25];
		for (int i = 0; i < 25; i++)
		{
			roomRank[i] = int.MaxValue;
		}
		if (roomFlags != null && startRoom >= 0 && startRoom < 25)
		{
			Queue<int> q = new Queue<int>();
			roomRank[startRoom] = 0;
			q.Enqueue(startRoom);
			while (q.Count > 0)
			{
				int r = q.Dequeue();
				InstanceContentDeepDungeon.RoomFlags f = (InstanceContentDeepDungeon.RoomFlags)roomFlags[r];
				Try(r - 5, InstanceContentDeepDungeon.RoomFlags.ConnectionN, InstanceContentDeepDungeon.RoomFlags.ConnectionS);
				Try(r + 5, InstanceContentDeepDungeon.RoomFlags.ConnectionS, InstanceContentDeepDungeon.RoomFlags.ConnectionN);
				Try(r + 1, InstanceContentDeepDungeon.RoomFlags.ConnectionE, InstanceContentDeepDungeon.RoomFlags.ConnectionW);
				Try(r - 1, InstanceContentDeepDungeon.RoomFlags.ConnectionW, InstanceContentDeepDungeon.RoomFlags.ConnectionE);
				void Try(int n, InstanceContentDeepDungeon.RoomFlags a, InstanceContentDeepDungeon.RoomFlags b)
				{
					if (n >= 0 && n < 25 && roomFlags[n] != 0)
					{
						InstanceContentDeepDungeon.RoomFlags roomFlags2 = (InstanceContentDeepDungeon.RoomFlags)roomFlags[n];
						if (f.HasFlag(a) && roomFlags2.HasFlag(b) && roomRank[n] == int.MaxValue)
						{
							roomRank[n] = roomRank[r] + 1;
							q.Enqueue(n);
						}
					}
				}
			}
		}
		List<((int, Vector3), int)> list = (from t in anchors.Select(((int room, Vector3 pos) a, int item) => (a: a, i: item))
			orderby (roomRank[Math.Clamp(t.a.room, 0, 24)] != int.MaxValue) ? roomRank[Math.Clamp(t.a.room, 0, 24)] : int.MaxValue, t.a.room
			select t).ToList();
		int[] array = new int[list.Count];
		Vector3 vector = ((startRoom >= 0 && startRoom < 25 && anchors.Count > 0) ? anchors.MinBy(((int room, Vector3 pos) a) => (a.pos - Vector3.Zero).LengthSquared()).pos : Vector3.Zero);
		bool[] array2 = new bool[list.Count];
		for (int num = 0; num < list.Count; num++)
		{
			int num2 = -1;
			int num3 = int.MaxValue;
			float num4 = float.MaxValue;
			for (int num5 = 0; num5 < list.Count; num5++)
			{
				if (!array2[num5])
				{
					int num6 = roomRank[Math.Clamp(list[num5].Item1.Item1, 0, 24)];
					Vector3 vector2 = list[num5].Item1.Item2 - vector;
					float num7 = vector2.X * vector2.X + vector2.Z * vector2.Z;
					if (num6 < num3 || (num6 == num3 && num7 < num4))
					{
						num2 = num5;
						num3 = num6;
						num4 = num7;
					}
				}
			}
			array[num] = list[num2].Item2;
			array2[num2] = true;
			vector = list[num2].Item1.Item2;
		}
		return array;
	}

	internal void Update(Vector3 playerPos)
	{
		for (int i = 0; i < _anchors.Count; i++)
		{
			if (!_visited[i])
			{
				Vector3 vector = _anchors[i].pos - playerPos;
				if (vector.X * vector.X + vector.Z * vector.Z <= 64f)
				{
					_visited[i] = true;
					_visitedCount++;
				}
			}
		}
	}

	internal Vector3? NextUnvisited(Vector3 playerPos)
	{
		int[] order = _order;
		foreach (int num in order)
		{
			if (!_visited[num])
			{
				return _anchors[num].pos;
			}
		}
		return null;
	}

	internal Vector3? NextUnvisitedOutsideRoom(Vector3 playerPos, int roomIndex)
	{
		int[] order = _order;
		foreach (int num in order)
		{
			if (!_visited[num] && _anchors[num].room != roomIndex)
			{
				return _anchors[num].pos;
			}
		}
		return null;
	}

	internal bool IsRoomCovered(int roomIndex)
	{
		for (int i = 0; i < _anchors.Count; i++)
		{
			if (_anchors[i].room == roomIndex && !_visited[i])
			{
				return false;
			}
		}
		return true;
	}

	internal void MarkRoomVisited(int roomIndex)
	{
		for (int i = 0; i < _anchors.Count; i++)
		{
			if (_anchors[i].room == roomIndex && !_visited[i])
			{
				_visited[i] = true;
				_visitedCount++;
			}
		}
	}

	internal void MarkNearestVisited(Vector3 pos)
	{
		int num = -1;
		float num2 = float.MaxValue;
		for (int i = 0; i < _anchors.Count; i++)
		{
			if (!_visited[i])
			{
				Vector3 vector = _anchors[i].pos - pos;
				float num3 = vector.X * vector.X + vector.Z * vector.Z;
				if (num3 < num2)
				{
					num2 = num3;
					num = i;
				}
			}
		}
		if (num >= 0)
		{
			_visited[num] = true;
			_visitedCount++;
		}
	}

	internal Vector3? RoomAnchor(int roomIndex)
	{
		for (int i = 0; i < _anchors.Count; i++)
		{
			if (_anchors[i].room == roomIndex)
			{
				return _anchors[i].pos;
			}
		}
		return null;
	}
}
