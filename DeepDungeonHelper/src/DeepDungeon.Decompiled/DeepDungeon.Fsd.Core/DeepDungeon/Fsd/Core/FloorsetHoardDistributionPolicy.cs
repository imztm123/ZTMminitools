namespace DeepDungeon.Fsd.Core;

public static class FloorsetHoardDistributionPolicy
{
	public const int MaxHoardsPerFloorset = 5;

	public const int AllSegmentsMask = 7;

	public static FloorsetHoardOpportunity Decide(in FloorsetHoardDistributionState state, byte floorNumber)
	{
		if (state.TotalHoardCount >= 5)
		{
			return FloorsetHoardOpportunity.Maxed;
		}
		int segmentBit = GetSegmentBit(floorNumber);
		if (segmentBit == 0 || (state.SatisfiedSegmentMask & segmentBit) == 0)
		{
			return FloorsetHoardOpportunity.Possible;
		}
		int num = CountBits(7 & ~state.SatisfiedSegmentMask);
		if (5 - state.TotalHoardCount > num)
		{
			return FloorsetHoardOpportunity.Possible;
		}
		return FloorsetHoardOpportunity.ExcludedByDistribution;
	}

	public static bool AllowsHoardPomander(FloorsetHoardOpportunity opportunity)
	{
		return opportunity == FloorsetHoardOpportunity.Possible;
	}

	public static int GetSegmentBit(byte floorNumber)
	{
		switch ((floorNumber - 1) % 10 + 1)
		{
		case 1:
		case 2:
		case 3:
			return 1;
		case 4:
		case 5:
		case 6:
			return 2;
		case 7:
		case 8:
		case 9:
			return 4;
		default:
			return 0;
		}
	}

	private static int CountBits(int value)
	{
		int num = 0;
		while (value != 0)
		{
			value &= value - 1;
			num++;
		}
		return num;
	}
}
