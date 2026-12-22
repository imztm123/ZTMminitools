namespace DeepDungeon.Fsd.Runtime;

public static class DeepDungeonFloorClassifier
{
	public static DeepDungeonFloorKind Classify(uint dungeonId, int floor)
	{
		int num = ((dungeonId == 1) ? 200 : 100);
		if (dungeonId < 1 || dungeonId > 4 || floor < 1 || floor > num)
		{
			return DeepDungeonFloorKind.Unknown;
		}
		if (floor == num)
		{
			return DeepDungeonFloorKind.Result;
		}
		if (floor % 10 != 0 && ((dungeonId != 3 && dungeonId != 4) || floor != 99))
		{
			return DeepDungeonFloorKind.Mob;
		}
		return DeepDungeonFloorKind.Boss;
	}

	public static float? AutomaticYOffset(in DeepDungeonStateSnapshot state)
	{
		DeepDungeonStateSnapshot deepDungeonStateSnapshot = state;
		if (deepDungeonStateSnapshot.IsValid && !deepDungeonStateSnapshot.IsTransitioning)
		{
			if (deepDungeonStateSnapshot.IsInDeepDungeonTerritory)
			{
				if (deepDungeonStateSnapshot.IsInDuty)
				{
					switch (deepDungeonStateSnapshot.FloorKind)
					{
					case DeepDungeonFloorKind.Mob:
						return -7f;
					case DeepDungeonFloorKind.Boss:
					case DeepDungeonFloorKind.Result:
						return 0f;
					}
				}
				return null;
			}
			return 0f;
		}
		return null;
	}
}
