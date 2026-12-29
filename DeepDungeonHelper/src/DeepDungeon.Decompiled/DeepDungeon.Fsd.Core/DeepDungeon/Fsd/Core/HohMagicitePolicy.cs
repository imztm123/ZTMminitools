#nullable enable
// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-24.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
namespace DeepDungeon.Fsd.Core;

public static class HohMagicitePolicy
{
	public static bool ShouldUse(int floor, bool overflow, bool alreadyUsedThisFloor, FarmingMode? mode = null)
	{
		if (mode == FarmingMode.HoardDiscovery) return false;
		if (floor > 0 && floor < 100 && floor % 10 != 0)
		{
			if (mode == FarmingMode.SpeedLeveling && !overflow)
			{
				return !alreadyUsedThisFloor;
			}
			if (!overflow)
			{
				if (floor > 90)
				{
					return !alreadyUsedThisFloor;
				}
				return false;
			}
			return true;
		}
		return false;
	}
}
