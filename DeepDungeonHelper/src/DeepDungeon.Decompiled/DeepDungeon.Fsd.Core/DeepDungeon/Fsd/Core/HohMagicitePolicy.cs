namespace DeepDungeon.Fsd.Core;

public static class HohMagicitePolicy
{
	public static bool ShouldUse(int floor, bool overflow, bool alreadyUsedThisFloor)
	{
		if (floor > 0 && floor < 100 && floor % 10 != 0)
		{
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
