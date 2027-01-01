#nullable enable
// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-26.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using DeepDungeon.Fsd.Core;

namespace DeepDungeon.Fsd.Runtime;

public readonly record struct ProgressionPauseValidationResult(
	bool IsCompatible,
	IReadOnlyList<string> Mismatches,
	string ErrorMessage)
{
	public static ProgressionPauseValidationResult Compatible { get; } =
		new ProgressionPauseValidationResult(true, Array.Empty<string>(), string.Empty);
}

/// <summary>
/// Cross-version compatibility validator for DeepProgression pause checkpoints.
/// Compares only the core resume dimensions (dungeon, mode, start floor, cycle settings,
/// and constrained chest targets) so newly added or unrelated FsdSettings/FarmingSettings
/// properties never break existing pause checkpoints after plugin updates.
/// </summary>
public static class ProgressionPauseResumePolicy
{
	public static string ComputeCoreFingerprint(FarmingPlan plan)
	{
		if (plan == null)
		{
			throw new ArgumentNullException(nameof(plan));
		}
		FarmingTargets constrained = FarmingTargetPolicy.Constrain(
			plan.Mode,
			new FarmingTargets(plan.BandedEnabled, plan.OpenGold, plan.OpenSilver, plan.OpenBronze), plan.AllowPalaceSilver);
		string canonical = string.Create(
			CultureInfo.InvariantCulture,
			$"v2|d={plan.DungeonId}|m={(int)plan.Mode}|u={(int)plan.SaveUse}|s={plan.StartFloor}|c={plan.TargetCycles}|inf={(plan.Infinite ? 1 : 0)}|h={(constrained.Hoard ? 1 : 0)}|g={(constrained.Gold ? 1 : 0)}|sv={(constrained.Silver ? 1 : 0)}|b={(constrained.Bronze ? 1 : 0)}");
		if (plan.ClimbSeries) canonical += $"|climbs={plan.ClimbsDone}|rush={plan.SummitRush}|keep={plan.PreservedClimbSlot}";
        if (plan.IsTeam)
			canonical += $"|team={plan.TeamRoster}|role={(int)plan.FixedParty.Role}";
		return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
	}

	public static ProgressionPauseValidationResult Validate(FarmingPlan pausedPlan, FsdSettings currentSettings)
	{
		if (pausedPlan == null)
		{
			throw new ArgumentNullException(nameof(pausedPlan));
		}
		if (currentSettings == null)
		{
			throw new ArgumentNullException(nameof(currentSettings));
		}

		FarmingSettings farming = currentSettings.Farming ?? new FarmingSettings();
		uint rawDungeonId = farming.DungeonId;
		uint currentDungeonId = (rawDungeonId == 1u || rawDungeonId == 2u || EurekaOrthosPolicy.IsEurekaOrthos(rawDungeonId))
			? rawDungeonId
			: 4u;
		FarmingMode currentMode = farming.Mode;

		List<string> mismatches = new List<string>();
		if (currentDungeonId != pausedPlan.DungeonId)
		{
			mismatches.Add($"地宫（暂停时：{FormatDungeon(pausedPlan.DungeonId)}，当前：{FormatDungeon(currentDungeonId)}）");
		}
		if (pausedPlan.SummitRush != farming.IsRush(currentMode)) mismatches.Add("登顶速刷模式与暂停时不一致");
		if (currentMode != pausedPlan.Mode)
		{
			mismatches.Add($"探索模式（暂停时：{FormatMode(pausedPlan.Mode)}，当前：{FormatMode(currentMode)}）");
		}

		var party = farming.PartyFor(currentMode);
		if (pausedPlan.IsTeam != (party.Enabled && currentMode == FarmingMode.DeepProgression)
			|| (pausedPlan.IsTeam && pausedPlan.FixedParty.Role != party.Role))
			mismatches.Add("组队模式或职责与暂停时不一致");

        if (pausedPlan.ClimbSeries && !pausedPlan.ValidSeries())
            mismatches.Add("连续登顶计划无效");
		if (currentMode == pausedPlan.Mode)
		{
			int currentStartFloor = ResolveCurrentStartFloor(currentMode, currentDungeonId, farming, currentSettings);
			// The starting floor of a borrowed save belongs to its checkpoint,
			// not the normal new-run entrance in the selected solo mode.
			if (pausedPlan.IsSavedClimb ? !pausedPlan.ValidSavedClimb() : currentStartFloor != pausedPlan.StartFloor)
			{
				mismatches.Add($"起始层段（暂停时：第 {pausedPlan.StartFloor} 层，当前：第 {currentStartFloor} 层）");
			}

			(FarmingTargets currentTargets, int currentCycles, bool currentInfinite) = ReadEffectivePreferences(currentSettings, farming, currentMode);
        if (pausedPlan.IsTeam && party.Enabled && pausedPlan.Mode==FarmingMode.DeepProgression)
            currentTargets=TeamPolicy.Targets(currentMode,party.Role);
			if (pausedPlan.Mode != FarmingMode.DeepProgression
				&& (currentInfinite != pausedPlan.Infinite || (!pausedPlan.Infinite && currentCycles != pausedPlan.TargetCycles)))
			{
				mismatches.Add($"循环次数（暂停时：{FormatCycles(pausedPlan.TargetCycles, pausedPlan.Infinite)}，当前：{FormatCycles(currentCycles, currentInfinite)}）");
			}

			FarmingTargets pausedTargets = FarmingTargetPolicy.Constrain(
				pausedPlan.Mode,
				new FarmingTargets(pausedPlan.BandedEnabled, pausedPlan.OpenGold, pausedPlan.OpenSilver, pausedPlan.OpenBronze), pausedPlan.AllowPalaceSilver);
			if (currentTargets.Hoard != pausedTargets.Hoard)
			{
				mismatches.Add($"探索埋藏的宝藏（暂停时：{FormatBool(pausedTargets.Hoard)}，当前：{FormatBool(currentTargets.Hoard)}）");
			}
			if (currentTargets.Gold != pausedTargets.Gold)
			{
				mismatches.Add($"开启金宝箱（暂停时：{FormatBool(pausedTargets.Gold)}，当前：{FormatBool(currentTargets.Gold)}）");
			}
			// Before palace silver was optional, checkpoints always included it.
			// Keep that plan intact on resume, even with the new gold-only default.
			bool legacySilver = pausedPlan.AllowPalaceSilver && !pausedPlan.PalaceSilverConfigured
				&& !pausedPlan.SummitRush && pausedPlan.OpenSilver;
			if (!legacySilver && currentTargets.Silver != pausedTargets.Silver)
			{
				mismatches.Add($"开启银宝箱（暂停时：{FormatBool(pausedTargets.Silver)}，当前：{FormatBool(currentTargets.Silver)}）");
			}
			if (currentTargets.Bronze != pausedTargets.Bronze)
			{
				mismatches.Add($"开启铜宝箱（暂停时：{FormatBool(pausedTargets.Bronze)}，当前：{FormatBool(currentTargets.Bronze)}）");
			}
		}

		if (mismatches.Count == 0)
		{
			return ProgressionPauseValidationResult.Compatible;
		}

		string message = $"探索设定与暂停时不同：{string.Join("；", mismatches)}。请还原上述设定后重试，或点击「清除暂停状态」放弃旧暂停记录（不会删除游戏内深宫存档）。";
		return new ProgressionPauseValidationResult(false, mismatches, message);
	}

	private static int ResolveCurrentStartFloor(FarmingMode mode, uint dungeonId, FarmingSettings farming, FsdSettings legacy)
	{
		return mode switch
		{
			FarmingMode.DeepProgression => farming.IsRush(mode) ? FarmingPlan.SummitEntry(dungeonId) : 1,
			FarmingMode.SpeedLeveling => SpeedLevelingPolicy.NormalizeEntry(dungeonId, farming.SpeedLevelingStartFloor),
			FarmingMode.Hoard => dungeonId == 4u
				? (legacy.NecromancerFsdScenarioIndex switch
				{
					0 => 21,
					1 => 31,
					2 => 71,
					_ => 21,
				})
				: HoardEntryPolicy.NormalizeEntry(dungeonId, farming.HoardStartFloor),
			_ => 0,
		};
	}

	private static (FarmingTargets Targets, int Cycles, bool Infinite) ReadEffectivePreferences(FsdSettings legacy, FarmingSettings farming, FarmingMode mode)
	{
		string key = farming.PreferenceKey(mode);
		bool openGold;
		bool openSilver;
		bool openBronze;
		bool banded;
		int cycles;
		bool infinite;
		if (farming.Preferences != null && farming.Preferences.TryGetValue(key, out FarmingPreferences? stored) && stored != null)
		{
			openGold = stored.OpenGold;
			openSilver = stored.OpenSilver;
			openBronze = stored.OpenBronze;
			banded = stored.BandedEnabled ?? (mode == FarmingMode.Hoard && legacy.NecromancerAutoBandedFarmEnabled);
			cycles = Math.Max(1, stored.Cycles);
			infinite = stored.Infinite;
		}
		else
		{
			openGold = mode == FarmingMode.SpeedLeveling || (mode != FarmingMode.HoardDiscovery && legacy.NecromancerAutoOpenGoldChest);
			openSilver = mode switch
			{
				FarmingMode.SpeedLeveling => true,
				FarmingMode.HoardDiscovery => false,
				FarmingMode.Aetherpool => true,
				_ when farming.AllowPalaceSilver(mode) => false,
				_ => legacy.NecromancerAutoOpenSilverChest,
			};
			openBronze = mode switch
			{
				FarmingMode.SpeedLeveling => false,
				FarmingMode.HoardDiscovery => false,
				FarmingMode.Aetherpool => true,
				_ => legacy.NecromancerAutoOpenBronzeChest,
			};
			banded = mode == FarmingMode.Hoard && legacy.NecromancerAutoBandedFarmEnabled;
			cycles = Math.Max(1, legacy.NecromancerFsdLoopCount);
			infinite = legacy.NecromancerFsdLoopInfinite;
		}

		FarmingTargets constrained = FarmingTargetPolicy.Constrain(mode, new FarmingTargets(banded, openGold, openSilver, openBronze), farming.AllowPalaceSilver(mode));
		return (constrained, cycles, infinite);
	}

	private static string FormatDungeon(uint dungeonId)
	{
		return dungeonId switch
		{
			1u => "死者宫殿",
			2u => "天之御柱",
			3u => "正统优雷卡",
			_ => "朝圣交错路",
		};
	}

	private static string FormatMode(FarmingMode mode)
	{
		return mode switch
		{
			FarmingMode.Hoard => "挖宝藏",
			FarmingMode.Aetherpool => "强化／陶片",
			FarmingMode.HoardDiscovery => "宝藏发现成就",
			FarmingMode.SpeedLeveling => "速刷练级",
			_ => "死灵术士",
		};
	}

	private static string FormatCycles(int cycles, bool infinite)
	{
		return infinite ? "无限循环" : $"{cycles} 次";
	}

	private static string FormatBool(bool value)
	{
		return value ? "开启" : "关闭";
	}
}
