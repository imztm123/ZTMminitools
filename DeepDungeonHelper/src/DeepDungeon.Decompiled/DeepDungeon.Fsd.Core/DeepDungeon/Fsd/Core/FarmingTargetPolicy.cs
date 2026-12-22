namespace DeepDungeon.Fsd.Core;

public static class FarmingTargetPolicy
{
	public static bool LocksHoard(FarmingMode mode)
	{
		if (mode != FarmingMode.Aetherpool && mode != FarmingMode.HoardDiscovery)
		{
			return mode == FarmingMode.DeepProgression;
		}
		return true;
	}

	public static bool LocksGold(FarmingMode mode)
	{
		return LocksHoard(mode);
	}

	public static bool LocksSilverBronze(FarmingMode mode)
	{
		if (mode != FarmingMode.HoardDiscovery)
		{
			return mode == FarmingMode.DeepProgression;
		}
		return true;
	}

	public static FarmingTargets Constrain(FarmingMode mode, in FarmingTargets targets)
	{
		return mode switch
		{
			FarmingMode.Aetherpool => new FarmingTargets(Hoard: false, Gold: false, targets.Silver || !targets.Bronze, targets.Bronze), 
			FarmingMode.HoardDiscovery => new FarmingTargets(Hoard: true, Gold: false, Silver: false, Bronze: false), 
			FarmingMode.DeepProgression => new FarmingTargets(Hoard: false, Gold: true, Silver: true, Bronze: false), 
			_ => targets, 
		};
	}

	public static bool IsValid(FarmingMode mode, in FarmingTargets targets)
	{
		if (targets == Constrain(mode, in targets))
		{
			if (mode == FarmingMode.Aetherpool && !targets.Silver)
			{
				return targets.Bronze;
			}
			return true;
		}
		return false;
	}
}
