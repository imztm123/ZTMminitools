using System;
using DeepDungeon.Fsd.Runtime;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Helpers;

internal static class SprintPriorityEvaluator
{
	internal static bool HasFloorPriority(
		FloorItemUseSession itemUse,
		PendingIntuitionState pendingIntuition,
		HoardChestRetryTracker? hoardChestRetry,
		ChestInteractionAttempt? activeChestInteraction,
		bool chestInteractionAttemptedThisFrame,
		byte floor,
		bool hasAuthoritativeIntuitionResult,
		DateTime nowUtc)
	{
		return itemUse.Pending != null
			|| itemUse.DispatchedThisUpdate
			|| activeChestInteraction != null
			|| chestInteractionAttemptedThisFrame
			|| hoardChestRetry?.HasRetryPending == true
			|| pendingIntuition.IsYieldWindowActive(floor, hasAuthoritativeIntuitionResult, nowUtc);
	}
}
