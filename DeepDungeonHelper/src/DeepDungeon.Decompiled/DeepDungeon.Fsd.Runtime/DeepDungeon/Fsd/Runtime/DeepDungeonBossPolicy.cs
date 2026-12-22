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
}
