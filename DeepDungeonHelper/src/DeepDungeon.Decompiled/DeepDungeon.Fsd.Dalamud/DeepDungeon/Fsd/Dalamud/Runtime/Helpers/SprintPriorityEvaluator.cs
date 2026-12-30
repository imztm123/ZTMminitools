#nullable enable
using System;
using DeepDungeon.Fsd.Dalamud.Coord;
using DeepDungeon.Fsd.Runtime;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Helpers;

internal readonly record struct SprintFloorPriority(
    string? Task, ChestSprintStage Chest, float? Distance, bool InteractionFrame,
    bool ItemPending, bool ItemSent, bool Intuition, int RetryPending, int RetryWaiting, int RetryMs)
{
    internal bool BlocksAutoSprint => InteractionFrame || ItemPending || ItemSent || Intuition || RetryWaiting > 0
        || Chest is ChestSprintStage.Preparing or ChestSprintStage.WaitingReply or ChestSprintStage.Capacity
            or ChestSprintStage.Adjusting;
}

internal static class SprintPriorityEvaluator
{
    internal static SprintFloorPriority Observe(
        FloorItemUseSession itemUse, PendingIntuitionState pendingIntuition, HoardChestRetryTracker? hoardChestRetry,
        OpenChestOp? activeChest, bool chestInteractionAttemptedThisFrame, byte floor,
        bool hasAuthoritativeIntuitionResult, DateTime nowUtc, string? task = null)
    {
        var retry = hoardChestRetry?.SprintRetryWindow(nowUtc) ?? default;
        return new(task, activeChest?.SprintStage(nowUtc) ?? ChestSprintStage.None,
            activeChest?.SprintDistance, chestInteractionAttemptedThisFrame, itemUse.Pending != null,
            itemUse.DispatchedThisUpdate, pendingIntuition.IsYieldWindowActive(floor, hasAuthoritativeIntuitionResult, nowUtc),
            retry.Pending, retry.Waiting, retry.RemainingMs);
    }

    internal static bool HasFloorPriority(FloorItemUseSession itemUse, PendingIntuitionState pendingIntuition,
        HoardChestRetryTracker? hoardChestRetry, OpenChestOp? activeChestInteraction, bool chestInteractionAttemptedThisFrame,
        byte floor, bool hasAuthoritativeIntuitionResult, DateTime nowUtc) =>
        Observe(itemUse, pendingIntuition, hoardChestRetry, activeChestInteraction, chestInteractionAttemptedThisFrame,
            floor, hasAuthoritativeIntuitionResult, nowUtc).BlocksAutoSprint;
}
