#nullable enable
// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-26.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).

namespace DeepDungeon.Fsd.Core;

/// <summary>
/// One-shot in-duty emergency takeover policy bound exclusively to DeepProgression (死灵术士).
/// Attaches to an already-entered manual/reconnected Deep Dungeon save (any normal or Boss floor),
/// clears the current 10-floor segment (or current Boss floor) using DeepProgression logic,
/// exits cleanly to the lobby, NEVER deletes any save slot, and NEVER enters the next segment.
/// </summary>
public static class EmergencyTakeoverPolicy
{
	public static bool IsSupportedDungeon(uint dungeonId)
	{
		return dungeonId is 1u or 2u or 3u or 4u;
	}

	public static int GetMaxFloor(uint dungeonId)
	{
		return dungeonId == 1u ? 200 : 100;
	}

	public static int GetSegmentStartFloor(int currentFloor)
	{
		return currentFloor <= 0 ? 1 : ((currentFloor - 1) / 10) * 10 + 1;
	}

	public static int GetSegmentEndFloor(int currentFloor)
	{
		return GetSegmentStartFloor(currentFloor) + 9;
	}

	public static bool IsRangedPhysicalJob(uint? classJobId)
	{
		return classJobId is 23u or 31u or 38u;
	}

	public static bool AllowsBossSpin(uint dungeonId, int floor, bool emergencyTakeover, uint? classJobId, bool baseUsesSpin)
	{
		if (!baseUsesSpin)
		{
			return false;
		}
		if (emergencyTakeover && (dungeonId == 1u || dungeonId == 2u) && !IsRangedPhysicalJob(classJobId))
		{
			return false;
		}
		return true;
	}

	public static bool TryCreatePlan(
		uint dungeonId,
		int currentFloor,
		bool isInDuty,
		bool isTransitioning,
		bool stateReadFailed,
		out FarmingPlan? plan,
		out string error)
	{
		plan = null;
		if (!isInDuty)
		{
			error = "紧急接手模式需先手动进入深层迷宫副本内（任意普通层或 Boss 层）后再启动。";
			return false;
		}
		if (isTransitioning || stateReadFailed)
		{
			error = "正在切层或读取副本状态中，请稍候数秒后再点击「紧急接手」。";
			return false;
		}
		if (!IsSupportedDungeon(dungeonId))
		{
			error = "当前副本不是受支持的深层迷宫（死宫/天宫/U宫/妖宫）。";
			return false;
		}
		int maxFloor = GetMaxFloor(dungeonId);
		if (currentFloor < 1 || currentFloor > maxFloor)
		{
			error = $"当前楼层（{currentFloor}）超出本深宫有效层数范围（1–{maxFloor}）。";
			return false;
		}
		int segmentStart = GetSegmentStartFloor(currentFloor);
		int segmentEnd = GetSegmentEndFloor(currentFloor);
		FarmingTargets targets = FarmingTargetPolicy.Constrain(
			FarmingMode.DeepProgression,
			new FarmingTargets(Hoard: false, Gold: true, Silver: true, Bronze: false));
		plan = new FarmingPlan(
			FarmingMode.DeepProgression,
			SaveUse.Create,
			segmentStart,
			TargetCycles: 1,
			Infinite: false,
			targets.Hoard,
			targets.Gold,
			targets.Silver,
			targets.Bronze)
		{
			DungeonId = dungeonId,
			StopAfterFloor = segmentEnd,
			HoldOnFailure = true,
			HoldAfterClear = false,
			EmergencyTakeover = true
		};
		error = string.Empty;
		return true;
	}
}
