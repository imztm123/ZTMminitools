using System;
using System.Numerics;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Dalamud.Coord;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using DeepDungeon.Fsd.Dalamud.Runtime.Helpers;
using DeepDungeon.Fsd.Runtime;
using Xunit;

namespace FsdInteractionChecks;

public sealed class Batch5SprintReworkTests
{
	private static readonly DateTime T0 = new DateTime(2026, 12, 21, 12, 0, 0, DateTimeKind.Utc);

	[Fact]
	public void Pending_intuition_blocks_only_until_authoritative_or_window_end()
	{
		FloorItemUseSession itemUse = new FloorItemUseSession();
		PendingIntuitionState pendingIntuition = new PendingIntuitionState();
		FloorItemUseKey key = new FloorItemUseKey(FloorItemUseKind.Pomander, 13u);
		PendingFloorItemUse pending = itemUse.Begin(
			key,
			FloorItemUsePurpose.Automatic,
			countBeforeDispatch: 2,
			dispatchedAtUtc: T0,
			reason: "test",
			blocksFloorSetup: false,
			sightLogSequenceBeforeDispatch: 0L,
			mazerootLogSequenceBeforeDispatch: 0L,
			intuitionAttemptId: 7L);
		pendingIntuition.MarkUsed(21, T0, 7L);
		Assert.Equal(FloorItemUseConfirmationDecisionKind.Confirmed, itemUse.Observe(1, authoritativeConfirmation: false, T0));
		Assert.True(SprintPriorityEvaluator.HasFloorPriority(itemUse, pendingIntuition, null, null, false, 21, false, T0.AddSeconds(60.0)));
		itemUse.Confirm(pending);
		Assert.True(SprintPriorityEvaluator.HasFloorPriority(itemUse, pendingIntuition, null, null, false, 21, false, T0.AddSeconds(60.0)));
		itemUse.BeginUpdate();
		Assert.False(pendingIntuition.IsYieldWindowActive(22, false, T0.AddMilliseconds(500.0)));
		Assert.True(SprintPriorityEvaluator.HasFloorPriority(itemUse, pendingIntuition, null, null, false, 21, false, T0.AddMilliseconds(1499.0)));
		Assert.False(SprintPriorityEvaluator.HasFloorPriority(itemUse, pendingIntuition, null, null, false, 21, false, T0.AddMilliseconds(1500.0)));
		Assert.False(SprintPriorityEvaluator.HasFloorPriority(itemUse, pendingIntuition, null, null, false, 21, false, T0.AddSeconds(60.0)));
		Assert.True(pendingIntuition.HasPending);
		Assert.True(pendingIntuition.TryMarkResolved(7L));
		Assert.False(pendingIntuition.HasPending);
		Assert.False(pendingIntuition.TryMarkResolved(7L));
	}

	[Fact]
	public void Pending_intuition_window_is_bounded_after_item_retry_release()
	{
		FloorItemUseSession itemUse = new FloorItemUseSession();
		PendingIntuitionState pendingIntuition = new PendingIntuitionState();
		PendingFloorItemUse pending = itemUse.Begin(
			new FloorItemUseKey(FloorItemUseKind.Pomander, 13u),
			FloorItemUsePurpose.Automatic,
			countBeforeDispatch: 2,
			dispatchedAtUtc: T0,
			reason: "test",
			blocksFloorSetup: false,
			sightLogSequenceBeforeDispatch: 0L,
			mazerootLogSequenceBeforeDispatch: 0L,
			intuitionAttemptId: 9L);
		pendingIntuition.MarkUsed(21, T0, 9L);
		itemUse.ReleaseForRetry(pending);
		itemUse.BeginUpdate();
		Assert.True(SprintPriorityEvaluator.HasFloorPriority(itemUse, pendingIntuition, null, null, false, 21, false, T0.AddMilliseconds(1499.0)));
		Assert.False(SprintPriorityEvaluator.HasFloorPriority(itemUse, pendingIntuition, null, null, false, 21, false, T0.AddMilliseconds(1500.0)));
		Assert.True(pendingIntuition.HasPending);
	}

	[Fact]
	public void Authoritative_intuition_result_releases_early_yield_without_clearing_tracking()
	{
		FloorItemUseSession itemUse = new FloorItemUseSession();
		PendingIntuitionState pendingIntuition = new PendingIntuitionState();
		PendingFloorItemUse pending = itemUse.Begin(
			new FloorItemUseKey(FloorItemUseKind.Pomander, 13u),
			FloorItemUsePurpose.Automatic,
			countBeforeDispatch: 2,
			dispatchedAtUtc: T0,
			reason: "test",
			blocksFloorSetup: false,
			sightLogSequenceBeforeDispatch: 0L,
			mazerootLogSequenceBeforeDispatch: 0L,
			intuitionAttemptId: 8L);
		pendingIntuition.MarkUsed(21, T0, 8L);
		Assert.True(SprintPriorityEvaluator.HasFloorPriority(itemUse, pendingIntuition, null, null, false, 21, true, T0.AddMilliseconds(500.0)));
		itemUse.Confirm(pending);
		itemUse.BeginUpdate();
		Assert.False(SprintPriorityEvaluator.HasFloorPriority(itemUse, pendingIntuition, null, null, false, 21, true, T0.AddMilliseconds(500.0)));
		Assert.True(pendingIntuition.HasPending);
		Assert.True(pendingIntuition.TryMarkResolved(8L));
	}

	[Fact]
	public void Chest_retry_pending_blocks_after_active_attempt_is_removed()
	{
		HoardChestRetryTracker tracker = new HoardChestRetryTracker(21);
		HoardChestRetryEntry entry = tracker.GetOrCreate(Vector3.Zero);
		entry.RecordFailure(navigationFailure: false, interrupted: false, "failed", T0);
		Assert.Equal(HoardChestLifecycleState.RetryPending, entry.State);
		Assert.True(tracker.HasRetryPending);
		Assert.True(SprintPriorityEvaluator.HasFloorPriority(new FloorItemUseSession(), new PendingIntuitionState(), tracker, null, false, 21, false, T0));
		entry.MarkCompleted("done", T0.AddSeconds(1.0));
		Assert.False(tracker.HasRetryPending);
		Assert.False(SprintPriorityEvaluator.HasFloorPriority(new FloorItemUseSession(), new PendingIntuitionState(), tracker, null, false, 21, false, T0.AddSeconds(2.0)));
	}

	[Fact]
	public void Chest_attempted_this_frame_blocks_even_without_active_attempt()
	{
		HoardChestRetryTracker tracker = new HoardChestRetryTracker(21);
		tracker.GetOrCreate(Vector3.Zero);
		Assert.False(SprintPriorityEvaluator.HasFloorPriority(new FloorItemUseSession(), new PendingIntuitionState(), tracker, null, false, 21, false, T0));
		Assert.True(SprintPriorityEvaluator.HasFloorPriority(new FloorItemUseSession(), new PendingIntuitionState(), tracker, null, true, 21, false, T0));
	}

	[Fact]
	public void Retry_ready_hands_off_to_active_chest_interaction()
	{
		HoardChestRetryTracker tracker = new HoardChestRetryTracker(21);
		HoardChestRetryEntry entry = tracker.GetOrCreate(Vector3.Zero);
		entry.RecordFailure(navigationFailure: false, interrupted: false, "failed", T0);
		entry.BeginAttemptIfReady(T0.AddSeconds(2.1));
		Assert.Equal(HoardChestLifecycleState.RevealedUnopened, entry.State);
		Assert.False(tracker.HasRetryPending);
		var active = new OpenChestOp(new ChestInteractionTarget(Vector3.Zero, FloorChestKind.Banded));
		Assert.False(SprintPriorityEvaluator.HasFloorPriority(new FloorItemUseSession(), new PendingIntuitionState(), tracker, active, false, 21, false, T0.AddSeconds(2.1)));
		active.ActiveChestAttempt!.InteractionStartedAtUtc = T0.AddSeconds(2.1);
		Assert.True(SprintPriorityEvaluator.HasFloorPriority(new FloorItemUseSession(), new PendingIntuitionState(), tracker, active, false, 21, false, T0.AddSeconds(2.2)));
	}

	[Fact]
	public void Cancelled_chest_retry_releases_priority_without_marking_success()
	{
		HoardChestRetryTracker tracker = new HoardChestRetryTracker(21);
		HoardChestRetryEntry first = tracker.GetOrCreate(Vector3.Zero);
		HoardChestRetryEntry second = tracker.GetOrCreate(new Vector3(5f, 0f, 0f));
		first.RecordFailure(navigationFailure: false, interrupted: false, "failed", T0);
		second.RecordFailure(navigationFailure: false, interrupted: false, "failed", T0);
		Assert.True(tracker.CancelPending(first.Position, "target-cancelled", T0.AddSeconds(1.0)));
		Assert.Equal(HoardChestLifecycleState.Cancelled, first.State);
		Assert.False(first.IsResolvedOrExhausted);
		Assert.True(tracker.HasRetryPending);
		Assert.True(SprintPriorityEvaluator.HasFloorPriority(new FloorItemUseSession(), new PendingIntuitionState(), tracker, null, false, 21, false, T0.AddSeconds(1.0)));
		Assert.True(tracker.CancelPending(second.Position, "replanned", T0.AddSeconds(2.0)));
		Assert.False(tracker.HasRetryPending);
		Assert.True(tracker.HasPending);
		Assert.False(tracker.HasResolvedOrExhausted);
		Assert.False(SprintPriorityEvaluator.HasFloorPriority(new FloorItemUseSession(), new PendingIntuitionState(), tracker, null, false, 21, false, T0.AddSeconds(2.0)));
	}

	[Fact]
	public void Cancelled_retry_reopens_for_new_attempt_and_keeps_exit_pending_protection()
	{
		HoardChestRetryTracker tracker = new HoardChestRetryTracker(21);
		HoardChestRetryEntry entry = tracker.GetOrCreate(Vector3.Zero);
		entry.RecordFailure(navigationFailure: false, interrupted: false, "failed", T0);
		Assert.True(tracker.CancelPending(entry.Position, "replanned", T0.AddSeconds(1.0)));
		Assert.True(tracker.HasPending);
		Assert.False(tracker.HasRetryPending);
		entry.ReopenIfCancelled();
		Assert.Equal(HoardChestLifecycleState.RevealedUnopened, entry.State);
		Assert.True(tracker.HasPending);
		entry.RecordFailure(navigationFailure: false, interrupted: false, "retry", T0.AddSeconds(2.0));
		Assert.Equal(HoardChestLifecycleState.RetryPending, entry.State);
		Assert.True(tracker.HasRetryPending);
	}

	[Fact]
	public void Permanent_pipeline_retire_cancels_retry_wait_but_keeps_exit_pending()
	{
		HoardChestRetryTracker tracker = new HoardChestRetryTracker(21);
		HoardChestRetryEntry entry = tracker.GetOrCreate(Vector3.Zero);
		entry.RecordFailure(navigationFailure: false, interrupted: false, "failed", T0);
		OpenChestOp op = new OpenChestOp(new ChestInteractionTarget(Vector3.Zero, FloorChestKind.Banded), hoardChest: entry);
		op.OnPreempted();
		Assert.True(tracker.HasRetryPending);
		op.OnPermanentRetire();
		Assert.Equal(HoardChestLifecycleState.Cancelled, entry.State);
		Assert.False(tracker.HasRetryPending);
		Assert.True(tracker.HasPending);
		Assert.False(tracker.HasResolvedOrExhausted);
	}

	[Fact]
	public void Revealed_unopened_chest_does_not_block_sprint()
	{
		HoardChestRetryTracker tracker = new HoardChestRetryTracker(21);
		tracker.GetOrCreate(Vector3.Zero);
		Assert.False(tracker.HasRetryPending);
		Assert.False(SprintPriorityEvaluator.HasFloorPriority(new FloorItemUseSession(), new PendingIntuitionState(), tracker, null, false, 21, false, T0));
	}

	[Fact]
	public void Two_retry_entries_release_only_after_both_resolve()
	{
		HoardChestRetryTracker tracker = new HoardChestRetryTracker(21);
		HoardChestRetryEntry first = tracker.GetOrCreate(Vector3.Zero);
		HoardChestRetryEntry second = tracker.GetOrCreate(new Vector3(5f, 0f, 0f));
		first.RecordFailure(navigationFailure: true, interrupted: false, "nav", T0);
		second.RecordFailure(navigationFailure: false, interrupted: false, "interact", T0);
		first.MarkCompleted("done", T0.AddSeconds(1.0));
		Assert.True(tracker.HasRetryPending);
		Assert.True(SprintPriorityEvaluator.HasFloorPriority(new FloorItemUseSession(), new PendingIntuitionState(), tracker, null, false, 21, false, T0.AddSeconds(1.0)));
		second.MarkExhausted("exhausted", T0.AddSeconds(2.0));
		Assert.False(tracker.HasRetryPending);
		Assert.False(SprintPriorityEvaluator.HasFloorPriority(new FloorItemUseSession(), new PendingIntuitionState(), tracker, null, false, 21, false, T0.AddSeconds(2.0)));
	}

	[Fact]
	public void Fixed_clock_long_frame_preserves_failure_backoff_and_rebuilds_buffer()
	{
		AutoSprintTiming timing = new AutoSprintTiming();
		timing.BeginFrame(2.501, 4u, 21);
		Assert.True(timing.Attempts.TryBeginAttempt(2.501));
		timing.Attempts.RecordFailure(2.501);
		timing.BeginFrame(3.2, 4u, 21);
		Assert.Equal(0.0, timing.ZoneUnblockedSeconds(3.2), 3);
		Assert.False(AutoSprintPolicy.ShouldSprint(ReadySprintSnapshot(timing, 3.2)));
		Assert.False(timing.Attempts.TryBeginAttempt(3.7));
		Assert.False(timing.Attempts.TryBeginAttempt(4.1));
		Assert.False(timing.Attempts.TryBeginAttempt(4.5));
		Assert.True(timing.Attempts.TryBeginAttempt(4.501));
	}

	[Fact]
	public void Fixed_clock_buffer_can_be_later_than_preserved_failure_backoff()
	{
		AutoSprintTiming timing = new AutoSprintTiming();
		timing.BeginFrame(2.501, 4u, 21);
		Assert.True(timing.Attempts.TryBeginAttempt(2.501));
		timing.Attempts.RecordFailure(2.501);
		timing.BeginFrame(4.2, 4u, 21);
		Assert.False(AutoSprintPolicy.ShouldSprint(ReadySprintSnapshot(timing, 4.501)));
		Assert.Equal(0.5, timing.ZoneUnblockedSeconds(4.7), 3);
		Assert.True(AutoSprintPolicy.ShouldSprint(ReadySprintSnapshot(timing, 4.7)));
		Assert.True(timing.Attempts.TryBeginAttempt(4.7));
	}

	[Fact]
	public void Context_reset_preserves_attempt_gate_until_new_floor_or_dispose()
	{
		AutoSprintTiming timing = new AutoSprintTiming();
		timing.BeginFrame(2.501, 4u, 21);
		Assert.True(timing.Attempts.TryBeginAttempt(2.501));
		timing.Attempts.RecordFailure(2.501);
		timing.ResetContext(2.6);
		timing.BeginFrame(2.701, 4u, 21);
		Assert.False(timing.Attempts.TryBeginAttempt(4.0));
		Assert.True(timing.Attempts.TryBeginAttempt(4.501));
		timing.BeginFrame(4.6, 4u, 22);
		Assert.True(timing.Attempts.TryBeginAttempt(4.6));
	}

	private static AutoSprintSnapshot ReadySprintSnapshot(AutoSprintTiming timing, double nowSeconds)
	{
		return new AutoSprintSnapshot(
			Enabled: true,
			InDeepDungeon: true,
			PlayerAvailable: true,
			PlayerDead: false,
			ZoneBlocked: false,
			ActionBlocked: false,
			HasSprintBlockingStatus: false,
			PriorityOperationActive: false,
			SecondsSinceZoneUnblocked: timing.ZoneUnblockedSeconds(nowSeconds),
			SecondsSinceActionUnblocked: timing.ActionUnblockedSeconds(nowSeconds));
	}
}
