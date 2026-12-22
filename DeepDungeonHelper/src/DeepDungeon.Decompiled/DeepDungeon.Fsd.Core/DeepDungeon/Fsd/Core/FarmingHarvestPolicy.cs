namespace DeepDungeon.Fsd.Core;

public static class FarmingHarvestPolicy
{
	public static bool ShouldLeave(bool chestWorkComplete, bool canUsePassageItem, bool passageItemPending, bool passageItemConfirmed)
	{
		if (chestWorkComplete && !canUsePassageItem && !passageItemPending)
		{
			return !passageItemConfirmed;
		}
		return false;
	}
}
