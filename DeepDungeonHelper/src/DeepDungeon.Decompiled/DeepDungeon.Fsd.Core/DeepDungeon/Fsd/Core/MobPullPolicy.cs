#nullable enable
using System;
using System.Linq;
// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-24.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
namespace DeepDungeon.Fsd.Core;

public static class MobPullPolicy
{
	private static readonly string[] EurekaOrthosExcludedNames = { "美拉西迪亚复制体", "亚灵智慧之灵", "拉米亚女王", "美拉西迪亞複製體", "亞靈智慧之靈", "拉米亞女王" };

    // Keep these ranged enemies at lethal pull risk. This is separate from
    // the actual ranged threat catalogue and the immediate self-defence list.
    public static bool OrthosHighRiskRanged(uint id,string? name=null) =>
        id is 12216 or 12232 or 12235 || (id==0 && name?.Trim() is
            "正统冥鬼之眼" or "正統冥鬼之眼" or "正统浮游炮主板" or "正統浮游炮主板" or "正统杜尔迦" or "正統杜爾迦");

	// The quota fallback may relax ordinary avoid lists, but must not
    // initiate a fight with a dread beast to open the passage.
    public static bool QuotaEligible(uint dungeon,uint nameId) =>
        dungeon!=3 || nameId is not (12322 or 12323 or 12324);

	public static bool IsEurekaOrthosExcludedName(string? name)
	{
		if (string.IsNullOrWhiteSpace(name))
		{
			return false;
		}
		string trimmed = name.Trim();
		return EurekaOrthosExcludedNames.Any(excluded => string.Equals(excluded, trimmed, StringComparison.Ordinal));
	}

	// 得到宽恕的怀疑：avoid initiating in every mode, but prioritize it once engaged.
	public static bool IsForgivenDoubt(uint dungeonId, int floor, uint nameId) =>
		dungeonId == 4u && floor is >= 71 and <= 80 && nameId == 14200u;

	// Ranged auto-attacks reach even a lowered player. Keep the existing aggro
    // and quota fallback paths, but avoid a fresh pull while potions are sealed.
    public static bool AvoidUnhealableDrone(uint dungeon, int floor, uint nameId, bool noItems) =>
        dungeon == 3 && floor is >= 91 and <= 98 && nameId == 12223 && noItems;

	public static bool CanInitiate(FarmingMode? mode, uint dungeonId, int floor, uint nameId, string? name = null)
	{
		// Apply before mode-specific filters. These are BNpcName IDs, independent of UI language.
		if (IsForgivenDoubt(dungeonId, floor, nameId)
			|| (dungeonId == 4 && (nameId == 14204 || name?.Trim() is "交错路卡玛" or "交錯路卡瑪")) // 交错路卡玛
			|| (dungeonId == 3 && (OrthosHighRiskRanged(nameId,name) || nameId is 12212 or 12218 or 12322 or 12323 or 12324
				|| name?.Trim() is "正统百目妖" or "正统卡托布莱帕斯" or "正统卡托步莱帕斯" or "正統百目妖" or "正統卡托布萊帕斯" or "正統卡托步萊帕斯")))
			return false;
		if (dungeonId == 3u && mode == FarmingMode.Hoard && IsEurekaOrthosExcludedName(name))
		{
			return false;
		}
		if (mode != FarmingMode.DeepProgression && mode != FarmingMode.SpeedLeveling)
		{
			return true;
		}
		return dungeonId switch
		{
			3u when IsEurekaOrthosExcludedName(name) => false,
			1u => !IsPotdHighRisk(floor, nameId), 
			2u => nameId != 7584, 
			4u => !IsPtHighRisk(floor, nameId), 
			_ => true, 
		};
	}

	private static bool IsPotdHighRisk(int floor, uint nameId)
	{
		if (nameId != 5464 && (floor < 41 || floor > 50 || nameId != 5026) && (floor < 71 || floor > 80 || nameId != 5331) && (floor < 81 || floor > 90 || nameId != 5338) && (floor < 111 || floor > 115 || nameId != 5375) && (floor < 141 || floor > 145 || nameId != 5412) && (floor < 176 || nameId != 5459))
		{
			if (floor >= 181)
			{
				return nameId == 5469;
			}
			return false;
		}
		return true;
	}

	private static bool IsPtHighRisk(int floor, uint nameId)
	{
		if (floor < 61 || floor > 69 || nameId != 14179)
		{
			if (floor >= 71 && floor <= 79)
			{
				return nameId == 14194;
			}
			return false;
		}
		return true;
	}
}
