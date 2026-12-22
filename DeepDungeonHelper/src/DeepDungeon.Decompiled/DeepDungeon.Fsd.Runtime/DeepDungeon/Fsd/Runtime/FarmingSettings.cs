using System.Collections.Generic;
using DeepDungeon.Fsd.Core;

namespace DeepDungeon.Fsd.Runtime;

public sealed class FarmingSettings
{
	public uint DungeonId { get; set; } = 4u;

	public FarmingMode Mode { get; set; }

	public Dictionary<string, FarmingPreferences> Preferences { get; set; } = new Dictionary<string, FarmingPreferences>();

	public FarmingPreferences GetPreferences(FsdSettings legacy, FarmingMode? modeOverride = null)
	{
		FarmingMode farmingMode = modeOverride ?? Mode;
		string key = farmingMode switch
		{
			FarmingMode.Hoard => "Hoard:Create", 
			FarmingMode.Aetherpool => "Aetherpool:Prepared", 
			FarmingMode.HoardDiscovery => "HoardDiscovery:Prepared", 
			_ => "DeepProgression:Create", 
		};
		if (!Preferences.TryGetValue(key, out FarmingPreferences value))
		{
			value = new FarmingPreferences
			{
				OpenGold = (farmingMode != FarmingMode.HoardDiscovery && legacy.NecromancerAutoOpenGoldChest),
				OpenSilver = farmingMode switch
				{
					FarmingMode.HoardDiscovery => false, 
					FarmingMode.Aetherpool => true, 
					_ => legacy.NecromancerAutoOpenSilverChest, 
				},
				OpenBronze = farmingMode switch
				{
					FarmingMode.HoardDiscovery => false, 
					FarmingMode.Aetherpool => true, 
					_ => legacy.NecromancerAutoOpenBronzeChest, 
				},
				Cycles = legacy.NecromancerFsdLoopCount,
				Infinite = legacy.NecromancerFsdLoopInfinite
			};
			Preferences.Add(key, value);
		}
		FarmingPreferences farmingPreferences = value;
		bool? bandedEnabled = farmingPreferences.BandedEnabled;
		_ = bandedEnabled == true;
		if (!bandedEnabled.HasValue)
		{
			bool value2 = farmingMode == FarmingMode.Hoard && legacy.NecromancerAutoBandedFarmEnabled;
			bool? bandedEnabled2 = value2;
			farmingPreferences.BandedEnabled = bandedEnabled2;
		}
		FarmingTargets farmingTargets = FarmingTargetPolicy.Constrain(farmingMode, new FarmingTargets(value.BandedEnabled.Value, value.OpenGold, value.OpenSilver, value.OpenBronze));
		value.BandedEnabled = farmingTargets.Hoard;
		value.OpenGold = farmingTargets.Gold;
		value.OpenSilver = farmingTargets.Silver;
		value.OpenBronze = farmingTargets.Bronze;
		return value;
	}
}
