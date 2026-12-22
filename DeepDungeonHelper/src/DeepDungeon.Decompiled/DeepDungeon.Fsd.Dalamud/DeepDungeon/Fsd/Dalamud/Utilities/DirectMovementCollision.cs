using System;
using System.Numerics;
using FFXIVClientStructs.FFXIV.Client.System.Framework;
using FFXIVClientStructs.FFXIV.Common.Component.BGCollision;

namespace DeepDungeon.Fsd.Dalamud.Utilities;

public static class DirectMovementCollision
{
	public static Vector3 LastBlockedPoint { get; private set; }

	public static Vector3 LastBlockedNormal { get; private set; }

	public unsafe static bool Ray(Vector3 origin, Vector3 direction, float distance, out RaycastHit hit)
	{
		hit = default;
		Framework* ptr = Framework.Instance();
		if (ptr == null || ptr->BGCollisionModule == null)
		{
			return false;
		}
		int* flags = stackalloc int[4] { 8192, 0, 8192, 0 };
		fixed (RaycastHit* hitInfo = &hit)
		{
			return ptr->BGCollisionModule->RaycastMaterialFilter(hitInfo, &origin, &direction, distance, 1, flags);
		}
	}

	public static bool Floor(Vector3 seed, out Vector3 floor, float rise = 0.6f, float drop = 4f)
	{
		floor = default;
		if (!Ray(seed + Vector3.UnitY * rise, -Vector3.UnitY, rise + drop, out var hit))
		{
			return false;
		}
		floor = hit.Point;
		return float.IsFinite(floor.Y);
	}

	public static bool FootPathClear(Vector3 from, Vector3 to)
	{
		Vector3 vector = to - from;
		float num = vector.Length();
		if (num < 0.0001f)
		{
			return true;
		}
		Vector3 direction = vector / num;
		return !Blocks(from + Vector3.UnitY * 0.2f, direction, num);
	}

	public static bool FloorContact(Vector3 position)
	{
		if (!Floor(position, out var floor, 0.15f, 0.25f))
		{
			return false;
		}
		float num = position.Y - floor.Y;
		if (num >= -0.12f)
		{
			return num <= 0.025f;
		}
		return false;
	}

	public static bool WalkConnector(Vector3 from, Vector3 to, float margin = 0.18f)
	{
		Vector3 vector = to - from;
		float num = vector.Length();
		int num2 = Math.Max(1, (int)MathF.Ceiling(num / 0.15f));
		Vector3 vector2 = new Vector3(0f - vector.Z, 0f, vector.X);
		if (vector2.LengthSquared() > 0.0001f)
		{
			vector2 = Vector3.Normalize(vector2) * margin;
		}
		Vector3 vector3 = from;
		for (int i = 0; i <= num2; i++)
		{
			Vector3 seed = Vector3.Lerp(from, to, (float)i / (float)num2);
			if (!Floor(seed, out var floor, 0.35f, 0.4f) || MathF.Abs(floor.Y - seed.Y) > 0.3f)
			{
				return false;
			}
			if (i > 0 && !FootPathClear(vector3, floor))
			{
				return false;
			}
			for (int j = -1; j <= 1; j += 2)
			{
				if (!Floor(floor + vector2 * j, out var floor2, 0.2f, 0.35f) || MathF.Abs(floor2.Y - floor.Y) > 0.25f)
				{
					return false;
				}
			}
			vector3 = floor;
		}
		return true;
	}

	private static bool Blocks(Vector3 origin, Vector3 direction, float length)
	{
		if (!Ray(origin, direction, length, out var hit))
		{
			return false;
		}
		if (hit.Normal.LengthSquared() < 0.001f && Floor(hit.Point, out var floor, 0.1f, 0.15f) && MathF.Abs(floor.Y - hit.Point.Y) < 0.02f)
		{
			return false;
		}
		if (hit.Normal.Y > 0.64f || (hit.Normal.LengthSquared() > 0.001f && Vector3.Dot(hit.Normal, direction) >= -0.001f))
		{
			return false;
		}
		LastBlockedPoint = hit.Point;
		LastBlockedNormal = hit.Normal;
		return true;
	}
}
