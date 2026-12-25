#nullable enable
// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-24.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
namespace DeepDungeon.Fsd.Runtime;

public static class DeepDungeonBossPolicy
{
	public static bool UsesSpin(uint dungeonId, int floor)
	{
		if (DeepDungeonFloorClassifier.Classify(dungeonId, floor) == DeepDungeonFloorKind.Boss && (dungeonId == 1 || dungeonId == 2))
		{
			if (dungeonId == 2)
			{
				return floor != 30;
			}
			return true;
		}
		return false;
	}

	public static bool UsesSpin(uint dungeonId, int floor, DeepDungeon.Fsd.Core.FarmingMode? mode)
	{
		if (mode == DeepDungeon.Fsd.Core.FarmingMode.SpeedLeveling || mode == DeepDungeon.Fsd.Core.FarmingMode.Hoard)
		{
			return false;
		}
		return UsesSpin(dungeonId, floor);
	}
}
