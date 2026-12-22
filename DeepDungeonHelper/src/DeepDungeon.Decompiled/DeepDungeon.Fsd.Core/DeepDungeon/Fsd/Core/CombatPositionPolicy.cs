using System;
using System.Numerics;

namespace DeepDungeon.Fsd.Core;

public static class CombatPositionPolicy
{
	public static readonly TimeSpan AttemptLimit = TimeSpan.FromSeconds(30L);

	public static readonly TimeSpan UnknownNoProgressLimit = TimeSpan.FromSeconds(15L);

	public static float DefaultAttackRange(uint job)
	{
		switch (job)
		{
		case 0u:
		case 1u:
		case 2u:
		case 3u:
		case 4u:
		case 19u:
		case 20u:
		case 21u:
		case 22u:
		case 29u:
		case 30u:
		case 32u:
		case 34u:
		case 37u:
		case 39u:
		case 41u:
			return 3f;
		default:
			return 25f;
		}
	}

	public static bool IsFinite(Vector3 point)
	{
		if (float.IsFinite(point.X) && float.IsFinite(point.Y))
		{
			return float.IsFinite(point.Z);
		}
		return false;
	}

	public static bool WithinRange(Vector3 position, Vector3 target, float actionRange, float yOffset, float margin)
	{
		if (!IsFinite(position) || !IsFinite(target) || !float.IsFinite(actionRange) || actionRange <= 0f)
		{
			return false;
		}
		float num = actionRange - margin;
		Vector3 value = position + new Vector3(0f, yOffset, 0f);
		if (float.IsFinite(num) && num > 0f)
		{
			return Vector3.DistanceSquared(value, target) <= num * num;
		}
		return false;
	}
}
