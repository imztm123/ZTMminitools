namespace DeepDungeon.Fsd.Core;

public static class Pt99TransitionPolicy
{
	public const uint ResultPortalBaseId = 2014940u;

	public const uint PassageBaseId = 2014756u;

	public static bool CanApproach(uint dungeonId, int floor, bool inCombat, bool passageOpen)
	{
		return (dungeonId == 4 && floor == 99 && !inCombat) & passageOpen;
	}

	public static bool OnPassageSide(float distanceToJumpPortal, float distanceToPassage)
	{
		if (distanceToJumpPortal > 30f)
		{
			return distanceToPassage < 30f;
		}
		return false;
	}
}
