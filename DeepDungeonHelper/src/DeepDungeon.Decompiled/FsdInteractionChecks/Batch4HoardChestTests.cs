using System;
using System.Collections.Generic;
using System.Numerics;
using System.Reflection;
using BossMod;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Dalamud.Coord;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using MasterPlayer.MechanicRuntime;
using Xunit;

namespace FsdInteractionChecks;

// Publishing movement/action restrictions affects all concurrent floor operations.
[CollectionDefinition("MechanicExecutionState", DisableParallelization = true)]
public sealed class MechanicExecutionStateCollection { }

[Collection("MechanicExecutionState")]
public sealed class Batch4HoardChestTests
{
	private static readonly DateTime T0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

	[Fact]
	public void Paused_ticks_do_not_spend_active_budget()
	{
		Vector3 position = Vector3.Zero;
		HoardChestRetryEntry entry = new HoardChestRetryTracker(1).GetOrCreate(position);
		OpenChestOp op = CreateOp(position, entry);
		FakeNativeBoundary boundary = new FakeNativeBoundary();
		FloorFacts paused = Facts(position, inCombat: true);
		for (int i = 0; i < 500; i++)
		{
			OpStatus status = op.Tick(in paused, boundary, T0.AddSeconds(i * 0.1), new OpAuthority(true, 0.1f, 0f));
			Assert.Equal(OpStatus.Running, status);
		}
		Assert.Equal(0.0, entry.ActiveSeconds, 6);
		Assert.Null(op.Failure);
	}

	[Fact]
	public void Dead_and_masked_pause_ticks_do_not_spend_active_budget()
	{
		Vector3 position = Vector3.Zero;
		HoardChestRetryEntry deadEntry = new HoardChestRetryTracker(1).GetOrCreate(position);
		OpenChestOp deadOp = CreateOp(position, deadEntry);
		FakeNativeBoundary boundary = new FakeNativeBoundary();
		FloorFacts deadFacts = Facts(position, dead: true);
		Assert.Equal(OpStatus.Running, deadOp.Tick(in deadFacts, boundary, T0, new OpAuthority(true, 0.1f, 0f)));
		Assert.Equal(0.0, deadEntry.ActiveSeconds, 6);
		HoardChestRetryEntry maskedEntry = new HoardChestRetryTracker(1).GetOrCreate(position);
		OpenChestOp maskedOp = CreateOp(position, maskedEntry);
		FloorFacts normalFacts = Facts(position);
		Assert.Equal(OpStatus.Running, maskedOp.Tick(in normalFacts, boundary, T0, new OpAuthority(true, 0.1f, 0.2f)));
		Assert.Equal(0.0, maskedEntry.ActiveSeconds, 6);
	}

	[Fact]
	public void Mechanic_movement_restriction_pauses_active_budget()
	{
		Vector3 position = Vector3.Zero;
		HoardChestRetryEntry entry = new HoardChestRetryTracker(1).GetOrCreate(position);
		OpenChestOp op = CreateOp(position, entry);
		FakeNativeBoundary boundary = new FakeNativeBoundary();
		FloorFacts facts = Facts(position);
		try
		{
			MechanicExecutionState.Publish(ExecutionRestrictions.Movement);
			Assert.Equal(OpStatus.Running, op.Tick(in facts, boundary, T0, new OpAuthority(true, 0.1f, 0f)));
			Assert.Equal(0.0, entry.ActiveSeconds, 6);
		}
		finally
		{
			MechanicExecutionState.Publish(ExecutionRestrictions.None);
		}
	}

	[Fact]
	public void Continuous_combat_pause_keeps_retry_budget_and_recovers()
	{
		Vector3 position = Vector3.Zero;
		HoardChestRetryEntry entry = new HoardChestRetryTracker(1).GetOrCreate(position);
		OpenChestOp op = CreateOp(position, entry);
		FakeNativeBoundary boundary = new FakeNativeBoundary
		{
			Observation = new ChestPositionObservation(true, false, true, false, 1uL, position, new NavigationRange(2f)),
			CanStart = true,
			TargetMissing = false
		};
		FloorFacts paused = Facts(position, inCombat: true);
		for (int i = 0; i < 600; i++)
		{
			Assert.Equal(OpStatus.Running, op.Tick(in paused, boundary, T0.AddSeconds(i * 0.1), new OpAuthority(true, 0.1f, 0f)));
			Assert.Null(op.Claim.Verb);
		}
		Assert.Null(op.Failure);
		Assert.False(op.ProtectsCommit);
		Assert.Equal(0.0, entry.ActiveSeconds, 6);
		Assert.Equal(0, entry.ObservationFailures);
		Assert.Equal(0, entry.InteractionFailures);
		Assert.True((entry.LastInterruptionFlags & HoardInterruptionFlags.InCombat) != 0);
		FloorFacts resumed = Facts(position);
		Assert.Equal(OpStatus.Running, op.Tick(in resumed, boundary, T0.AddSeconds(61), new OpAuthority(true, 0.1f, 0f)));
		Assert.True(entry.ActiveSeconds > 0.0);
		Assert.NotNull(op.Claim.Verb);
	}

	[Fact]
	public void Continuous_action_restriction_keeps_retry_budget_and_recovers()
	{
		Vector3 position = Vector3.Zero;
		HoardChestRetryEntry entry = new HoardChestRetryTracker(1).GetOrCreate(position);
		OpenChestOp op = CreateOp(position, entry);
		FakeNativeBoundary boundary = new FakeNativeBoundary
		{
			Observation = new ChestPositionObservation(true, false, true, false, 1uL, position, new NavigationRange(2f)),
			CanStart = true,
			TargetMissing = false
		};
		FloorFacts facts = Facts(position);
		try
		{
			MechanicExecutionState.Publish(ExecutionRestrictions.Actions);
			for (int i = 0; i < 600; i++)
			{
				Assert.Equal(OpStatus.Running, op.Tick(in facts, boundary, T0.AddSeconds(i * 0.1), new OpAuthority(true, 0.1f, 0f)));
				Assert.Null(op.Claim.Verb);
			}
			Assert.Null(op.Failure);
			Assert.Equal(0.0, entry.ActiveSeconds, 6);
			Assert.Equal(0, entry.ObservationFailures);
			Assert.Equal(0, entry.InteractionFailures);
			Assert.True((entry.LastInterruptionFlags & HoardInterruptionFlags.ActionsBlocked) != 0);
			MechanicExecutionState.Publish(ExecutionRestrictions.None);
			Assert.Equal(OpStatus.Running, op.Tick(in facts, boundary, T0.AddSeconds(61), new OpAuthority(true, 0.1f, 0f)));
			Assert.True(entry.ActiveSeconds > 0.0);
			Assert.NotNull(op.Claim.Verb);
		}
		finally
		{
			MechanicExecutionState.Publish(ExecutionRestrictions.None);
		}
	}

	[Fact]
	public void Paused_open_chest_yields_movement_arbitration_to_other_work()
	{
		Vector3 position = Vector3.Zero;
		HoardChestRetryEntry entry = new HoardChestRetryTracker(1).GetOrCreate(position);
		OpenChestOp op = CreateOp(position, entry);
		FloorFacts paused = Facts(position, inCombat: true);
		op.Tick(in paused, new FakeNativeBoundary(), T0, new OpAuthority(true, 0.1f, 0f));
		FakeWorkOp other = new FakeWorkOp();
		MovementArbiter arbiter = new MovementArbiter();
		List<(FloorOperation, MoveClaim)> claims = new List<(FloorOperation, MoveClaim)>
		{
			(op, op.Claim),
			(other, other.Claim)
		};
		Assert.Same(other, arbiter.Resolve(claims));
	}

	[Fact]
	public void Twenty_unreachable_and_six_blocked_interruptions_preserve_zero_failure_counters()
	{
		Vector3 position = Vector3.Zero;
		HoardChestRetryEntry entry = new HoardChestRetryTracker(1).GetOrCreate(position);
		for (int i = 0; i < 20; i++)
		{
			entry.RecordFailure(navigationFailure: true, interrupted: true, "Unreachable", T0.AddSeconds(i), HoardInterruptionFlags.InCombat);
		}
		for (int i = 0; i < 6; i++)
		{
			entry.RecordFailure(navigationFailure: false, interrupted: true, "Blocked", T0.AddSeconds(20 + i), HoardInterruptionFlags.ActionsBlocked);
		}
		Assert.Equal(26, entry.InterruptionCount);
		Assert.Equal(HoardInterruptionFlags.ActionsBlocked, entry.LastInterruptionFlags);
		Assert.Equal(0, entry.ObservationFailures);
		Assert.Equal(0, entry.InteractionFailures);
		Assert.Equal(0.0, entry.ActiveSeconds, 6);
		Assert.Equal(HoardChestLifecycleState.RetryPending, entry.State);
	}

	[Fact]
	public void Interrupted_work_reacquires_open_chest_after_twenty_unreachable_and_six_blocked()
	{
		Vector3 position = Vector3.Zero;
		FloorKnowledge floor = NewFloor();
		HoardChestRetryEntry entry = floor.HoardChestRetry.GetOrCreate(position);
		for (int i = 0; i < 20; i++)
		{
			entry.RecordFailure(navigationFailure: true, interrupted: true, "Unreachable", T0.AddSeconds(i), HoardInterruptionFlags.InCombat);
		}
		for (int i = 0; i < 6; i++)
		{
			entry.RecordFailure(navigationFailure: false, interrupted: true, "Blocked", T0.AddSeconds(20 + i), HoardInterruptionFlags.ActionsBlocked);
		}
		OpenChestOp op = CreateOp(position, entry);
		FakeNativeBoundary boundary = new FakeNativeBoundary
		{
			Observation = new ChestPositionObservation(true, false, true, false, 1uL, position, new NavigationRange(2f)),
			CanStart = true,
			TargetMissing = false
		};
		FloorFacts facts = Facts(position);
		Assert.Equal(OpStatus.Running, op.Tick(in facts, boundary, T0.AddSeconds(27), new OpAuthority(true, 0.1f, 0f)));
		Assert.NotNull(op.Claim.Verb);
		Assert.True(entry.ActiveSeconds > 0.0);
	}

	[Fact]
	public void Interrupted_work_then_manual_completion_releases_task_and_suppresses_site()
	{
		Vector3 position = Vector3.Zero;
		FloorKnowledge floor = NewFloor();
		HoardChestRetryEntry entry = floor.HoardChestRetry.GetOrCreate(position);
		entry.RecordFailure(navigationFailure: true, interrupted: true, "Unreachable", T0, HoardInterruptionFlags.InCombat);
		entry.RecordFailure(navigationFailure: false, interrupted: true, "Blocked", T0.AddSeconds(1), HoardInterruptionFlags.ActionsBlocked);
		OpenChestOp op = CreateOp(position, entry);
		floor.ObserveHoardCount(1);
		FloorFacts facts = Facts(position);
		Assert.Equal(OpStatus.PolicySkipped, op.Tick(in facts, new FakeNativeBoundary(), T0.AddSeconds(2), new OpAuthority(true, 0.1f, 0f)));
		Assert.False(floor.HasPendingHoardChest);
		Assert.True(floor.HoardChestRetry.ShouldSuppressSite(position));
		Assert.Null(op.Claim.Verb);
		ExitPolicyController exit = new ExitPolicyController();
		Assert.False(exit.ShouldExitAfterHoard(0, floor, T0));
		Assert.True(exit.ShouldExitAfterHoard(1, floor, T0.AddSeconds(3)));
	}

	[Fact]
	public void External_completion_clears_old_open_chest_movement_target()
	{
		Vector3 position = Vector3.Zero;
		FloorKnowledge floor = NewFloor();
		HoardChestRetryEntry entry = floor.HoardChestRetry.GetOrCreate(position);
		OpenChestOp op = CreateOp(position, entry);
		FloorFacts facts = Facts(position);
		FakeNativeBoundary boundary = new FakeNativeBoundary
		{
			Observation = new ChestPositionObservation(true, false, true, false, 1uL, position, new NavigationRange(2f)),
			CanStart = true,
			TargetMissing = false
		};
		Assert.Equal(OpStatus.Running, op.Tick(in facts, boundary, T0, new OpAuthority(true, 0.1f, 0f)));
		Assert.NotNull(op.Claim.Verb);
		floor.ObserveHoardCount(1);
		Assert.Equal(OpStatus.PolicySkipped, op.Tick(in facts, boundary, T0.AddSeconds(1), new OpAuthority(true, 0.1f, 0f)));
		Assert.Null(op.Claim.Verb);
	}

	[Fact]
	public void Paused_wait_timers_are_shifted_before_resuming()
	{
		Vector3 position = Vector3.Zero;
		HoardChestRetryEntry entry = new HoardChestRetryTracker(1).GetOrCreate(position);
		OpenChestOp op = CreateOp(position, entry);
		SetPrivateField(op, "_openWaitSince", T0);
		SetPrivateField(op, "_preWaitSince", T0);
		FakeNativeBoundary boundary = new FakeNativeBoundary
		{
			Observation = new ChestPositionObservation(true, false, true, false, 1uL, position, new NavigationRange(2f)),
			CanStart = true,
			TargetMissing = false
		};
		FloorFacts paused = Facts(position, inCombat: true);
		Assert.Equal(OpStatus.Running, op.Tick(in paused, boundary, T0.AddSeconds(5), new OpAuthority(true, 0.1f, 0f)));
		SetPrivateField(op, "_arrived", (ChestTargetVerb?)new ChestTargetVerb(1uL, position, new NavigationRange(2f)));
		FloorFacts resumed = Facts(position);
		OpStatus status = op.Tick(in resumed, boundary, T0.AddSeconds(40), new OpAuthority(true, 0.1f, 0f));
		Assert.Equal(OpStatus.Running, status);
		Assert.Null(op.Failure);
	}

	[Fact]
	public void Far_missing_target_navigates_back_instead_of_failing_blocked()
	{
		Vector3 waypoint = Vector3.Zero;
		Vector3 player = new Vector3(20f, 0f, 0f);
		OpenChestOp op = CreateOp(waypoint, null);
		SetPrivateField(op, "_openWaitSince", T0);
		FakeNativeBoundary boundary = new FakeNativeBoundary
		{
			TargetMissing = true,
			Remaining = 20f
		};
		FloorFacts facts = Facts(player);
		OpStatus status = op.Tick(in facts, boundary, T0.AddSeconds(5), new OpAuthority(true, 0.1f, 0f));
		Assert.Equal(OpStatus.Running, status);
		Assert.Null(op.Failure);
		Assert.True(op.Claim.Verb is GoToVerb);
		GoToVerb goTo = (GoToVerb)op.Claim.Verb;
		Assert.True(Vector3.Distance(goTo.Dest, waypoint) < 0.01f);
	}

	[Fact]
	public void Entity_id_change_within_cluster_keeps_retry_state()
	{
		Vector3 position = Vector3.Zero;
		HoardChestRetryTracker tracker = new HoardChestRetryTracker(1);
		HoardChestRetryEntry entry = tracker.GetOrCreate(position);
		entry.RecordFailure(navigationFailure: false, interrupted: false, "test", T0);
		entry.AddActiveTime(5.0, T0);
		FloorChestEvidence chest = MakeChest(position, 777u, Treasure.TreasureState.Unopened, Treasure.TreasureFlags.None);
		bool completed = tracker.Observe(chest, T0.AddSeconds(1), 0);
		Assert.False(completed);
		Assert.Same(entry, tracker.Find(position));
		Assert.Equal(1, entry.InteractionFailures);
		Assert.Equal(5.0, entry.ActiveSeconds, 3);
		Assert.Equal(777uL, entry.EntityId);
	}

	[Fact]
	public void Manual_hoard_count_clears_revealed_unopened_before_any_interaction()
	{
		Vector3 position = Vector3.Zero;
		FloorKnowledge floor = NewFloor();
		HoardChestRetryEntry entry = floor.HoardChestRetry.GetOrCreate(position);
		floor.HoardChestRetry.Observe(MakeChest(position, 777u, Treasure.TreasureState.Unopened, Treasure.TreasureFlags.None), T0, 0);
		Assert.Equal(HoardChestLifecycleState.RevealedUnopened, entry.State);
		floor.ObserveHoardCount(1);
		Assert.Equal(HoardChestLifecycleState.ExternallyCompleted, entry.State);
		Assert.False(floor.HoardChestRetry.HasPending);
		Assert.False(floor.IsChestCompleted(777u));
	}

	[Fact]
	public void Manual_hoard_count_completion_releases_pending_chest_without_claiming_auto_success()
	{
		Vector3 position = Vector3.Zero;
		FloorKnowledge floor = NewFloor();
		HoardChestRetryEntry entry = floor.HoardChestRetry.GetOrCreate(position);
		floor.HoardChestRetry.Observe(MakeChest(position, 777u, Treasure.TreasureState.Unopened, Treasure.TreasureFlags.None), T0, 0);
		entry.RecordFailure(navigationFailure: false, interrupted: false, "retry", T0);
		Assert.True(floor.HoardChestRetry.HasPending);
		floor.ObserveHoardCount(1);
		Assert.Equal(HoardChestLifecycleState.ExternallyCompleted, entry.State);
		Assert.False(floor.HoardChestRetry.HasPending);
		Assert.True(floor.HoardChestRetry.HasResolvedOrExhausted);
		Assert.False(floor.IsChestCompleted(777u));
		OpenChestOp op = CreateOp(position, entry);
		FloorFacts facts = Facts(position);
		Assert.Equal(OpStatus.PolicySkipped, op.Tick(in facts, new FakeNativeBoundary(), T0.AddSeconds(4), new OpAuthority(true, 0.1f, 0f)));
	}

	[Fact]
	public void Manual_hoard_completion_during_navigation_retry_releases_old_task()
	{
		Vector3 position = Vector3.Zero;
		FloorKnowledge floor = NewFloor();
		HoardChestRetryEntry entry = floor.HoardChestRetry.GetOrCreate(position);
		entry.RecordFailure(navigationFailure: true, interrupted: false, "navigation", T0);
		Assert.Equal(HoardChestLifecycleState.RetryPending, entry.State);
		floor.ObserveHoardCount(1);
		Assert.False(floor.HasPendingHoardChest);
		Assert.Equal(HoardChestLifecycleState.ExternallyCompleted, entry.State);
	}

	[Fact]
	public void Manual_hoard_completion_during_combat_pause_releases_old_task()
	{
		Vector3 position = Vector3.Zero;
		FloorKnowledge floor = NewFloor();
		HoardChestRetryEntry entry = floor.HoardChestRetry.GetOrCreate(position);
		entry.RecordFailure(navigationFailure: false, interrupted: true, "combat", T0);
		Assert.Equal(HoardChestLifecycleState.RetryPending, entry.State);
		floor.ObserveHoardCount(1);
		Assert.False(floor.HasPendingHoardChest);
		Assert.Equal(HoardChestLifecycleState.ExternallyCompleted, entry.State);
	}

	[Fact]
	public void Hoard_count_completion_wins_even_when_the_chest_object_remains_unopened()
	{
		Vector3 position = Vector3.Zero;
		FloorKnowledge floor = NewFloor();
		HoardChestRetryEntry entry = floor.HoardChestRetry.GetOrCreate(position);
		floor.HoardChestRetry.Observe(MakeChest(position, 777u, Treasure.TreasureState.Unopened, Treasure.TreasureFlags.None), T0, 0);
		entry.RecordFailure(navigationFailure: false, interrupted: false, "retry", T0);
		floor.ObserveHoardCount(1);
		Assert.Equal(HoardChestLifecycleState.ExternallyCompleted, entry.State);
		floor.HoardChestRetry.Observe(MakeChest(position, 777u, Treasure.TreasureState.Unopened, Treasure.TreasureFlags.None), T0.AddSeconds(1), 1);
		Assert.Equal(HoardChestLifecycleState.ExternallyCompleted, entry.State);
		Assert.False(floor.HoardChestRetry.HasPending);
	}

	[Fact]
	public void Externally_completed_chest_can_be_skipped_even_if_the_object_is_gone_and_at_target()
	{
		Vector3 position = Vector3.Zero;
		FloorKnowledge floor = NewFloor();
		HoardChestRetryEntry entry = floor.HoardChestRetry.GetOrCreate(position);
		entry.RecordFailure(navigationFailure: true, interrupted: false, "navigation", T0);
		floor.ObserveHoardCount(1);
		OpenChestOp op = CreateOp(position, entry);
		FakeNativeBoundary boundary = new FakeNativeBoundary { TargetMissing = true };
		FloorFacts facts = Facts(position);
		Assert.Equal(OpStatus.PolicySkipped, op.Tick(in facts, boundary, T0.AddSeconds(4), new OpAuthority(true, 0.1f, 0f)));
		Assert.False(floor.HasPendingHoardChest);
	}

	[Fact]
	public void External_completion_lets_exit_after_hoard_decide_without_restart()
	{
		Vector3 position = Vector3.Zero;
		FloorKnowledge floor = NewFloor();
		HoardChestRetryEntry entry = floor.HoardChestRetry.GetOrCreate(position);
		entry.RecordFailure(navigationFailure: false, interrupted: false, "retry", T0);
		ExitPolicyController exit = new ExitPolicyController();
		Assert.False(exit.ShouldExitAfterHoard(0, floor, T0));
		floor.ObserveHoardCount(1);
		Assert.True(exit.ShouldExitAfterHoard(1, floor, T0.AddSeconds(1)));
		Assert.True(floor.HoardChestRetry.HasResolvedOrExhausted);
	}

	[Fact]
	public void Banded_failure_reaches_retry_tracker_without_entering_failed_work_cache()
	{
		RunKnowledge knowledge = new RunKnowledge();
		FloorKnowledge floor = knowledge.BeginFloor(1L, 4u, 21, 0, 0);
		ObjectiveSiteDriver driver = new ObjectiveSiteDriver();
		driver.ConfigureWork(null!, knowledge, () => default, (_, _) => { }, _ => true);
		Dictionary<string, long> attempts = (Dictionary<string, long>)(typeof(ObjectiveSiteDriver).GetField("_attempts", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(driver) ?? throw new InvalidOperationException("attempt map unavailable"));
		attempts["chest:1"] = 1L;
		ObjectiveSite site = new ObjectiveSite(1, ObjectiveSiteKind.ConfirmedChest, 0, Vector3.Zero, 0f, 0f, ObjectiveSiteStatus.Open, null, FloorChestKind.Banded, "chest:1", 777uL);
		driver.ReportWorkOutcome(new SiteWorkToken(1L, "chest:1", 1L), site, SiteWorkOutcome.Failed, FailureKind.Unreachable, null, null, null);
		HoardChestRetryEntry? entry = floor.HoardChestRetry.Find(Vector3.Zero);
		Assert.NotNull(entry);
		System.Collections.IDictionary failed = (System.Collections.IDictionary)(typeof(ObjectiveSiteDriver).GetField("_failedWorkKeys", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(driver) ?? throw new InvalidOperationException("failed key map unavailable"));
		Assert.False(failed.Contains("chest:1"));
	}

	[Fact]
	public void One_hoard_increment_does_not_complete_two_independent_pending_targets()
	{
		FloorKnowledge floor = NewFloor();
		HoardChestRetryEntry first = floor.HoardChestRetry.GetOrCreate(Vector3.Zero);
		HoardChestRetryEntry second = floor.HoardChestRetry.GetOrCreate(new Vector3(10f, 0f, 0f));
		first.RecordFailure(navigationFailure: false, interrupted: false, "first", T0);
		second.RecordFailure(navigationFailure: false, interrupted: false, "second", T0);
		first.MarkActive();
		floor.ObserveHoardCount(1);
		Assert.Equal(HoardChestLifecycleState.ExternallyCompleted, first.State);
		Assert.Equal(HoardChestLifecycleState.RetryPending, second.State);
		Assert.True(floor.HoardChestRetry.HasPending);
	}

	[Fact]
	public void Cancelled_history_is_not_completed_when_current_target_completes()
	{
		FloorKnowledge floor = NewFloor();
		HoardChestRetryEntry current = floor.HoardChestRetry.GetOrCreate(Vector3.Zero);
		HoardChestRetryEntry cancelled = floor.HoardChestRetry.GetOrCreate(new Vector3(10f, 0f, 0f));
		current.RecordFailure(navigationFailure: false, interrupted: false, "current", T0);
		cancelled.MarkCancelled("history", T0, historical: true);
		current.MarkActive();
		floor.ObserveHoardCount(1);
		Assert.Equal(HoardChestLifecycleState.ExternallyCompleted, current.State);
		Assert.Equal(HoardChestLifecycleState.Cancelled, cancelled.State);
	}

	[Fact]
	public void Cancelled_current_target_is_completed_by_manual_hoard_count()
	{
		FloorKnowledge floor = NewFloor();
		HoardChestRetryEntry entry = floor.HoardChestRetry.GetOrCreate(Vector3.Zero);
		floor.HoardChestRetry.Observe(MakeChest(Vector3.Zero, 777u, Treasure.TreasureState.Unopened, Treasure.TreasureFlags.None), T0, 0);
		Assert.True(floor.HoardChestRetry.CancelPending(Vector3.Zero, "work-cancelled", T0.AddSeconds(1)));
		Assert.True(floor.HasPendingHoardChest);
		floor.ObserveHoardCount(1);
		Assert.Equal(HoardChestLifecycleState.ExternallyCompleted, entry.State);
		Assert.False(floor.HasPendingHoardChest);
	}

	[Fact]
	public void Historical_cancelled_does_not_block_after_current_target_completes()
	{
		FloorKnowledge floor = NewFloor();
		HoardChestRetryEntry current = floor.HoardChestRetry.GetOrCreate(Vector3.Zero);
		HoardChestRetryEntry history = floor.HoardChestRetry.GetOrCreate(new Vector3(10f, 0f, 0f));
		current.RecordFailure(navigationFailure: false, interrupted: false, "current", T0);
		history.MarkCancelled("history", T0, historical: true);
		current.MarkActive();
		floor.ObserveHoardCount(1);
		Assert.Equal(HoardChestLifecycleState.ExternallyCompleted, current.State);
		Assert.Equal(HoardChestLifecycleState.Cancelled, history.State);
		Assert.True(history.IsHistoricalCancelled);
		Assert.False(floor.HasPendingHoardChest);
		ExitPolicyController exit = new ExitPolicyController();
		Assert.False(exit.ShouldExitAfterHoard(0, floor, T0));
		Assert.True(exit.ShouldExitAfterHoard(1, floor, T0.AddSeconds(1)));
	}

	[Fact]
	public void Temporary_cancelled_target_still_protects_exit_until_completed()
	{
		FloorKnowledge floor = NewFloor();
		HoardChestRetryEntry entry = floor.HoardChestRetry.GetOrCreate(Vector3.Zero);
		entry.RecordFailure(navigationFailure: false, interrupted: false, "failed", T0);
		Assert.True(floor.HoardChestRetry.CancelPending(Vector3.Zero, "replanned", T0.AddSeconds(1)));
		Assert.True(floor.HasPendingHoardChest);
		ExitPolicyController exit = new ExitPolicyController();
		Assert.False(exit.ShouldExitAfterHoard(0, floor, T0));
		Assert.False(exit.ShouldExitAfterHoard(1, floor, T0.AddSeconds(1)));
	}

	[Fact]
	public void Hoard_count_5_to_4_to_5_does_not_complete_pending_target()
	{
		FloorKnowledge floor = new FloorKnowledge(2L, 4u, 21, 0, 5);
		HoardChestRetryEntry entry = floor.HoardChestRetry.GetOrCreate(Vector3.Zero);
		entry.RecordFailure(navigationFailure: false, interrupted: false, "retry", T0);
		floor.ObserveHoardCount(4);
		floor.ObserveHoardCount(5);
		Assert.Equal(HoardChestLifecycleState.RetryPending, entry.State);
		Assert.True(floor.HasPendingHoardChest);
	}

	[Fact]
	public void Hoard_count_5_to_4_to_6_is_real_increase_and_completes_once()
	{
		FloorKnowledge floor = new FloorKnowledge(2L, 4u, 21, 0, 5);
		HoardChestRetryEntry entry = floor.HoardChestRetry.GetOrCreate(Vector3.Zero);
		entry.RecordFailure(navigationFailure: false, interrupted: false, "retry", T0);
		floor.ObserveHoardCount(4);
		floor.ObserveHoardCount(6);
		Assert.Equal(HoardChestLifecycleState.ExternallyCompleted, entry.State);
		floor.ObserveHoardCount(5);
		floor.ObserveHoardCount(6);
		Assert.Equal(HoardChestLifecycleState.ExternallyCompleted, entry.State);
	}

	[Fact]
	public void Pending_count_attribution_recovers_when_object_evidence_arrives()
	{
		FloorKnowledge floor = NewFloor();
		floor.ObserveHoardCount(1);
		Assert.True(floor.HasPendingAttribution);
		HoardChestRetryEntry entry = floor.HoardChestRetry.GetOrCreate(Vector3.Zero);
		entry.RecordFailure(navigationFailure: false, interrupted: false, "retry", T0);
		floor.ObserveHoardCount(1);
		Assert.Equal(HoardChestLifecycleState.ExternallyCompleted, entry.State);
		Assert.False(floor.HasPendingAttribution);
	}

	[Fact]
	public void Hoard_count_5_to_6_to_5_to_6_does_not_duplicate_completion()
	{
		FloorKnowledge floor = new FloorKnowledge(2L, 4u, 21, 0, 5);
		HoardChestRetryEntry entry = floor.HoardChestRetry.GetOrCreate(Vector3.Zero);
		entry.RecordFailure(navigationFailure: false, interrupted: false, "retry", T0);
		floor.ObserveHoardCount(6);
		Assert.Equal(HoardChestLifecycleState.ExternallyCompleted, entry.State);
		floor.ObserveHoardCount(5);
		floor.ObserveHoardCount(6);
		Assert.Equal(HoardChestLifecycleState.ExternallyCompleted, entry.State);
		Assert.False(floor.HasPendingAttribution);
	}

	[Fact]
	public void New_floor_resets_high_water_and_pending_attribution()
	{
		FloorKnowledge oldFloor = new FloorKnowledge(2L, 4u, 21, 0, 0);
		oldFloor.ObserveHoardCount(1);
		Assert.True(oldFloor.HasPendingAttribution);
		FloorKnowledge newFloor = new FloorKnowledge(3L, 4u, 22, 0, 5);
		Assert.Equal(5, newFloor.HighestHoardCount);
		Assert.False(newFloor.HasPendingAttribution);
		newFloor.ObserveHoardCount(4);
		Assert.Equal(5, newFloor.HighestHoardCount);
	}

	[Fact]
	public void Non_banded_chests_do_not_enter_hoard_retry_lifecycle()
	{
		FloorKnowledge floor = NewFloor();
		foreach (FloorChestKind kind in new[] { FloorChestKind.Gold, FloorChestKind.Silver, FloorChestKind.Bronze })
		{
			FloorObjectEvidence chestObject = new FloorObjectEvidence(0, 0x1234uL, 999u, 100u, Vector3.Zero, true, "Treasure", 0);
			FloorChestEvidence chest = new FloorChestEvidence(chestObject, kind, true, NativeTreasureCompletionKind.TreasureState, Treasure.TreasureState.Unopened, Treasure.TreasureFlags.None);
			Assert.False(floor.HoardChestRetry.Observe(chest, T0, 0));
		}
		Assert.False(floor.HoardChestRetry.HasPending);
		Assert.False(floor.HasPendingHoardChest);
	}

	[Fact]
	public void Hoard_count_decrease_then_increase_does_not_duplicate_completion()
	{
		FloorKnowledge floor = new FloorKnowledge(2L, 4u, 21, 0, 5);
		HoardChestRetryEntry entry = floor.HoardChestRetry.GetOrCreate(Vector3.Zero);
		entry.RecordFailure(navigationFailure: false, interrupted: false, "retry", T0);
		floor.ObserveHoardCount(4);
		Assert.Equal(HoardChestLifecycleState.RetryPending, entry.State);
		floor.ObserveHoardCount(6);
		Assert.Equal(HoardChestLifecycleState.ExternallyCompleted, entry.State);
		floor.ObserveHoardCount(5);
		floor.ObserveHoardCount(6);
		Assert.Equal(HoardChestLifecycleState.ExternallyCompleted, entry.State);
	}

	[Fact]
	public void Unrelated_hoard_count_increase_does_not_complete_a_distant_target()
	{
		FloorKnowledge floor = NewFloor();
		HoardChestRetryEntry entry = floor.HoardChestRetry.GetOrCreate(Vector3.Zero);
		entry.RecordFailure(navigationFailure: false, interrupted: false, "retry", T0);
		floor.SetExactHoard(new Vector3(50f, 0f, 0f), null);
		floor.ObserveHoardCount(1);
		Assert.Equal(HoardChestLifecycleState.RetryPending, entry.State);
		Assert.True(floor.HoardChestRetry.HasPending);
	}

	[Fact]
	public void Fifty_meter_target_is_not_completed_over_three_frames()
	{
		FloorKnowledge floor = NewFloor();
		HoardChestRetryEntry entry = floor.HoardChestRetry.GetOrCreate(Vector3.Zero);
		entry.RecordFailure(navigationFailure: false, interrupted: false, "retry", T0);
		floor.SetExactHoard(new Vector3(50f, 0f, 0f), null);
		for (int frame = 0; frame < 3; frame++)
		{
			floor.ObserveHoardCount(1);
			Assert.Equal(HoardChestLifecycleState.RetryPending, entry.State);
			Assert.True(floor.HasPendingAttribution);
			Assert.True(floor.HasPendingHoardChest);
		}
	}

	[Fact]
	public void Fifty_meter_target_is_not_completed_over_one_hundred_frames()
	{
		FloorKnowledge floor = NewFloor();
		HoardChestRetryEntry entry = floor.HoardChestRetry.GetOrCreate(Vector3.Zero);
		entry.RecordFailure(navigationFailure: false, interrupted: false, "retry", T0);
		floor.SetExactHoard(new Vector3(50f, 0f, 0f), null);
		for (int frame = 0; frame < 100; frame++)
		{
			floor.ObserveHoardCount(1);
		}
		Assert.Equal(HoardChestLifecycleState.RetryPending, entry.State);
		Assert.Equal(1, floor.PendingAttributionCount);
		Assert.True(floor.HasPendingHoardChest);
	}

	[Fact]
	public void Cleared_exact_position_does_not_remove_delayed_event_constraint()
	{
		FloorKnowledge floor = NewFloor();
		HoardChestRetryEntry entry = floor.HoardChestRetry.GetOrCreate(Vector3.Zero);
		entry.RecordFailure(navigationFailure: false, interrupted: false, "retry", T0);
		floor.SetExactHoard(new Vector3(50f, 0f, 0f), null);
		floor.ObserveHoardCount(1);
		Assert.Null(floor.ExactHoardPosition);
		floor.ObserveHoardCount(1);
		Assert.Equal(HoardChestLifecycleState.RetryPending, entry.State);
	}

	[Fact]
	public void Delayed_attribution_completes_late_matching_target()
	{
		FloorKnowledge floor = NewFloor();
		floor.SetExactHoard(Vector3.Zero, 0);
		floor.ObserveHoardCount(1);
		Assert.True(floor.HasPendingAttribution);
		HoardChestRetryEntry entry = floor.HoardChestRetry.GetOrCreate(Vector3.Zero);
		entry.RecordFailure(navigationFailure: false, interrupted: false, "retry", T0);
		floor.ObserveHoardCount(1);
		Assert.Equal(HoardChestLifecycleState.ExternallyCompleted, entry.State);
		Assert.False(floor.HasPendingAttribution);
	}

	[Fact]
	public void Unrelated_late_target_is_not_completed_by_old_event()
	{
		FloorKnowledge floor = NewFloor();
		floor.SetExactHoard(new Vector3(50f, 0f, 0f), null);
		floor.ObserveHoardCount(1);
		HoardChestRetryEntry late = floor.HoardChestRetry.GetOrCreate(Vector3.Zero);
		late.RecordFailure(navigationFailure: false, interrupted: false, "late", T0);
		floor.ObserveHoardCount(1);
		Assert.Equal(HoardChestLifecycleState.RetryPending, late.State);
		Assert.True(floor.HasPendingAttribution);
	}

	[Fact]
	public void Delayed_attribution_success_updates_floor_revision()
	{
		FloorKnowledge floor = NewFloor();
		floor.ObserveHoardCount(1);
		HoardChestRetryEntry entry = floor.HoardChestRetry.GetOrCreate(Vector3.Zero);
		entry.RecordFailure(navigationFailure: false, interrupted: false, "retry", T0);
		long before = floor.Revision;
		Assert.True(floor.ObserveHoardCount(1));
		Assert.True(floor.Revision > before);
		Assert.Equal(HoardChestLifecycleState.ExternallyCompleted, entry.State);
	}

	[Fact]
	public void Attribution_log_throttle_blocks_repeat_and_allows_reason_change()
	{
		Assert.True(FloorKnowledge.ShouldEmitAttributionLog(false, DateTime.MinValue, string.Empty, "same", T0));
		Assert.False(FloorKnowledge.ShouldEmitAttributionLog(false, T0, "same", "same", T0.AddSeconds(1)));
		Assert.True(FloorKnowledge.ShouldEmitAttributionLog(false, T0, "same", "changed", T0.AddSeconds(1)));
		Assert.True(FloorKnowledge.ShouldEmitAttributionLog(false, T0, "same", "same", T0.AddSeconds(5)));
		Assert.True(FloorKnowledge.ShouldEmitAttributionLog(true, T0, "same", "same", T0.AddSeconds(1)));
	}

	[Fact]
	public void Attribution_log_throttle_does_not_clear_pending_event()
	{
		FloorKnowledge floor = NewFloor();
		HoardChestRetryEntry entry = floor.HoardChestRetry.GetOrCreate(Vector3.Zero);
		entry.RecordFailure(navigationFailure: false, interrupted: false, "retry", T0);
		floor.SetExactHoard(new Vector3(50f, 0f, 0f), null);
		for (int frame = 0; frame < 100; frame++)
		{
			floor.ObserveHoardCount(1);
		}
		Assert.Equal(1, floor.PendingAttributionCount);
		Assert.Equal(HoardChestLifecycleState.RetryPending, entry.State);
	}

	[Fact]
	public void Manual_completion_still_clears_pending_after_attribution_changes()
	{
		FloorKnowledge floor = NewFloor();
		HoardChestRetryEntry entry = floor.HoardChestRetry.GetOrCreate(Vector3.Zero);
		floor.HoardChestRetry.Observe(MakeChest(Vector3.Zero, 777u, Treasure.TreasureState.Unopened, Treasure.TreasureFlags.None), T0, 0);
		entry.RecordFailure(navigationFailure: false, interrupted: false, "retry", T0);
		floor.ObserveHoardCount(1);
		Assert.Equal(HoardChestLifecycleState.ExternallyCompleted, entry.State);
		Assert.False(floor.HasPendingHoardChest);
		Assert.False(floor.IsChestCompleted(777u));
	}

	[Fact]
	public void Historical_cancelled_and_interruption_recovery_still_work()
	{
		FloorKnowledge floor = NewFloor();
		HoardChestRetryEntry current = floor.HoardChestRetry.GetOrCreate(Vector3.Zero);
		HoardChestRetryEntry history = floor.HoardChestRetry.GetOrCreate(new Vector3(10f, 0f, 0f));
		current.RecordFailure(navigationFailure: true, interrupted: true, "Unreachable", T0, HoardInterruptionFlags.InCombat);
		history.MarkCancelled("history", T0, historical: true);
		current.RecordFailure(navigationFailure: false, interrupted: true, "Blocked", T0.AddSeconds(1), HoardInterruptionFlags.ActionsBlocked);
		floor.ObserveHoardCount(1);
		Assert.Equal(HoardChestLifecycleState.ExternallyCompleted, current.State);
		Assert.Equal(HoardChestLifecycleState.Cancelled, history.State);
		Assert.False(floor.HasPendingHoardChest);
	}

	[Fact]
	public void Retry_pending_blocks_after_hoard_and_exhausted_allows_it()
	{
		Vector3 position = Vector3.Zero;
		FloorKnowledge floor = NewFloor();
		HoardChestRetryEntry floorEntry = floor.HoardChestRetry.GetOrCreate(position);
		floor.HoardChestRetry.Observe(MakeChest(position, 777u, Treasure.TreasureState.Unopened, Treasure.TreasureFlags.None), T0, 1);
		ExitPolicyController exit = new ExitPolicyController();
		Assert.False(exit.ShouldExitAfterHoard(0, floor, T0));
		floorEntry.RecordFailure(navigationFailure: false, interrupted: false, "test", T0);
		Assert.Equal(HoardChestLifecycleState.RetryPending, floorEntry.State);
		Assert.False(exit.ShouldExitAfterHoard(1, floor, T0.AddSeconds(1)));
		floorEntry.MarkExhausted("test", T0.AddSeconds(2));
		Assert.True(exit.ShouldExitAfterHoard(1, floor, T0.AddSeconds(3)));
		Assert.Equal(HoardChestLifecycleState.ExhaustedUnconfirmed, floorEntry.State);
		Assert.False(floor.IsChestCompleted(777u));
	}

	[Fact]
	public void After_hoard_waits_for_short_object_refresh_grace()
	{
		FloorKnowledge floor = NewFloor();
		ExitPolicyController exit = new ExitPolicyController();
		Assert.False(exit.ShouldExitAfterHoard(0, floor, T0));
		Assert.False(exit.ShouldExitAfterHoard(1, floor, T0));
		Assert.False(exit.ShouldExitAfterHoard(1, floor, T0.AddSeconds(1)));
		HoardChestRetryEntry lateEntry = floor.HoardChestRetry.GetOrCreate(Vector3.Zero);
		Assert.False(exit.ShouldExitAfterHoard(1, floor, T0.AddSeconds(4)));
		lateEntry.MarkExhausted("test", T0.AddSeconds(4));
		Assert.True(exit.ShouldExitAfterHoard(1, floor, T0.AddSeconds(4.1)));
	}

	[Fact]
	public void New_floor_clears_hoard_state_and_initializes_baseline()
	{
		Vector3 position = Vector3.Zero;
		FloorKnowledge oldFloor = new FloorKnowledge(1L, 4u, 1, -1, 0);
		oldFloor.HoardChestRetry.GetOrCreate(position).MarkExhausted("old", T0);
		FloorKnowledge newFloor = new FloorKnowledge(2L, 4u, 2, 0, 5);
		Assert.Equal(5, newFloor.LatestHoardCount);
		Assert.False(newFloor.HoardAcquired);
		Assert.False(newFloor.HoardChestRetry.HasPending);
		Assert.False(newFloor.HoardChestRetry.HasResolvedOrExhausted);
		Assert.Null(newFloor.HoardChestRetry.Find(position));
		Assert.False(newFloor.ObserveHoardCount(5));
		Assert.False(newFloor.HoardAcquired);
	}

	[Fact]
	public void Fourth_interaction_failure_exhausts_without_marking_completed()
	{
		HoardChestRetryTracker tracker = new HoardChestRetryTracker(1);
		HoardChestRetryEntry entry = tracker.GetOrCreate(Vector3.Zero);
		for (int i = 0; i < 3; i++)
		{
			entry.RecordFailure(navigationFailure: false, interrupted: false, "test", T0.AddSeconds(i));
			Assert.Equal(HoardChestLifecycleState.RetryPending, entry.State);
		}
		entry.RecordFailure(navigationFailure: false, interrupted: false, "test", T0.AddSeconds(4));
		Assert.Equal(HoardChestLifecycleState.ExhaustedUnconfirmed, entry.State);
		Assert.NotEqual(HoardChestLifecycleState.ConfirmedCompleted, entry.State);
	}

	[Fact]
	public void Native_treasure_completion_does_not_accept_opening_state()
	{
		NativeTreasureCompletionSnapshot opening = new NativeTreasureCompletionSnapshot(true, 1u, 1L, true, 1u, 2L, true, NativeTreasureCompletionKind.TreasureState, true, 1, 0);
		NativeTreasureCompletionSnapshot opened = opening with { State = 2 };
		NativeTreasureCompletionSnapshot openedFlag = opening with { State = 0, Flags = 1 };
		Assert.False(NativeTreasureCompletionPlanner.Decide(opening).Complete);
		Assert.True(NativeTreasureCompletionPlanner.Decide(opened).Complete);
		Assert.True(NativeTreasureCompletionPlanner.Decide(openedFlag).Complete);
	}

	[Fact]
	public void Opening_state_is_not_opened_but_opened_state_is()
	{
		Assert.False(NativeTreasureCompletionPlanner.IsOpenedState(1, 0));
		Assert.True(NativeTreasureCompletionPlanner.IsOpenedState(2, 0));
		Assert.True(NativeTreasureCompletionPlanner.IsOpenedState(0, 1));
		Vector3 position = Vector3.Zero;
		HoardChestRetryTracker tracker = new HoardChestRetryTracker(1);
		HoardChestRetryEntry entry = tracker.GetOrCreate(position);
		Assert.False(tracker.Observe(MakeChest(position, 777u, Treasure.TreasureState.Opening, Treasure.TreasureFlags.None), T0, 0));
		Assert.NotEqual(HoardChestLifecycleState.ConfirmedCompleted, entry.State);
		Assert.True(tracker.Observe(MakeChest(position, 777u, Treasure.TreasureState.Opened, Treasure.TreasureFlags.None), T0.AddSeconds(1), 0));
		Assert.Equal(HoardChestLifecycleState.ConfirmedCompleted, entry.State);
	}

	private static FloorKnowledge NewFloor()
	{
		return new FloorKnowledge(1L, 4u, 1, -1, 0);
	}

	private static OpenChestOp CreateOp(Vector3 position, HoardChestRetryEntry? entry)
	{
		return new OpenChestOp(new ChestInteractionTarget(position, FloorChestKind.Banded), default(SiteWorkToken), 1, null, entry);
	}

	private static FloorFacts Facts(Vector3 playerPosition, bool inCombat = false, bool dead = false)
	{
		return new FloorFacts(1, 0, new Observation<int>(0, T0, 1L), playerPosition, ActorPose.Ordinary(playerPosition, dead, inCombat), inCombat, dead, false, null);
	}

	private static FloorChestEvidence MakeChest(Vector3 position, uint entityId, Treasure.TreasureState state, Treasure.TreasureFlags flags)
	{
		FloorObjectEvidence objectEvidence = new FloorObjectEvidence(0, 0x1234uL + entityId, entityId, HoardChestRetryEntry.BandedChestBaseId, position, true, "Treasure", 0);
		return new FloorChestEvidence(objectEvidence, FloorChestKind.Banded, true, NativeTreasureCompletionKind.TreasureState, state, flags);
	}

	private static void SetPrivateField<T>(object instance, string name, T value)
	{
		FieldInfo field = instance.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic);
		Assert.NotNull(field);
		field.SetValue(instance, value);
	}

	private sealed class FakeWorkOp : FloorOperation
	{
		internal FakeWorkOp()
			: base(FloorObjectiveKind.FinishCombatBeforePassage, 5, 1)
		{
			Claim = MoveClaim.To(5, new Vector3(1f, 0f, 0f));
		}

		internal override OpStatus Tick(in FloorFacts facts, INativeBoundary native, DateTime now, in OpAuthority authority)
		{
			return OpStatus.Running;
		}
	}

	private sealed class FakeNativeBoundary : INativeBoundary
	{
		public ChestPositionObservation Observation { get; set; }

		public bool TargetMissing { get; set; }

		public bool CanStart { get; set; } = true;

		public float Remaining { get; set; } = 20f;

		public SiteSearchBoundary? Search => null;

		public NavResult Execute(IClaimVerb? verb)
		{
			return new NavResult(NavOutcome.Pending);
		}

		public NavOutcome Navigate(Vector3 dest, float arrivalRadius)
		{
			return NavOutcome.Pending;
		}

		public void CancelMovement()
		{
		}

		public bool IsChestAccepted(ChestInteractionAttempt attempt, FloorObjectEvidenceSnapshot? evidence, out ChestLifecycleSnapshot snapshot)
		{
			snapshot = default(ChestLifecycleSnapshot);
			return false;
		}

		public bool IsChestTargetMissing(ChestInteractionAttempt attempt, FloorObjectEvidenceSnapshot? evidence)
		{
			return TargetMissing;
		}

		public bool TryChestInteract(ChestInteractionAttempt attempt, FloorObjectEvidenceSnapshot evidence, out ChestLifecycleSnapshot snapshot, out bool retry)
		{
			snapshot = default(ChestLifecycleSnapshot);
			retry = false;
			return false;
		}

		public float ChestOpenTimeoutSeconds(ChestInteractionTarget waypoint)
		{
			return 30f;
		}

		public bool CanStartChest(ChestInteractionAttempt attempt)
		{
			return CanStart;
		}

		public ChestPositionObservation ObserveChestPosition(ChestInteractionAttempt attempt, FloorObjectEvidenceSnapshot? evidence)
		{
			return Observation;
		}

		public ChestOvercapProgress ResolveChestOvercap(ChestInteractionAttempt attempt)
		{
			return ChestOvercapProgress.Ready;
		}

		public EnemyChaseTarget? ChaseTarget(Vector3 playerPos, bool allowNewTargets)
		{
			return null;
		}

		public float? RemainingDistance(Vector3 destination, float arrivalRadius)
		{
			return Remaining;
		}
	}

    [Theory,InlineData(false),InlineData(true)]
    public void Terminal_skip_retires_only_one_site_for_this_floor_even_when_evidence_refreshes(bool external)
    {
        var knowledge=new RunKnowledge();
        var floor=knowledge.BeginFloor(11,2,21,1,0);
        using var driver=new ObjectiveSiteDriver();
        int retired=0;
        driver.ConfigureWork(null!,knowledge,()=>default,(kind,_)=>{if(kind=="chest-work-skipped")retired++;},_=>false);
        var site=new ObjectiveSite(1,ObjectiveSiteKind.ConfirmedChest,0,Vector3.Zero,0,0,
            ObjectiveSiteStatus.Open,null,external?FloorChestKind.Banded:FloorChestKind.Gold,"chest:777");
        var other=site with {Key="chest:778",Position=new(7,0,0)};
        var commit=typeof(ObjectiveSiteDriver).GetMethod("CommitHead",BindingFlags.Instance|BindingFlags.NonPublic)!;
        void Bind(ObjectiveSite s) => commit.Invoke(driver,new object[]{s});
        Bind(site);
        var token=driver.HeadToken;
        Assert.Equal(site,driver.Head);
        driver.CommitProtected=true;
        if(external)
        {
            floor.HoardChestRetry.Observe(MakeChest(Vector3.Zero,777,Treasure.TreasureState.Unopened,Treasure.TreasureFlags.None),T0,0);
            floor.ObserveHoardCount(1);
            Assert.Equal(HoardChestLifecycleState.ExternallyCompleted,floor.HoardChestRetry.Find(Vector3.Zero)!.State);
        }
        driver.ReportWorkOutcome(token,site,SiteWorkOutcome.PolicySkipped,null,null,null,null);
        Assert.Null(driver.Head);
        Assert.False(driver.CommitProtected);
        Assert.False(floor.IsChestCompleted(777));
        for(int i=0;i<40;i++) Bind(site with { Position=new Vector3(1.5f,0,0),Id=-3 });
        Assert.Null(driver.Head);
        Bind(other);
        driver.ReportWorkOutcome(token,site,SiteWorkOutcome.PolicySkipped,null,null,null,null);
        Assert.Equal(other,driver.Head);
        Assert.Equal(1,retired);
        var next=knowledge.BeginFloor(12,2,22,1,0);
        Assert.False(ObjectiveSiteDriver.SkipForFloor(next,site));
        Bind(site);
        Assert.Equal(site,driver.Head);
    }

    [Fact]
    public void Inventory_deferral_remains_recoverable_and_cancellation_is_not_a_skip()
    {
        var knowledge=new RunKnowledge();
        var floor=knowledge.BeginFloor(8,2,21,1,0);
        using var driver=new ObjectiveSiteDriver();
        driver.ConfigureWork(null!,knowledge,()=>default,(_,_)=>{},_=>false);
        var site=new ObjectiveSite(1,ObjectiveSiteKind.ConfirmedChest,0,Vector3.Zero,0,0,
            ObjectiveSiteStatus.Open,null,FloorChestKind.Silver,"chest:852");
        var commit=typeof(ObjectiveSiteDriver).GetMethod("CommitHead",BindingFlags.Instance|BindingFlags.NonPublic)!;
        commit.Invoke(driver,new object[]{site});
        driver.ReportWorkOutcome(driver.HeadToken,site,SiteWorkOutcome.Cancelled,null,null,null,null);
        Assert.False(ObjectiveSiteDriver.SkipForFloor(floor,site));
        commit.Invoke(driver,new object[]{site});
        var attempt=new ChestInteractionAttempt(new ChestInteractionTarget(site.Position,site.Chest))
            { PendingSilverOvercapStoneRowId=4,EntityId=852 };
        driver.ReportWorkOutcome(driver.HeadToken,site,SiteWorkOutcome.PolicySkipped,null,null,attempt,null);
        Assert.False(floor.IsChestCompleted(852));
        Assert.False(ObjectiveSiteDriver.SkipForFloor(floor,site));
        Assert.True(ObjectiveSiteDriver.CapacityRetry(attempt));
        Assert.Null(driver.TakeChestOvercapObservation(site.Key));
    }


    [Fact]
    public void Revival_parks_chest_without_recording_loot_or_spending_another_attempt()
    {
        var entry=new HoardChestRetryTracker(1).GetOrCreate(Vector3.One);
        var op=CreateOp(Vector3.One,entry);
        var pipeline=new CoordPipeline((_,_)=>{});
        var token=new SiteWorkToken(1,"chest:21",2);
        var operations=(Dictionary<SiteWorkToken,FloorOperation>)typeof(CoordPipeline)
            .GetField("_workOperations",BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(pipeline)!;
        operations.Add(token,op);
        SetPrivateField(pipeline,"_objectiveOp",op);
        SetPrivateField(pipeline,"_boundToken",token);
        SetPrivateField(pipeline,"_selectedObjective",op.Objective);
        SetPrivateField(pipeline,"_lastWinner",op);
        Assert.Same(op,pipeline.ActiveChestOp);
        var state=entry.State;
        var tries=op.Attempts;
        pipeline.ParkForRevival();
        pipeline.ParkForRevival();
        Assert.False(pipeline.HasObjectiveOperation);
        Assert.Null(pipeline.ActiveChestAttempt);
        Assert.Equal(FloorObjectiveKind.None,pipeline.SelectedObjective);
        Assert.Equal("none",pipeline.MovementOwner);
        Assert.Same(op,operations[token]);
        Assert.Equal(tries,op.Attempts);
        Assert.Equal(state,entry.State);
        pipeline.Reset();
    }

}
