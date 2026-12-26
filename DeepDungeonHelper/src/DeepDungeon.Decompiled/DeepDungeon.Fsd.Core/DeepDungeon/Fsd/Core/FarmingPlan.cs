#nullable enable
// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-24.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;

namespace DeepDungeon.Fsd.Core;

public sealed record FarmingPlan(FarmingMode Mode, SaveUse SaveUse, int StartFloor, int TargetCycles, bool Infinite, bool BandedEnabled, bool OpenGold, bool OpenSilver, bool OpenBronze)
{
	public string DisplayName => Mode switch
	{
		FarmingMode.Hoard => "挖宝藏", 
		FarmingMode.Aetherpool => "强化／陶片", 
		FarmingMode.HoardDiscovery => "宝藏发现成就", 
		FarmingMode.SpeedLeveling => "速刷练级", 
		_ => "死灵术士", 
	};

	public uint DungeonId { get; init; } = 4u;

	public FixedPartyOptions FixedParty { get; init; } = FixedPartyOptions.Disabled;

	public bool IsEurekaOrthos => EurekaOrthosPolicy.IsEurekaOrthos(DungeonId);

	public int MaxFloor
	{
		get
		{
			if (DungeonId != 1)
			{
				return 100;
			}
			return 200;
		}
	}

	public int TerminalEntryFloor => MaxFloor - 9;

	public int? StopAfterFloor { get; init; }

	public bool HoldOnFailure { get; init; }

	public bool HoldAfterClear { get; init; }

	public bool EmergencyTakeover { get; init; }

	public bool StopsForTerminalReview
	{
		get
		{
			if (Mode == FarmingMode.DeepProgression)
			{
				return StopAfterFloor == MaxFloor;
			}
			return false;
		}
	}

	public bool ReusesSave
	{
		get
		{
			FarmingMode mode = Mode;
			return mode == FarmingMode.Aetherpool || mode == FarmingMode.HoardDiscovery;
		}
	}

	public bool ShowsDetailedMap
	{
		get
		{
			if (DungeonId == 4u && Mode == FarmingMode.Hoard)
			{
				return BandedEnabled;
			}
			return false;
		}
	}

	public string CycleUnit
	{
		get
		{
			if (Mode != FarmingMode.DeepProgression)
			{
				if (Mode == FarmingMode.SpeedLeveling)
				{
					return "速刷轮数";
				}
				if (Mode != FarmingMode.Hoard)
				{
					return "采集轮数";
				}
				return "挖宝轮数";
			}
			return "登顶次数";
		}
	}

	public static bool TryCreate(FarmingMode mode, SaveUse saveUse, int startFloor, int cycles, bool infinite, bool hoard, bool gold, bool silver, bool bronze, out FarmingPlan? plan, out string error, uint dungeonId = 4u)
	{
		plan = null;
		bool flag = (dungeonId == 1 || dungeonId == 2 || EurekaOrthosPolicy.IsEurekaOrthos(dungeonId) || dungeonId == 4) && startFloor == 1;
		object obj;
		if (!Enum.IsDefined(mode) || !Enum.IsDefined(saveUse))
		{
			obj = "未知玩法或存档用途。";
		}
		else if (dungeonId != 1 && dungeonId != 2 && !EurekaOrthosPolicy.IsEurekaOrthos(dungeonId) && dungeonId != 4)
		{
			obj = "不支援此地宫。";
		}
		else if (dungeonId != 4 && mode != FarmingMode.DeepProgression && mode != FarmingMode.SpeedLeveling && mode != FarmingMode.Hoard && mode != FarmingMode.HoardDiscovery)
		{
			obj = "此地宫目前只支援挖宝、宝藏发现成就、死灵术士与速刷练级模式。";
		}
		else if (mode == FarmingMode.SpeedLeveling && saveUse != SaveUse.Create)
		{
			obj = "速刷练级只使用空槽位新建存档。";
		}
		else if (mode == FarmingMode.SpeedLeveling && !SpeedLevelingPolicy.IsValidEntry(dungeonId, startFloor))
		{
			obj = "速刷练级入口层段与地宫设定不符。";
		}
		else if (cycles < 1)
		{
			obj = "循环次数必须至少为 1。";
		}
		else if (mode == FarmingMode.Hoard && saveUse != SaveUse.Create)
		{
			obj = "固定层段模式只使用空槽位新建存档，不接受既有存档。";
		}
		else if ((mode == FarmingMode.Aetherpool || mode == FarmingMode.HoardDiscovery) && saveUse != SaveUse.Prepared)
		{
			obj = "此玩法需要唯一的准备存档。";
		}
		else if (mode == FarmingMode.Aetherpool && !silver && !bronze)
		{
			obj = "强化／陶片玩法至少选择银箱或铜箱。";
		}
		else if (FarmingTargetPolicy.IsValid(mode, new FarmingTargets(hoard, gold, silver, bronze)))
		{
			if (mode == FarmingMode.DeepProgression && (saveUse != SaveUse.Create || !flag))
			{
				obj = "深层攻略起点与地宫设定不符。";
			}
			else
			{
				obj = ((mode == FarmingMode.Hoard && saveUse == SaveUse.Create && !HoardEntryPolicy.IsValidEntry(dungeonId, startFloor))
					? (dungeonId == 4u ? "目前固定层段挖宝支援 PT 21–30、31–40、71–80。" : "此挖宝入口层段与地宫设定不符。")
					: string.Empty);
			}
		}
		else
		{
			obj = "此模式的宝藏／宝箱选项不相容。";
		}
		error = (string)obj;
		if (error.Length != 0)
		{
			return false;
		}
		plan = new FarmingPlan(mode, saveUse, (saveUse != SaveUse.Prepared) ? startFloor : 0, cycles, infinite, hoard, gold, silver, bronze)
		{
			DungeonId = dungeonId
		};
		return true;
	}
}
