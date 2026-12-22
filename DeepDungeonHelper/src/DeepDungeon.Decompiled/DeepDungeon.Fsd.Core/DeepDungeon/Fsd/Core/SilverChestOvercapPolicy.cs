namespace DeepDungeon.Fsd.Core;

public static class SilverChestOvercapPolicy
{
	public static SilverChestOvercapDecision Decide(int sharedIncenseCount, bool serenityAvailable, bool incenseAllowed)
	{
		if (sharedIncenseCount < 3)
		{
			return SilverChestOvercapDecision.RetryChest;
		}
		if (!(serenityAvailable & incenseAllowed))
		{
			return SilverChestOvercapDecision.SkipChest;
		}
		return SilverChestOvercapDecision.UseSerenityIncense;
	}
}
