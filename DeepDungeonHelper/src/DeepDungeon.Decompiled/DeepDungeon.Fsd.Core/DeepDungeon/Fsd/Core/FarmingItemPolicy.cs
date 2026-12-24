#nullable enable
// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-24.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
namespace DeepDungeon.Fsd.Core;

public readonly record struct FarmingItemPolicy(CombatBuffUse CombatBuffs, bool EntryPassageIncense)
{
	public const float BossRefreshSeconds = 5f;

	public static FarmingItemPolicy For(FarmingMode? mode)
	{
		return mode switch
		{
			FarmingMode.DeepProgression => new FarmingItemPolicy(CombatBuffUse.ReserveForBoss, EntryPassageIncense: true), 
			FarmingMode.Aetherpool => new FarmingItemPolicy(CombatBuffUse.None, EntryPassageIncense: true), 
			FarmingMode.HoardDiscovery => new FarmingItemPolicy(CombatBuffUse.None, EntryPassageIncense: false), 
			FarmingMode.SpeedLeveling => new FarmingItemPolicy(CombatBuffUse.Eager, EntryPassageIncense: true), 
			_ => new FarmingItemPolicy(CombatBuffUse.Eager, EntryPassageIncense: true), 
		};
	}

	public bool AllowsCombatBuff(int stock, bool bossFloor, bool overcapRelief = false)
	{
		bool flag = stock > 0;
		if (flag)
		{
			flag = CombatBuffs switch
			{
				CombatBuffUse.Eager => true, 
				CombatBuffUse.ReserveForBoss => bossFloor | overcapRelief, 
				_ => false, 
			};
		}
		return flag;
	}

	public static bool NeedsBossRefresh(float remainingSeconds)
	{
		return remainingSeconds <= 5f;
	}

	public bool AllowsBossSerenity(int stock, bool bossFloor, float remainingSeconds, bool consumedOnFloor)
	{
		if (bossFloor && !consumedOnFloor && AllowsCombatBuff(stock, bossFloor))
		{
			return NeedsBossRefresh(remainingSeconds);
		}
		return false;
	}

	public bool AllowsEntryIncense(bool floorSetup, double secondsSinceReady)
	{
		if (EntryPassageIncense & floorSetup)
		{
			return secondsSinceReady <= 20.0;
		}
		return false;
	}
}
