#nullable enable
// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-24.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
namespace DeepDungeon.Fsd.Core;

public static class FarmingTargetPolicy
{
	public static bool LocksHoard(FarmingMode mode)
	{
		if (mode != FarmingMode.Aetherpool && mode != FarmingMode.HoardDiscovery)
		{
			return mode == FarmingMode.DeepProgression || mode == FarmingMode.SpeedLeveling;
		}
		return true;
	}

	public static bool LocksGold(FarmingMode mode)
	{
		if (mode == FarmingMode.SpeedLeveling)
		{
			return false;
		}
		return LocksHoard(mode);
	}

	public static bool LocksSilverBronze(FarmingMode mode)
	{
		if (mode == FarmingMode.SpeedLeveling)
		{
			return false;
		}
		if (mode != FarmingMode.HoardDiscovery)
		{
			return mode == FarmingMode.DeepProgression || mode == FarmingMode.SpeedLeveling;
		}
		return true;
	}

	public static FarmingTargets Constrain(FarmingMode mode, in FarmingTargets targets, bool allowPalaceSilver) =>
		allowPalaceSilver && mode == FarmingMode.DeepProgression
			? new(false, true, targets.Silver, false) : Constrain(mode, targets);

	public static FarmingTargets Constrain(FarmingMode mode, in FarmingTargets targets)
	{
		return mode switch
		{
			FarmingMode.Aetherpool => new FarmingTargets(Hoard: false, Gold: false, targets.Silver || !targets.Bronze, targets.Bronze), 
			FarmingMode.HoardDiscovery => new FarmingTargets(Hoard: true, Gold: false, Silver: false, Bronze: false), 
			FarmingMode.DeepProgression => new FarmingTargets(Hoard: false, Gold: true, Silver: true, Bronze: false), 
			FarmingMode.SpeedLeveling => new FarmingTargets(Hoard: false, Gold: targets.Gold, Silver: targets.Silver, Bronze: targets.Bronze), 
			_ => targets, 
		};
	}

	public static bool IsValid(FarmingMode mode, in FarmingTargets targets)
	{
		if (mode == FarmingMode.SpeedLeveling)
		{
			return !targets.Hoard;
		}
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
