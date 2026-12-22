using System;

namespace DeepDungeon.Fsd.Core;

public readonly record struct CombatChaseRanges(float Approach, float Hold)
{
	public static CombatChaseRanges ForAction(float range)
	{
		if (!float.IsFinite(range) || !(range > 0f))
		{
			return new CombatChaseRanges(15f, 24f);
		}
		return new CombatChaseRanges(Math.Min(15f, Math.Max(0.1f, range - 0.5f)), Math.Min(24f, range));
	}
}
