using System;
using System.Numerics;

namespace NewFolder3;

internal static class YAxisPacketAdjustment
{
	public unsafe static bool TryAdjust(nint packet, bool instance, float delta, Vector3 playerPosition)
	{
		if (packet == 0 || !float.IsFinite(delta) || Math.Abs(delta) <= 0.0001f)
		{
			return false;
		}
		if (!instance)
		{
			Vector3* ptr = (Vector3*)(packet + 40);
			if (!IsPlausible(*ptr, playerPosition))
			{
				return false;
			}
			ptr->Y += Math.Clamp(delta, -15f, 15f);
			return true;
		}
		Vector3* ptr2 = (Vector3*)(packet + 44);
		Vector3* ptr3 = (Vector3*)(packet + 56);
		if (!IsPlausible(*ptr2, playerPosition))
		{
			return false;
		}
		bool flag = IsPlausible(*ptr3, playerPosition);
		ptr2->Y += Math.Clamp(delta, -15f, 15f);
		if (flag)
		{
			ptr3->Y = ptr2->Y;
		}
		return true;
	}

	private static bool IsPlausible(Vector3 position, Vector3 playerPosition)
	{
		if (float.IsFinite(position.X) && float.IsFinite(position.Y) && float.IsFinite(position.Z) && Math.Abs(position.X) < 100000f && Math.Abs(position.Y) < 100000f && Math.Abs(position.Z) < 100000f)
		{
			return Vector3.DistanceSquared(position, playerPosition) < 2500f;
		}
		return false;
	}
}
