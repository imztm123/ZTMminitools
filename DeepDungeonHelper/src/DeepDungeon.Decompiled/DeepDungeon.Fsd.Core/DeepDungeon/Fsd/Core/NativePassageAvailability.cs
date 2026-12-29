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

	// 16 is also seen during combat. It is only evidence to wait at a known lamp.
	public static bool IsPendingLamp(uint baseId, ushort state) => baseId == 2009507 && state == 16;

	public static bool IsRemoved(uint baseId, ushort sharedTimelineState)
	{
		if (baseId == 2009507)
		{
			return sharedTimelineState == 1024;
		}
		return false;
	}
}
