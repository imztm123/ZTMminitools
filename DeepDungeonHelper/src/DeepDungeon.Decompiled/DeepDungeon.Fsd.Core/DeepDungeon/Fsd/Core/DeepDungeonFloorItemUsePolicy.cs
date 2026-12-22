namespace DeepDungeon.Fsd.Core;

public static class DeepDungeonFloorItemUsePolicy
{
	public const byte PomanderUseProhibitedBanId = 1;

	public const byte PtIncenseUseProhibitedBanId = 7;

	public static bool AllowsNextFloorEffect(uint slotIndex, bool nextFloorIsMob)
	{
		if (!nextFloorIsMob)
		{
			if (slotIndex != 4 && slotIndex != 5)
			{
				return slotIndex != 6;
			}
			return false;
		}
		return true;
	}

	public static bool CanUsePomanders(byte banId)
	{
		return banId != 1;
	}

	public static bool CanUsePtIncense(byte banId)
	{
		return banId != 7;
	}

	public static bool CanUseStones(uint dungeonId, byte banId)
	{
		return dungeonId switch
		{
			2u => banId != 5, 
			3u => banId != 6, 
			4u => CanUsePtIncense(banId), 
			_ => false, 
		};
	}
}
