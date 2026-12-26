#nullable enable
// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-24.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
namespace DeepDungeon.Fsd.Core;

public static class FarmingDeathPolicy
{
	public static bool ShouldMarkFailure(FarmingPlan? plan, bool resultWindowOpen)
	{
		return plan != null
			&& (plan.Mode == FarmingMode.DeepProgression
				|| plan.Mode == FarmingMode.SpeedLeveling
				|| plan.Mode == FarmingMode.Hoard)
			&& resultWindowOpen;
	}
}
