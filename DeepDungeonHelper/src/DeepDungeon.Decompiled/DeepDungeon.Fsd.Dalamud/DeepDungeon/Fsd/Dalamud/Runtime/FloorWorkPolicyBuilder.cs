#nullable enable
// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-24.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Runtime;

namespace DeepDungeon.Fsd.Dalamud.Runtime;

internal static class FloorWorkPolicyBuilder
{
	internal static FloorWorkPolicy Build(FarmingPlan? plan, RunOptions options, bool finishSelectedHoardCoffers = false)
	{
		if (plan?.IsTeam == true)
		{
			if (plan.Target!=null && plan.Mode==FarmingMode.SpeedLeveling)
                return new(false,false,false,!plan.TeamMember && options.OpenGold,
                    !plan.TeamMember && options.OpenSilver,!plan.TeamMember && options.OpenBronze,false);
			if (plan.Mode == FarmingMode.Hoard)
				return plan.TeamMember
					? new(false, false, true, true, true, true, false, plan.MemberIndex, plan.MemberCount)
					: new(true, false, false, false, false, false, false, TreasureLeader: true);
			return new FloorWorkPolicy(false, false, false, !plan.TeamMember, !plan.TeamMember, false, false)
                { CollectRevealed = !plan.TeamMember, ResumeGold = !plan.TeamMember && plan.Mode == FarmingMode.DeepProgression };
		}
		FarmingMode farmingMode = plan?.Mode ?? FarmingMode.Hoard;
		bool discoveryOnly = farmingMode == FarmingMode.HoardDiscovery || options.DiscoveryOnly;
		bool openGold = !discoveryOnly && options.OpenGold;
		bool openSilver = !discoveryOnly && options.OpenSilver;
		bool openBronze = !discoveryOnly && options.OpenBronze;
		bool speedLevelingHarvestChests = farmingMode == FarmingMode.SpeedLeveling && (openGold || openSilver || openBronze);
		bool harvestChests = farmingMode == FarmingMode.Aetherpool || options.HarvestChestsRequired || speedLevelingHarvestChests;
		bool searchHoard = options.BandedEnabled && !harvestChests && farmingMode != FarmingMode.DeepProgression && farmingMode != FarmingMode.SpeedLeveling;
		// Sweep is additive. Inferring SearchHoard after enabling harvest would
		// drop the Intuition and buried treasure work on exactly these floors.
		bool sweep = finishSelectedHoardCoffers && plan?.Mode == FarmingMode.Hoard && !discoveryOnly &&
			(openGold || openSilver || openBronze);
		bool allowBandedOnHarvest = farmingMode != FarmingMode.SpeedLeveling && (!sweep || options.BandedEnabled);
		harvestChests |= sweep;
		return new FloorWorkPolicy(searchHoard, discoveryOnly, harvestChests, openGold, openSilver, openBronze, allowBandedOnHarvest)
        {
            CollectRevealed = plan != null && !discoveryOnly && farmingMode != FarmingMode.Hoard,
            ResumeGold = openGold && farmingMode == FarmingMode.DeepProgression
        };
	}
}
