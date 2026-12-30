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

	public bool FinishSelectedHoardCoffers { get; set; }

	public bool DeepProgressionEmergencyTakeoverEnabled { get; set; }

	public bool SummitRush { get; set; }
	public bool IsRush(FarmingMode mode) => SummitRush && mode == FarmingMode.DeepProgression;
	public bool AllowPalaceSilver(FarmingMode mode) => DungeonId == 1 && !TeamEnabled && mode == FarmingMode.DeepProgression;

	public bool TeamEnabled { get; set; }
	public FixedPartyRole SummitRole { get; set; }
	public FixedPartyRole TreasureRole { get; set; }

	public FixedPartyOptions PartyFor(FarmingMode mode) => mode switch
	{
		FarmingMode.SpeedLeveling => new(SpeedLevelingFixedPartyEnabled, SpeedLevelingFixedPartyRole),
		FarmingMode.DeepProgression when TeamEnabled => new(true, SummitRole),
		FarmingMode.Hoard when TeamEnabled => new(true, TreasureRole),
		_ => FixedPartyOptions.Disabled
	};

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

	public string PreferenceKey(FarmingMode farmingMode) => farmingMode switch
	{
		FarmingMode.Hoard => "Hoard:Create",
		FarmingMode.Aetherpool => "Aetherpool:Prepared",
		FarmingMode.HoardDiscovery => "HoardDiscovery:Prepared",
		FarmingMode.SpeedLeveling => "SpeedLeveling:Create",
		_ when TeamEnabled && IsRush(farmingMode) => "PartySummitRush:Create",
		_ when IsRush(farmingMode) && DungeonId == 1 => "SummitRush:Palace",
		_ when IsRush(farmingMode) => "SummitRush:Create",
		_ when AllowPalaceSilver(farmingMode) => "DeepProgression:Palace",
		_ => "DeepProgression:Create",
	};

	public FarmingPreferences GetPreferences(FsdSettings legacy, FarmingMode? modeOverride = null)
	{
		FarmingMode farmingMode = modeOverride ?? Mode;
		string key = PreferenceKey(farmingMode);
		if (!Preferences.TryGetValue(key, out FarmingPreferences value))
		{
			// Splitting the Palace chest defaults should preserve existing loop settings.
			FarmingPreferences prior = null;
			if (AllowPalaceSilver(farmingMode) && !IsRush(farmingMode))
				Preferences.TryGetValue("DeepProgression:Create", out prior);
			value = new FarmingPreferences
			{
				OpenGold = (farmingMode == FarmingMode.SpeedLeveling || (farmingMode != FarmingMode.HoardDiscovery && legacy.NecromancerAutoOpenGoldChest)),
				OpenSilver = farmingMode switch
				{
					FarmingMode.SpeedLeveling => true, 
					FarmingMode.HoardDiscovery => false, 
					FarmingMode.Aetherpool => true, 
					_ when AllowPalaceSilver(farmingMode) => false,
					_ => legacy.NecromancerAutoOpenSilverChest, 
				},
				OpenBronze = farmingMode switch
				{
					FarmingMode.SpeedLeveling => false, 
					FarmingMode.HoardDiscovery => false, 
					FarmingMode.Aetherpool => true, 
					_ => legacy.NecromancerAutoOpenBronzeChest, 
				},
				Cycles = prior?.Cycles ?? legacy.NecromancerFsdLoopCount,
				Infinite = prior?.Infinite ?? legacy.NecromancerFsdLoopInfinite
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
		FarmingTargets farmingTargets = FarmingTargetPolicy.Constrain(farmingMode, new FarmingTargets(value.BandedEnabled.Value, value.OpenGold, value.OpenSilver, value.OpenBronze), AllowPalaceSilver(farmingMode));
		value.BandedEnabled = farmingTargets.Hoard;
		value.OpenGold = farmingTargets.Gold;
		value.OpenSilver = farmingTargets.Silver;
		value.OpenBronze = farmingTargets.Bronze;
		return value;
	}
}
