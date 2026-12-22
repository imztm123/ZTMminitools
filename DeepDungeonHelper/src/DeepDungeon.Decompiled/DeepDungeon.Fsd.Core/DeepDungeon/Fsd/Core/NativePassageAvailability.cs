namespace DeepDungeon.Fsd.Core;

public static class NativePassageAvailability
{
	public static bool IsAvailable(uint baseId, ushort sharedTimelineState)
	{
		if (baseId == 2009507)
		{
			return sharedTimelineState == 4;
		}
		return true;
	}

	public static bool IsRemoved(uint baseId, ushort sharedTimelineState)
	{
		if (baseId == 2009507)
		{
			return sharedTimelineState == 1024;
		}
		return false;
	}
}
