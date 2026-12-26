#nullable enable
#nullable disable warnings
// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-24.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System.Collections.Generic;
using DeepDungeon.Fsd.Core;

namespace DeepDungeon.Fsd.Runtime;

public sealed class FarmingSettings
{
	public uint DungeonId { get; set; } = 4u;

	public FarmingMode Mode { get; set; }

	public int SpeedLevelingStartFloor { get; set; } = 1;

	public int HoardStartFloor { get; set; } = 21;

	public bool DeepProgressionEmergencyTakeoverEnabled { get; set; }

	public bool SpeedLevelingFixedPartyEnabled { get; set; }

	public FixedPartyRole SpeedLevelingFixedPartyRole { get; set; } = FixedPartyRole.Leader;

	public Dictionary<string, FarmingPreferences> Preferences { get; set; } = new Dictionary<string, FarmingPreferences>();

	public int NormalizeSpeedLevelingEntrance(uint dungeonId)
	{
		SpeedLevelingStartFloor = SpeedLevelingPolicy.NormalizeEntry(dungeonId, SpeedLevelingStartFloor);
		return SpeedLevelingStartFloor;
	}

	public void ResetSpeedLevelingEntranceOnDungeonChange()
	{
		SpeedLevelingStartFloor = 1;
	}

	public int NormalizeHoardEntrance(uint dungeonId)
	{
		HoardStartFloor = HoardEntryPolicy.NormalizeEntry(dungeonId, HoardStartFloor);
		return HoardStartFloor;
	}

	public void ResetHoardEntranceOnDungeonChange(uint dungeonId)
	{
		HoardStartFloor = HoardEntryPolicy.DefaultEntry(dungeonId);
	}

	public FarmingPreferences GetPreferences(FsdSettings legacy, FarmingMode? modeOverride = null)
	{
		FarmingMode farmingMode = modeOverride ?? Mode;
		string key = farmingMode switch
		{
			FarmingMode.Hoard => "Hoard:Create", 
			FarmingMode.Aetherpool => "Aetherpool:Prepared", 
			FarmingMode.HoardDiscovery => "HoardDiscovery:Prepared", 
			FarmingMode.SpeedLeveling => "SpeedLeveling:Create", 
			_ => "DeepProgression:Create", 
		};
		if (!Preferences.TryGetValue(key, out FarmingPreferences value))
		{
			value = new FarmingPreferences
			{
				OpenGold = (farmingMode == FarmingMode.SpeedLeveling || (farmingMode != FarmingMode.HoardDiscovery && legacy.NecromancerAutoOpenGoldChest)),
				OpenSilver = farmingMode switch
				{
					FarmingMode.SpeedLeveling => true, 
					FarmingMode.HoardDiscovery => false, 
					FarmingMode.Aetherpool => true, 
					_ => legacy.NecromancerAutoOpenSilverChest, 
				},
				OpenBronze = farmingMode switch
				{
					FarmingMode.SpeedLeveling => false, 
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
			bool value2 = farmingMode != FarmingMode.SpeedLeveling && farmingMode == FarmingMode.Hoard && legacy.NecromancerAutoBandedFarmEnabled;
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
