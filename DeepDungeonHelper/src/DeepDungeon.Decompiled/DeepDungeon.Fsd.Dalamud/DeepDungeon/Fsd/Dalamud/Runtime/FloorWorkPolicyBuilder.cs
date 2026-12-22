using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Runtime;

namespace DeepDungeon.Fsd.Dalamud.Runtime;

internal static class FloorWorkPolicyBuilder
{
	internal static FloorWorkPolicy Build(FarmingPlan? plan, RunOptions options)
	{
		FarmingMode farmingMode = plan?.Mode ?? FarmingMode.Hoard;
		bool flag = farmingMode == FarmingMode.Aetherpool || options.HarvestChestsRequired;
		bool flag2 = farmingMode == FarmingMode.HoardDiscovery || options.DiscoveryOnly;
		bool searchHoard = options.BandedEnabled && !flag && farmingMode != FarmingMode.DeepProgression;
		bool openGold = !flag2 && options.OpenGold;
		bool openSilver = !flag2 && options.OpenSilver;
		bool openBronze = !flag2 && options.OpenBronze;
		return new FloorWorkPolicy(searchHoard, flag2, flag, openGold, openSilver, openBronze);
	}
}
