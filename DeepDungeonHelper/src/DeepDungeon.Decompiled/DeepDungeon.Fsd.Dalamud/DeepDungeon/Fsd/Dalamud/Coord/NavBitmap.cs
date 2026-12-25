using System;
using System.Collections.Generic;
using System.Numerics;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Map;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Coord;

internal sealed class NavBitmap : INavigationGrid, INavigationTerrain
{
	internal readonly record struct DoorAnchor(int Cell, Vector3 Pos);

	private readonly byte[] _blocked;

	private readonly Func<int, int, bool> _cellFree;

	private readonly int _rowBytes;

	private readonly Vector3 _origin;

	private readonly float _pixelSize;

	private List<(Vector3 A, Vector3 B)>? _boundarySegments;

	internal FloorMapKey Key { get; }

	internal ushort[] RoomFlags { get; }

	internal int ClosedBoxes { get; }

	public List<(int Room, Vector3 Pos)> RoomAnchors { get; } = new List<(int, Vector3)>();

	internal List<DoorAnchor> OpenDoorAnchors { get; } = new List<DoorAnchor>();

	internal List<DoorAnchor> OpenCorridorMidpoints { get; } = new List<DoorAnchor>();

	internal List<PassageSearchPoint> PassageObservationPoints { get; } = new List<PassageSearchPoint>();

	public int Width { get; }

	public int Height { get; }

	public float PixelSize => _pixelSize;

	internal List<(Vector3 A, Vector3 B)> BoundarySegments => _boundarySegments ?? (_boundarySegments = BuildBoundarySegments());

	private List<(Vector3 A, Vector3 B)> BuildBoundarySegments()
	{
		List<(Vector3, Vector3)> list = new List<(Vector3, Vector3)>(1024);
		float num = _pixelSize * 0.5f;
		for (int i = 0; i < Height; i++)
		{
			for (int j = 0; j < Width; j++)
			{
				if (IsFree(j, i))
				{
					Vector3 vector = GridToWorld(j, i);
					if (!IsFree(j + 1, i))
					{
						list.Add((new Vector3(vector.X + num, vector.Y, vector.Z - num), new Vector3(vector.X + num, vector.Y, vector.Z + num)));
					}
					if (!IsFree(j - 1, i))
					{
						list.Add((new Vector3(vector.X - num, vector.Y, vector.Z - num), new Vector3(vector.X - num, vector.Y, vector.Z + num)));
					}
					if (!IsFree(j, i + 1))
					{
						list.Add((new Vector3(vector.X - num, vector.Y, vector.Z + num), new Vector3(vector.X + num, vector.Y, vector.Z + num)));
					}
					if (!IsFree(j, i - 1))
					{
						list.Add((new Vector3(vector.X - num, vector.Y, vector.Z - num), new Vector3(vector.X + num, vector.Y, vector.Z - num)));
					}
				}
			}
		}
		return list;
	}

	internal unsafe static NavBitmap Create(FloorMap map, InstanceContentDeepDungeon* dd)
	{
		ushort[] array = new ushort[25];
		for (int i = 0; i < array.Length; i++)
		{
			array[i] = (ushort)dd->MapData[i];
		}
		return new NavBitmap(map, map.Key, array);
	}

	internal NavBitmap(FloorMap map, FloorMapKey key, ushort[] flags)
	{
		Key = key;
		_cellFree = IsFree;
		Width = map.Width;
		Height = map.Height;
		_origin = map.Origin;
		_pixelSize = map.PixelSize;
		_rowBytes = map.RowBytes;
		_blocked = (byte[])map.Bits.Clone();
		RoomFlags = flags;
		for (int i = 0; i < RoomFlags.Length; i++)
		{
			if (RoomFlags[i] != 0)
			{
				Vector3? vector = map.Centers[i];
				if (vector.HasValue)
				{
					Vector3 valueOrDefault = vector.GetValueOrDefault();
					RoomAnchors.Add((i, valueOrDefault));
				}
			}
		}
		OpenDoorAnchors.AddRange(CollectOpenDoorAnchors(map.Doors, map.Centers, RoomFlags));
		OpenCorridorMidpoints.AddRange(CollectOpenCorridorMidpoints(map.Doors, map.Centers, RoomFlags));
		FloorMap.Door[] doors = map.Doors;
		for (int j = 0; j < doors.Length; j++)
		{
			FloorMap.Door door = doors[j];
			if ((RoomFlags[door.Cell] & door.Connection) == 0)
			{
				PaintDoor(door.Box);
				int closedBoxes = ClosedBoxes;
				ClosedBoxes = closedBoxes + 1;
			}
		}
		for (int k = 0; k < map.Doors.Length; k++)
		{
			FloorMap.Door door2 = map.Doors[k];
			if ((RoomFlags[door2.Cell] & door2.Connection) == 0)
			{
				continue;
			}
			Vector3? vector = map.Centers[door2.Cell];
			if (vector.HasValue)
			{
				Vector3 valueOrDefault2 = vector.GetValueOrDefault();
				Vector3 vector2 = new Vector3(door2.Box.M41, valueOrDefault2.Y, door2.Box.M43);
				if (Vector3.DistanceSquared(valueOrDefault2, vector2) >= 64f)
				{
					PassageObservationPoints.Add(new PassageSearchPoint(door2.Cell, vector2, k + 1));
				}
			}
		}
	}

	internal static List<DoorAnchor> CollectOpenDoorAnchors(
		FloorMap.Door[] doors,
		Vector3?[] centers,
		ushort[] roomFlags)
	{
		List<DoorAnchor> anchors = new List<DoorAnchor>();
		foreach (FloorMap.Door door in doors)
		{
			if ((roomFlags[door.Cell] & door.Connection) != 0 && centers[door.Cell].HasValue)
			{
				Vector3 center = centers[door.Cell]!.Value;
				anchors.Add(new DoorAnchor(
					door.Cell,
					new Vector3(door.Box.M41, center.Y, door.Box.M43)));
			}
		}
		return anchors;
	}

	internal static List<DoorAnchor> CollectOpenCorridorMidpoints(
		FloorMap.Door[] doors,
		Vector3?[] centers,
		ushort[] roomFlags)
	{
		const ushort connN = (ushort)InstanceContentDeepDungeon.RoomFlags.ConnectionN;
		const ushort connS = (ushort)InstanceContentDeepDungeon.RoomFlags.ConnectionS;
		const ushort connW = (ushort)InstanceContentDeepDungeon.RoomFlags.ConnectionW;
		const ushort connE = (ushort)InstanceContentDeepDungeon.RoomFlags.ConnectionE;
		List<DoorAnchor> midpoints = new List<DoorAnchor>();
		int limit = Math.Min(roomFlags.Length, Math.Min(centers.Length, 25));
		for (int a = 0; a < limit; a++)
		{
			if (!centers[a].HasValue)
			{
				continue;
			}
			int col = a % 5;
			int row = a / 5;
			if (col < 4 && a + 1 < limit
				&& (roomFlags[a] & connE) != 0
				&& (roomFlags[a + 1] & connW) != 0
				&& centers[a + 1].HasValue)
			{
				midpoints.Add(new DoorAnchor(a, ComputeCorridorMidpoint(doors, centers[a]!.Value, centers[a + 1]!.Value, a, connE, a + 1, connW)));
			}
			if (row < 4 && a + 5 < limit
				&& (roomFlags[a] & connS) != 0
				&& (roomFlags[a + 5] & connN) != 0
				&& centers[a + 5].HasValue)
			{
				midpoints.Add(new DoorAnchor(a, ComputeCorridorMidpoint(doors, centers[a]!.Value, centers[a + 5]!.Value, a, connS, a + 5, connN)));
			}
		}
		return midpoints;
	}

	private static Vector3 ComputeCorridorMidpoint(
		FloorMap.Door[] doors,
		Vector3 centerA,
		Vector3 centerB,
		int cellA,
		ushort connA,
		int cellB,
		ushort connB)
	{
		Vector3? doorA = null;
		Vector3? doorB = null;
		foreach (FloorMap.Door door in doors)
		{
			if (!doorA.HasValue && door.Cell == cellA && door.Connection == connA)
			{
				doorA = new Vector3(door.Box.M41, centerA.Y, door.Box.M43);
			}
			else if (!doorB.HasValue && door.Cell == cellB && door.Connection == connB)
			{
				doorB = new Vector3(door.Box.M41, centerB.Y, door.Box.M43);
			}
		}
		if (doorA.HasValue && doorB.HasValue)
		{
			return (doorA.Value + doorB.Value) * 0.5f;
		}
		return (centerA + centerB) * 0.5f;
	}

	internal unsafe bool Matches(FloorMapKey? key, InstanceContentDeepDungeon* dd)
	{
		if (key != Key)
		{
			return false;
		}
		for (int i = 0; i < RoomFlags.Length; i++)
		{
			ushort num = (ushort)dd->MapData[i];
			if (((RoomFlags[i] ^ num) & 0xF) != 0 || RoomFlags[i] == 0 != (num == 0))
			{
				return false;
			}
		}
		return true;
	}

	private void PaintDoor(Matrix4x4 box)
	{
		float num = FloorMap.Clearance.RasterPadding(_pixelSize);
		Vector2 vector = new Vector2(box.M11, box.M13);
		Vector2 vector2 = new Vector2(box.M31, box.M33);
		float num2 = MathF.Abs(vector.X * vector2.Y - vector.Y * vector2.X);
		if (!(num2 <= 1E-06f))
		{
			Vector2 vector3 = new Vector2(box.M21, box.M23);
			float num3 = 1f + (num * vector2.Length() + MathF.Abs(vector3.X * vector2.Y - vector3.Y * vector2.X)) / num2;
			float num4 = 1f + (num * vector.Length() + MathF.Abs(vector.X * vector3.Y - vector.Y * vector3.X)) / num2;
			box.M11 *= num3;
			box.M13 *= num3;
			box.M31 *= num4;
			box.M33 *= num4;
			PaintQuad(box);
		}
	}

	private void PaintQuad(Matrix4x4 m)
	{
		float m2 = m.M11;
		float m3 = m.M13;
		float m4 = m.M31;
		float m5 = m.M33;
		Span<Vector2> span = stackalloc Vector2[4];
		span[0] = new Vector2(m2 - m4 + m.M41, m3 - m5 + m.M43);
		span[1] = new Vector2(m2 + m4 + m.M41, m3 + m5 + m.M43);
		span[2] = new Vector2(0f - m2 + m4 + m.M41, 0f - m3 + m5 + m.M43);
		span[3] = new Vector2(0f - m2 - m4 + m.M41, 0f - m3 - m5 + m.M43);
		float num = span[0].X;
		float num2 = span[0].X;
		float num3 = span[0].Y;
		float num4 = span[0].Y;
		for (int i = 1; i < 4; i++)
		{
			num = Math.Min(num, span[i].X);
			num2 = Math.Max(num2, span[i].X);
			num3 = Math.Min(num3, span[i].Y);
			num4 = Math.Max(num4, span[i].Y);
		}
		int val = (int)((num - _origin.X) / _pixelSize);
		int val2 = (int)((num2 - _origin.X) / _pixelSize);
		int val3 = (int)((num3 - _origin.Z) / _pixelSize);
		int val4 = (int)((num4 - _origin.Z) / _pixelSize);
		for (int j = Math.Max(0, val3); j <= Math.Min(Height - 1, val4); j++)
		{
			for (int k = Math.Max(0, val); k <= Math.Min(Width - 1, val2); k++)
			{
				Vector3 vector = GridToWorld(k, j);
				bool flag = true;
				int? num5 = null;
				for (int l = 0; (l < 4) & flag; l++)
				{
					Vector2 vector2 = span[l];
					Vector2 vector3 = span[(l + 1) & 3];
					float num6 = (vector3.X - vector2.X) * (vector.Z - vector2.Y) - (vector3.Y - vector2.Y) * (vector.X - vector2.X);
					if (!(Math.Abs(num6) < 1E-06f))
					{
						int num7 = ((num6 > 0f) ? 1 : (-1));
						if (num5.HasValue && num7 != num5.Value)
						{
							flag = false;
						}
						else
						{
							num5 = num7;
						}
					}
				}
				if (flag)
				{
					_blocked[j * _rowBytes + (k >> 3)] |= (byte)(128 >> (k & 7));
				}
			}
		}
	}

	internal bool ContainsWorld(Vector3 p)
	{
		if (p.X >= _origin.X && p.Z >= _origin.Z && p.X < _origin.X + (float)Width * _pixelSize)
		{
			return p.Z < _origin.Z + (float)Height * _pixelSize;
		}
		return false;
	}

	public (int x, int y) WorldToGrid(Vector3 p)
	{
		return (x: (int)((p.X - _origin.X) / _pixelSize), y: (int)((p.Z - _origin.Z) / _pixelSize));
	}

	public Vector3 GridToWorld(int x, int y)
	{
		return new Vector3(_origin.X + ((float)x + 0.5f) * _pixelSize, 0f, _origin.Z + ((float)y + 0.5f) * _pixelSize);
	}

	public bool IsFree(int x, int y)
	{
		if (x >= 0 && y >= 0 && x < Width && y < Height)
		{
			return (_blocked[y * _rowBytes + (x >> 3)] & (128 >> (x & 7))) == 0;
		}
		return false;
	}

	public bool CanStand(Vector3 position)
	{
		return CanTraverse(position, position);
	}

	public bool CanTraverse(Vector3 from, Vector3 to)
	{
		return NavigationGridTraversal.CanTraverse(new Vector2(from.X, from.Z), new Vector2(to.X, to.Z), new Vector2(_origin.X, _origin.Z), _pixelSize, Width, Height, _cellFree);
	}

	internal List<(int Room, Vector3 Pos)> SampleCoverageAnchors(List<(int Room, Vector3 Pos)> roomCenters)
	{
		List<(int, Vector3)> list = new List<(int, Vector3)>(roomCenters);
		List<Vector3> list2 = new List<Vector3>(roomCenters.Count + 200);
		foreach (var roomCenter in roomCenters)
		{
			list2.Add(roomCenter.Pos);
		}
		int num = Math.Max(1, (int)(12f / _pixelSize / 4f));
		for (int i = 0; i < Height; i += num)
		{
			for (int j = 0; j < Width; j += num)
			{
				if (!IsFree(j, i))
				{
					continue;
				}
				Vector3 vector = GridToWorld(j, i);
				float num2 = float.MaxValue;
				for (int k = 0; k < list2.Count; k++)
				{
					Vector3 vector2 = list2[k] - vector;
					float num3 = vector2.X * vector2.X + vector2.Z * vector2.Z;
					if (num3 < num2)
					{
						num2 = num3;
					}
				}
				if (!(num2 > 144f))
				{
					continue;
				}
				int item = 0;
				float num4 = float.MaxValue;
				for (int l = 0; l < roomCenters.Count; l++)
				{
					Vector3 vector3 = roomCenters[l].Pos - vector;
					float num5 = vector3.X * vector3.X + vector3.Z * vector3.Z;
					if (num5 < num4)
					{
						num4 = num5;
						item = roomCenters[l].Room;
					}
				}
				list.Add((item, vector));
				list2.Add(vector);
			}
		}
		return list;
	}
}
