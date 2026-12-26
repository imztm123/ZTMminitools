#nullable enable
// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-26.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).

namespace DeepDungeon.Fsd.Core;

public readonly record struct HoardDiscoveryPomanderSnapshot(
	bool CanAttemptPomanderUse,
	bool CanUsePomandersOnFloor,
	bool HasHarmfulFloorEffect,
	bool HasFoundHoardThisFloor,
	bool IntuitionActive,
	bool UsedIntuitionThisFloor,
	bool ChatSaysHoard,
	bool ChatSaysNoHoard,
	bool ExactHoardPositionKnown,
	bool IntuitionUsable,
	bool SerenityUsable,
	bool SightUsable,
	bool SightActive,
	bool SightUseBlocked);

public static class HoardDiscoveryPomanderPolicy
{
	public static bool IsAllowedAutomaticSlot(uint slotIndex)
	{
		return slotIndex is FloorInitPlanner.IntuitionPomanderSlotIndex
			or FloorInitPlanner.SightPomanderSlotIndex
			or FloorInitPlanner.SerenityPomanderSlotIndex;
	}

	/// <summary>
	/// Dedicated ultra-clean pomander policy for HoardDiscovery (宝藏发现成就):
	/// NEVER wastes Affluence/Fortune/Strength/Steel/Purity/Raising/Haste/Flight/Safety/Incense.
	/// 1) Clears item-ban / harmful floor effect with Serenity (10) if needed before Intuition.
	/// 2) Uses Intuition (13) immediately upon entry before any blind stepping.
	/// 3) Optionally uses Sight (1) ONLY after ChatSaysHoard is confirmed and exact spot isn't known yet.
	/// </summary>
	public static FloorInitDecision Decide(in HoardDiscoveryPomanderSnapshot snapshot)
	{
		if (!snapshot.CanAttemptPomanderUse || snapshot.HasFoundHoardThisFloor || snapshot.ChatSaysNoHoard)
		{
			return default;
		}
		if (!snapshot.IntuitionActive && !snapshot.UsedIntuitionThisFloor && !snapshot.ChatSaysHoard)
		{
			if ((!snapshot.CanUsePomandersOnFloor || snapshot.HasHarmfulFloorEffect) && snapshot.SerenityUsable)
			{
				return new FloorInitDecision
				{
					SlotIndex = FloorInitPlanner.SerenityPomanderSlotIndex,
					Reason = "hoard-discovery serenity"
				};
			}
			if (snapshot.CanUsePomandersOnFloor && snapshot.IntuitionUsable)
			{
				return new FloorInitDecision
				{
					SlotIndex = FloorInitPlanner.IntuitionPomanderSlotIndex,
					Reason = "hoard-discovery immediate intuition"
				};
			}
			return default;
		}
		if (snapshot.ChatSaysHoard && !snapshot.ExactHoardPositionKnown && snapshot.CanUsePomandersOnFloor
			&& !snapshot.SightActive && !snapshot.SightUseBlocked && snapshot.SightUsable)
		{
			return new FloorInitDecision
			{
				SlotIndex = FloorInitPlanner.SightPomanderSlotIndex,
				Reason = "hoard-discovery sight after hoard confirmed"
			};
		}
		return default;
	}

	public static bool IsHoardDiscoveryConfirmed(
		bool liveBandedChestVisible,
		bool hoardAcquired,
		int observedBandedCount,
		bool sawHoardDiscoveredLog)
	{
		return liveBandedChestVisible || hoardAcquired || observedBandedCount > 0 || sawHoardDiscoveredLog;
	}

	/// <summary>
	/// Prevents false "宝藏检查没有取得可靠结果" aborts while Intuition has not yet been used,
	/// while evidence is invalidated right after LogMessage7274, or while waiting for confirmation.
	/// </summary>
	public static bool ShouldDeferUnreliableAbort(
		bool hasPendingItemUse,
		bool awaitingInheritedIntuition,
		bool intuitionPending,
		bool canStillUseIntuition,
		bool canStillClearBanWithSerenity,
		bool evidenceUnavailable = false)
	{
		return hasPendingItemUse
			|| awaitingInheritedIntuition
			|| intuitionPending
			|| canStillUseIntuition
			|| canStillClearBanWithSerenity
			|| evidenceUnavailable;
	}

	public static bool ShouldProtectPreparedSaveFloor(FarmingMode mode, int currentFloor, int entryFloor, bool isBossFloor, bool harvestComplete)
	{
		if (harvestComplete || isBossFloor)
		{
			return true;
		}
		if (mode == FarmingMode.HoardDiscovery)
		{
			return currentFloor > entryFloor;
		}
		return currentFloor >= 30;
	}
}
