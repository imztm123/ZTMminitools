// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-23.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;
using System.Collections;
using System.Collections.Generic;
using System.Numerics;
using System.Reflection;
using System.Text.Json;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Runtime;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Dalamud.Coord;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;
using MasterPlayer.MechanicRuntime;
using Xunit;

namespace FsdInteractionChecks;

public sealed class Batch9OpenChestRecoveryTests
{
	private static readonly DateTime T0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
	private static readonly Vector3 Chest = Vector3.Zero;

	[Fact]
	public void Fallback_direct_interaction_does_not_require_navigation_arrival()
	{
		List<(string Event, object Data)> events = new List<(string, object)>();
		FakeNativeBoundary boundary = new FakeNativeBoundary
		{
			Observation = Observation(Chest, inRange: false, CombatSight.Clear, CombatSight.Clear, hasYOffset: false),
			AcceptOnInteract = true
		};
		OpenChestOp op = CreateOp(events);

		Assert.Equal(OpStatus.Running, op.Tick(Facts(new Vector3(10.5f, 0f, 0f)), boundary, T0, Authority()));
		Assert.True(op.OnNavUnreachable(CreateExhaustion(Chest), T0.AddSeconds(0.1), boundary, inCombat: false, playerDead: false));
		boundary.Observation = Observation(Chest, inRange: true, CombatSight.Clear, CombatSight.Clear, hasYOffset: false);
		Assert.Equal(OpStatus.Running, op.Tick(Facts(new Vector3(0.14f, 0f, 0f)), boundary, T0.AddSeconds(0.2), Authority()));
		Assert.Equal(OpStatus.Running, op.Tick(Facts(new Vector3(0.14f, 0f, 0f)), boundary, T0.AddSeconds(0.3), Authority()));

		Assert.Equal(1, boundary.TryChestInteractCalls);
		Assert.Null(op.Failure);
		Assert.Null(op.Claim.Verb);
		Assert.Equal(OpStatus.Succeeded, op.Tick(Facts(new Vector3(0.14f, 0f, 0f)), boundary, T0.AddSeconds(0.4), Authority()));
		Assert.Contains(events, e => e.Event == "chest-interaction-gate");
	}

	[Fact]
	public void Second_navigation_unreachable_after_real_displacement_enters_verify_instead_of_failing()
	{
		FakeNativeBoundary boundary = new FakeNativeBoundary
		{
			Observation = Observation(Chest, inRange: false, CombatSight.Clear, CombatSight.Clear, hasYOffset: false),
			AcceptOnInteract = true
		};
		OpenChestOp op = CreateOp();
		Assert.Equal(OpStatus.Running, op.Tick(Facts(new Vector3(10.5f, 0f, 0f)), boundary, T0, Authority()));
		Assert.True(op.OnNavUnreachable(CreateExhaustion(Chest), T0.AddSeconds(0.1), boundary, inCombat: false, playerDead: false));
		Assert.Equal(OpStatus.Running, op.Tick(Facts(new Vector3(0.5f, 0f, 0f)), boundary, T0.AddSeconds(0.2), Authority()));
		Assert.True(op.OnNavUnreachable(CreateExhaustion(Chest), T0.AddSeconds(0.25), boundary, inCombat: false, playerDead: false));
		Assert.Null(op.Failure);

		boundary.Observation = Observation(Chest, inRange: true, CombatSight.Clear, CombatSight.Clear, hasYOffset: false);
		Assert.Equal(OpStatus.Running, op.Tick(Facts(new Vector3(0.14f, 0f, 0f)), boundary, T0.AddSeconds(0.3), Authority()));
		Assert.Equal(1, boundary.TryChestInteractCalls);
		Assert.Null(op.Failure);
	}

	[Fact]
	public void Far_blocked_sight_triggers_temporary_zero_after_fallback_resample()
	{
		List<(string Event, object Data)> events = new List<(string, object)>();
		FakeNativeBoundary boundary = new FakeNativeBoundary
		{
			Observation = Observation(Chest, inRange: false, CombatSight.Blocked, CombatSight.Clear, hasYOffset: true, sightBlocked: true)
		};
		OpenChestOp op = CreateOp(events);

		Assert.Equal(OpStatus.Running, op.Tick(Facts(new Vector3(10.5f, 0f, 0f)), boundary, T0, Authority()));
		Assert.True(op.OnNavUnreachable(CreateExhaustion(Chest), T0.AddSeconds(0.1), boundary, inCombat: false, playerDead: false));
		Assert.Equal(0, boundary.BeginTemporaryZeroOffsetCalls);

		boundary.Observation = Observation(Chest, inRange: true, CombatSight.Clear, CombatSight.Blocked, hasYOffset: true, sightBlocked: true);
		Assert.Equal(OpStatus.Running, op.Tick(Facts(new Vector3(0.14f, 0f, 0f)), boundary, T0.AddSeconds(0.2), Authority()));
		Assert.Equal(OpStatus.Running, op.Tick(Facts(new Vector3(0.14f, 0f, 0f)), boundary, T0.AddSeconds(0.3), Authority()));

		Assert.Equal(1, boundary.BeginTemporaryZeroOffsetCalls);
		Assert.Contains(events, e => e.Event == "chest-fallback-state");
	}

	[Fact]
	public void Post_fallback_temp_zero_sync_step_then_direct_interact()
	{
		FakeNativeBoundary boundary = new FakeNativeBoundary
		{
			Observation = Observation(Chest, inRange: false, CombatSight.Blocked, CombatSight.Clear, hasYOffset: true, sightBlocked: true),
			NearbyPoint = new Vector3(0.45f, 0f, 0f),
			AcceptOnInteract = true
		};
		OpenChestOp op = CreateOp();
		Assert.Equal(OpStatus.Running, op.Tick(Facts(new Vector3(10.5f, 0f, 0f)), boundary, T0, Authority()));
		Assert.True(op.OnNavUnreachable(CreateExhaustion(Chest), T0.AddSeconds(0.1), boundary, inCombat: false, playerDead: false));
		boundary.Observation = Observation(Chest, inRange: true, CombatSight.Clear, CombatSight.Blocked, hasYOffset: true, sightBlocked: true);
		Assert.Equal(OpStatus.Running, op.Tick(Facts(new Vector3(0.14f, 0f, 0f)), boundary, T0.AddSeconds(0.2), Authority()));
		Assert.Equal(OpStatus.Running, op.Tick(Facts(new Vector3(0.14f, 0f, 0f)), boundary, T0.AddSeconds(0.3), Authority()));

		Assert.Equal(1, boundary.BeginTemporaryZeroOffsetCalls);
		Assert.Equal(1, boundary.TryFindNearbyStandPointCalls);
		boundary.Observation = Observation(Chest, inRange: true, CombatSight.Clear, CombatSight.Clear, hasYOffset: false);
		Assert.Equal(OpStatus.Running, op.Tick(Facts(new Vector3(0.45f, 0f, 0f)), boundary, T0.AddSeconds(0.4), Authority()));
		Assert.Equal(1, boundary.TryChestInteractCalls);
		Assert.Null(op.Failure);
	}

	[Fact]
	public void Post_fallback_unknown_sight_waits_then_fails_without_hanging()
	{
		FakeNativeBoundary boundary = new FakeNativeBoundary
		{
			Observation = Observation(Chest, inRange: false, CombatSight.Clear, CombatSight.Clear, hasYOffset: false)
		};
		OpenChestOp op = CreateOp();
		Assert.Equal(OpStatus.Running, op.Tick(Facts(new Vector3(10.5f, 0f, 0f)), boundary, T0, Authority()));
		Assert.True(op.OnNavUnreachable(CreateExhaustion(Chest), T0.AddSeconds(0.1), boundary, inCombat: false, playerDead: false));
		boundary.Observation = Observation(Chest, inRange: true, CombatSight.Unknown, CombatSight.Unknown, hasYOffset: false);
		Assert.Equal(OpStatus.Running, op.Tick(Facts(new Vector3(0.14f, 0f, 0f)), boundary, T0.AddSeconds(0.2), Authority()));

		Assert.Equal(OpStatus.Running, op.Tick(Facts(new Vector3(0.14f, 0f, 0f)), boundary, T0.AddSeconds(0.3), Authority()));
		Assert.Equal(OpStatus.Running, op.Tick(Facts(new Vector3(0.14f, 0f, 0f)), boundary, T0.AddSeconds(0.7), Authority()));
		Assert.Equal(OpStatus.Failed, op.Tick(Facts(new Vector3(0.14f, 0f, 0f)), boundary, T0.AddSeconds(1.1), Authority()));
		Assert.Equal(FailureKind.Unreachable, op.Failure);
	}

	[Fact]
	public void Post_fallback_blocked_sight_fails_and_releases_temporary_zero()
	{
		List<(string Event, object Data)> events = new List<(string, object)>();
		FakeNativeBoundary boundary = new FakeNativeBoundary
		{
			Observation = Observation(Chest, inRange: false, CombatSight.Clear, CombatSight.Blocked, hasYOffset: true)
		};
		OpenChestOp op = CreateOp(events);
		Assert.Equal(OpStatus.Running, op.Tick(Facts(new Vector3(10.5f, 0f, 0f)), boundary, T0, Authority()));
		Assert.True(op.OnNavUnreachable(CreateExhaustion(Chest), T0.AddSeconds(0.1), boundary, inCombat: false, playerDead: false));
		Assert.Equal(1, boundary.BeginTemporaryZeroOffsetCalls);
		boundary.Observation = Observation(Chest, inRange: true, CombatSight.Blocked, CombatSight.Blocked, hasYOffset: true, sightBlocked: true);
		Assert.Equal(OpStatus.Running, op.Tick(Facts(new Vector3(0.14f, 0f, 0f)), boundary, T0.AddSeconds(0.2), Authority()));
		Assert.Equal(OpStatus.Running, op.Tick(Facts(new Vector3(0.14f, 0f, 0f)), boundary, T0.AddSeconds(0.3), Authority()));

		Assert.Equal(OpStatus.Failed, op.Tick(Facts(new Vector3(0.14f, 0f, 0f)), boundary, T0.AddSeconds(1.1), Authority()));
		Assert.Equal(FailureKind.Unreachable, op.Failure);
		Assert.Equal(1, boundary.EndTemporaryZeroOffsetCalls);
		Assert.Contains(events, e => e.Event == "chest-interaction-gate");
	}

	[Fact]
	public void Direct_interaction_wait_timeout_fails_unreachable_and_releases_temporary_zero()
	{
		List<(string Event, object Data)> events = new List<(string, object)>();
		FakeNativeBoundary boundary = new FakeNativeBoundary
		{
			Observation = Observation(Chest, inRange: false, CombatSight.Clear, CombatSight.Blocked, hasYOffset: true),
			TimeoutSeconds = 0.2f,
			AcceptOnInteract = false
		};
		OpenChestOp op = CreateOp(events);
		Assert.Equal(OpStatus.Running, op.Tick(Facts(new Vector3(10.5f, 0f, 0f)), boundary, T0, Authority()));
		Assert.True(op.OnNavUnreachable(CreateExhaustion(Chest), T0.AddSeconds(0.1), boundary, inCombat: false, playerDead: false));
		boundary.Observation = Observation(Chest, inRange: true, CombatSight.Clear, CombatSight.Clear, hasYOffset: false);
		Assert.Equal(OpStatus.Running, op.Tick(Facts(new Vector3(0.14f, 0f, 0f)), boundary, T0.AddSeconds(0.2), Authority()));
		Assert.Equal(OpStatus.Running, op.Tick(Facts(new Vector3(0.14f, 0f, 0f)), boundary, T0.AddSeconds(0.3), Authority()));
		Assert.Equal(1, boundary.TryChestInteractCalls);

		Assert.Equal(OpStatus.Failed, op.Tick(Facts(new Vector3(0.14f, 0f, 0f)), boundary, T0.AddSeconds(1.1), Authority()));
		Assert.Equal(FailureKind.Unreachable, op.Failure);
		Assert.Equal(1, boundary.EndTemporaryZeroOffsetCalls);
		Assert.Contains(events, e => e.Event == "chest-interaction-gate"
			&& JsonSerializer.Serialize(e.Data).Contains("direct-interact-timeout", StringComparison.Ordinal));
	}

	[Fact]
	public void Fallback_timeout_while_already_in_chest_interact_range_verifies_and_opens_instead_of_exhausting()
	{
		List<(string Event, object Data)> events = new List<(string, object)>();
		FakeNativeBoundary boundary = new FakeNativeBoundary
		{
			Observation = Observation(Chest, inRange: false, CombatSight.Clear, CombatSight.Blocked, hasYOffset: true),
			AcceptOnInteract = true
		};
		OpenChestOp op = CreateOp(events);
		Assert.Equal(OpStatus.Running, op.Tick(Facts(new Vector3(5.75f, 0f, 0f)), boundary, T0, Authority()));
		Assert.True(op.OnNavUnreachable(CreateExhaustion(Chest), T0.AddSeconds(0.1), boundary, inCombat: false, playerDead: false));

		// Player moves right up to 0.75m (within 2.0m interact range, but outside 0.25m fallback stop radius)
		// and FallbackTimeoutSeconds (3s) elapses.
		boundary.Observation = Observation(Chest, inRange: true, CombatSight.Clear, CombatSight.Clear, hasYOffset: false);
		Assert.Equal(OpStatus.Running, op.Tick(Facts(new Vector3(0.75f, 0f, 0f)), boundary, T0.AddSeconds(3.2), Authority()));
		Assert.Null(op.Failure);
		Assert.Contains(events, e => e.Event == "chest-fallback-state"
			&& JsonSerializer.Serialize(e.Data).Contains("fallback-timeout-in-range-verify", StringComparison.Ordinal));

		// Next tick verifies clear sight and directly interacts with the Banded Hoard chest.
		OpStatus status = op.Tick(Facts(new Vector3(0.75f, 0f, 0f)), boundary, T0.AddSeconds(3.3), Authority());
		if (status != OpStatus.Succeeded)
		{
			status = op.Tick(Facts(new Vector3(0.75f, 0f, 0f)), boundary, T0.AddSeconds(3.4), Authority());
		}
		Assert.Equal(OpStatus.Succeeded, status);
		Assert.True(boundary.TryChestInteractCalls >= 1);
		Assert.True(boundary.EndTemporaryZeroOffsetCalls >= 1);
	}

	[Fact]
	public void Silver_full_waits_for_inventory_then_dispatches_again_to_same_chest_before_acceptance()
	{
		var op = new OpenChestOp(new ChestInteractionTarget(Chest, FloorChestKind.Silver));
		var boundary = new FakeNativeBoundary { Observation = Observation(Chest, true, CombatSight.Clear, CombatSight.Clear, false),
			AcceptOnInteract = true, TimeoutSeconds = 1 };
		var facts = Facts(Chest);
		op.Tick(facts, boundary, T0, Authority());
		op.OnNavArrived();
		op.Tick(facts, boundary, T0.AddMilliseconds(100), Authority());
		Assert.Equal(1, boundary.TryChestInteractCalls);
		var attempt = op.ActiveChestAttempt!;
		attempt.EntityId = 1073751202;
		attempt.PendingSilverOvercapStoneRowId = 2;
		attempt.SilverReliefIssued = true;
		Assert.Equal(OpStatus.Running, op.Tick(facts, boundary, T0.AddSeconds(2), Authority()));
		Assert.Equal(1, boundary.TryChestInteractCalls);
		boundary.SilverSpace = true;
		op.Tick(facts, boundary, T0.AddSeconds(3), Authority());
		op.OnNavArrived();
		Assert.Equal(OpStatus.Running, op.Tick(facts, boundary, T0.AddSeconds(3.1), Authority()));
		Assert.Equal(2, boundary.TryChestInteractCalls);
		Assert.Equal(1073751202u, boundary.RetryEntity);
		Assert.Equal(OpStatus.Succeeded, op.Tick(facts, boundary, T0.AddSeconds(3.2), Authority()));
	}

    [Fact]
    public void Pending_silver_reopen_survives_twenty_seconds_of_combat_without_another_spend()
    {
        var op = new OpenChestOp(new ChestInteractionTarget(Chest, FloorChestKind.Silver));
        var boundary = new FakeNativeBoundary { Observation = Observation(Chest, true, CombatSight.Clear, CombatSight.Clear, false),
            AcceptOnInteract=true, TimeoutSeconds=1 };
        var facts=Facts(Chest);
        op.Tick(facts,boundary,T0,Authority());
        op.OnNavArrived();
        op.Tick(facts,boundary,T0.AddMilliseconds(100),Authority());
        var attempt=op.ActiveChestAttempt!;
        attempt.EntityId=1073751202;
        attempt.PendingSilverOvercapStoneRowId=2;
        attempt.SilverReliefIssued=true;
        op.Tick(facts,boundary,T0.AddSeconds(1),Authority());
        for(int i=2;i<=22;i++)
            Assert.Equal(OpStatus.Running,op.Tick(Facts(Chest,true),boundary,T0.AddSeconds(i),Authority()));
        Assert.Equal(1,boundary.TryChestInteractCalls);
        boundary.SilverSpace=true;
        op.Tick(facts,boundary,T0.AddSeconds(23),Authority());
        op.OnNavArrived();
        op.Tick(facts,boundary,T0.AddSeconds(23.1),Authority());
        Assert.Equal(2,boundary.TryChestInteractCalls);
        Assert.Equal(1073751202u,boundary.RetryEntity);
        Assert.Equal(OpStatus.Succeeded,op.Tick(facts,boundary,T0.AddSeconds(23.2),Authority()));
    }

	[Fact]
	public void Silver_reopened_but_full_again_is_deferred_and_never_spends_a_second_time()
	{
		var op = new OpenChestOp(new ChestInteractionTarget(Chest, FloorChestKind.Silver));
		var attempt = op.ActiveChestAttempt!;
		attempt.EntityId = 1073751202;
		attempt.NativeDispatchCount = 2;
		attempt.SilverReliefIssued = true;
		attempt.SilverReopenDispatched = true;
		Assert.True(attempt.ObserveSilver(5));
		var boundary = new FakeNativeBoundary { SilverSpace = true };
		Assert.Equal(OpStatus.PolicySkipped, op.Tick(Facts(Chest),boundary,T0,Authority()));
		Assert.True(attempt.SilverCapacityDeferred);
		Assert.Null(op.Failure);
		Assert.Equal(0,boundary.TryChestInteractCalls);
		Assert.Equal(0,boundary.Spends);
	}

	[Fact]
	public void Silver_full_without_inventory_refresh_does_not_loop_or_report_success()
	{
		var op = new OpenChestOp(new ChestInteractionTarget(Chest, FloorChestKind.Silver));
		var attempt = op.ActiveChestAttempt!;
		attempt.EntityId = 42;
		attempt.PendingSilverOvercapStoneRowId = 1;
		attempt.SilverReliefIssued = true;
		var boundary = new FakeNativeBoundary();
		Assert.Equal(OpStatus.Running, op.Tick(Facts(Chest), boundary, T0, Authority()));
		Assert.Equal(OpStatus.PolicySkipped, op.Tick(Facts(Chest), boundary, T0.AddSeconds(13), Authority()));
		Assert.True(attempt.SilverCapacityDeferred);
		Assert.Null(op.Failure);
		Assert.Equal(0, boundary.TryChestInteractCalls);
	}

	[Fact]
	public void First_silver_completion_is_ignored_until_new_dispatch_and_new_matching_evidence()
	{
		var chest = new FsdChestInteraction(new FsdSettings(), new RunOptionsProvider(new RunOptions { OpenSilver = true }));
		var attempt = new ChestInteractionAttempt(new ChestInteractionTarget(Chest, FloorChestKind.Silver))
		{
			EntityId = 42, PendingSilverOvercapStoneRowId = 2, EvidenceSequenceAtStart = 1
		};
		var obj = new FloorObjectEvidence(0, 42, 42, 2007357, Chest, false, "Treasure", 0);
		var old = new FloorChestEvidence(obj, FloorChestKind.Silver, true, NativeTreasureCompletionKind.TreasureState,
			(FFXIVClientStructs.FFXIV.Client.Game.Object.Treasure.TreasureState)2, 0);
		var evidence = Facts(Chest).Evidence! with { RefreshSequence = 2, Chests = new[] { old } };
		Assert.False(chest.Observe(attempt, evidence).Decision.Complete);
		attempt.PrepareSilverReopen();
		Assert.False(chest.Observe(attempt, evidence).Decision.Complete);
		attempt.AwaitingSilverReopen = false;
		attempt.EvidenceSequenceAtStart = 2;
		Assert.False(chest.Observe(attempt, evidence).Decision.Complete);
		Assert.False(chest.Observe(attempt, evidence with { RefreshSequence = 3,
			Chests = new[] { old with { Object = obj with { EntityId = 43 } } } }).Decision.Complete);
		Assert.True(chest.Observe(attempt, evidence with { RefreshSequence = 3 }).Decision.Complete);
	}

	    [Theory]
    [InlineData(4u,true)]
    [InlineData(10u,false)]
    public void Tracked_gold_capacity_beats_early_completion_and_preserves_target_over_combat(uint raw,bool allowed)
    {
        var op=new OpenChestOp(new ChestInteractionTarget(Chest,FloorChestKind.Gold));
        var boundary=new FakeNativeBoundary { Observation=Observation(Chest,true,CombatSight.Clear,CombatSight.Clear,false),
            AcceptOnInteract=true,TimeoutSeconds=10 };
        var facts=Facts(Chest);
        op.Tick(facts,boundary,T0,Authority());
        op.OnNavArrived();
        op.Tick(facts,boundary,T0.AddMilliseconds(100),Authority());
        Assert.Equal(1,boundary.TryChestInteractCalls);
        var a=op.ActiveChestAttempt!;
        var r=new GoldReceipt();
        r.BindFloor(2,1,1);
        r.Begin(a,42,100);r.End(a,true);
        a.EntityId=42;a.NativeDispatchCount=1;
        Assert.Equal("recorded",r.Observe(a,2,1,1,new(7222,raw,0,1){Sequence=1},200));
        op.OnNavArrived(); // arrival is consumed on each coordination tick
        var status=op.Tick(facts,boundary,T0.AddSeconds(1),Authority());
        if(!allowed){
            Assert.Equal(OpStatus.PolicySkipped,status);
            Assert.False(r.Spent);
            Assert.Equal(1,boundary.TryChestInteractCalls);
            return;
        }
        Assert.True(r.Spent);
        Assert.Equal(OpStatus.Running,status);
        for(int i=2;i<=22;i++)Assert.Equal(OpStatus.Running,op.Tick(Facts(Chest,true),boundary,T0.AddSeconds(i),Authority()));
        Assert.Equal(1,boundary.TryChestInteractCalls);
        boundary.GoldCount=2;
        op.Tick(facts,boundary,T0.AddSeconds(23),Authority());
        op.OnNavArrived();
        Assert.Equal(OpStatus.Running,op.Tick(facts,boundary,T0.AddSeconds(23.1),Authority()));
        Assert.Equal(42u,boundary.RetryEntity);
        Assert.Equal(2,boundary.TryChestInteractCalls);
        Assert.Equal(1,boundary.Spends);
        Assert.Equal(OpStatus.Succeeded,op.Tick(facts,boundary,T0.AddSeconds(23.2),Authority()));
    }

    [Theory]
    [InlineData(FloorChestKind.Gold)]
    [InlineData(FloorChestKind.Silver)]
    [InlineData(FloorChestKind.Bronze)]
    [InlineData(FloorChestKind.Banded)]
    public void Pre_contact_wait_does_not_spend_a_coffer_attempt_or_allow_a_fresh_pull(object kind)
    {
        var op=new OpenChestOp(new ChestInteractionTarget(Chest,(FloorChestKind)kind));
        var guard=new FloorPullGuard();
        var boundary=new FakeNativeBoundary
        {
            Observation=Observation(Chest,true,CombatSight.Clear,CombatSight.Clear,false),
            AcceptOnInteract=true
        };
        guard.Prepared(42,T0);
        var facts=Facts(Chest);
        for (int ms=0;ms<=2100;ms+=100)
        {
            var now=T0.AddMilliseconds(ms);
            boundary.AllowStart=guard.CanStartChest(now);
            var result=op.Tick(facts,boundary,now,Authority());
            guard.Observe(op,op.Objective,null,now);
            Assert.Equal(PullDecision.WaitForChest,guard.Decide(43,now));
            if (ms<2000)
            {
                Assert.Equal(OpStatus.Running,result);
                Assert.Equal(0,boundary.TryChestInteractCalls);
                Assert.Equal(0,op.Attempts);
            }
            if (boundary.TryChestInteractCalls>0) break;
            op.OnNavArrived();
        }
        Assert.Equal(1,boundary.TryChestInteractCalls);
    }

    private static OpenChestOp CreateOp(List<(string Event, object Data)>? events = null)
	{
		return new OpenChestOp(
			new ChestInteractionTarget(Chest, FloorChestKind.Banded),
			default(SiteWorkToken),
			1,
			null,
			null,
			() => true,
			record: events == null ? null : ((name, data) => events.Add((name, data))));
	}

	private static ChestPositionObservation Observation(Vector3 position, bool inRange, CombatSight normal, CombatSight offset, bool hasYOffset, bool sightBlocked = false)
	{
		return new ChestPositionObservation(
			true,
			false,
			inRange,
			sightBlocked || normal == CombatSight.Blocked || (hasYOffset && offset == CombatSight.Blocked),
			1073751202uL,
			position,
			new NavigationRange(2f),
			normal,
			offset,
			hasYOffset);
	}

	private static FloorFacts Facts(Vector3 playerPosition, bool inCombat = false, bool dead = false)
	{
		FloorObjectEvidenceSnapshot evidence = new FloorObjectEvidenceSnapshot(
			Available: true,
			Version: 1L,
			RefreshSequence: 1L,
			CapturedAtUtc: T0,
			PlayerPosition: playerPosition,
			ScannedObjectCount: 0,
			Chests: Array.Empty<FloorChestEvidence>(),
			HoardIndicators: Array.Empty<FloorHoardIndicatorEvidence>(),
			SightTrapIndicators: Array.Empty<FloorObjectEvidence>(),
			PassageActors: Array.Empty<FloorObjectEvidence>());
		return new FloorFacts(1, 0, new Observation<int>(0, T0, 1L), playerPosition, ActorPose.Ordinary(playerPosition, dead, inCombat), inCombat, dead, false, evidence);
	}

	private static OpAuthority Authority()
	{
		return new OpAuthority(true, 0.1f, 0f);
	}

	private static NavigationRegionExhaustion CreateExhaustion(Vector3 target)
	{
		Type navigationGridType = typeof(NavigationRegionExhaustion).Assembly.GetType("MasterPlayer.MechanicRuntime.INavigationGrid", throwOnError: true)!;
		ConstructorInfo constructor = typeof(NavigationRegionExhaustion).GetConstructor(
			BindingFlags.Instance | BindingFlags.NonPublic,
			null,
			new[] { navigationGridType, typeof(Vector3), typeof(float), typeof(BitArray) },
			null) ?? throw new InvalidOperationException("NavigationRegionExhaustion constructor unavailable.");
		return (NavigationRegionExhaustion)constructor.Invoke(new object?[] { null, target, 0f, new BitArray(1) });
	}

	private sealed class FakeNativeBoundary : INativeBoundary
	{
		internal ChestPositionObservation Observation { get; set; }

		internal bool SilverSpace;
        internal int GoldCount=3,Spends;
		internal uint RetryEntity;
		public ChestOvercapProgress ResolveChestOvercap(ChestInteractionAttempt attempt)
		{
			if (attempt.NeedsGoldRetry && !attempt.AwaitingReopen)
            {
                var r=attempt.Gold!;
                switch(r.Decide(GoldCount,false,r.Slot==3))
                {
                    case GoldStep.Skip: return ChestOvercapProgress.PolicySkipped;
                    case GoldStep.Spend: r.MarkSpent();Spends++;return ChestOvercapProgress.Waiting;
                    case GoldStep.Reopen: r.PrepareReopen(attempt);return ChestOvercapProgress.Ready;
                    default:return ChestOvercapProgress.Waiting;
                }
            }
            if (attempt.PendingSilverOvercapStoneRowId == null) return ChestOvercapProgress.Ready;
			if (!SilverSpace) return ChestOvercapProgress.Waiting;
			attempt.PrepareSilverReopen();
			return ChestOvercapProgress.Ready;
		}

		internal bool AcceptOnInteract { get; set; }

		internal float TimeoutSeconds { get; set; } = 30f;

		internal Vector3? NearbyPoint { get; set; }

		internal bool Accepted { get; private set; }

		internal int BeginTemporaryZeroOffsetCalls { get; private set; }

		internal int EndTemporaryZeroOffsetCalls { get; private set; }

		internal int TryChestInteractCalls { get; private set; }

		internal int ResetChestRegionCalls { get; private set; }

		internal int TryFindNearbyStandPointCalls { get; private set; }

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

		public void ResetChestRegion()
		{
			ResetChestRegionCalls++;
		}

		public void BeginTemporaryZeroOffset()
		{
			BeginTemporaryZeroOffsetCalls++;
		}

		public void EndTemporaryZeroOffset()
		{
			EndTemporaryZeroOffsetCalls++;
		}

		public bool TryFindNearbyStandPoint(Vector3 playerPosition, Vector3 chestPosition, float minDistance, float maxDistance, out Vector3 point)
		{
			TryFindNearbyStandPointCalls++;
			if (NearbyPoint.HasValue)
			{
				point = NearbyPoint.Value;
				return true;
			}
			point = default;
			return false;
		}

		public bool IsChestAccepted(ChestInteractionAttempt attempt, FloorObjectEvidenceSnapshot? evidence, out ChestLifecycleSnapshot snapshot)
		{
			snapshot = default;
			return Accepted;
		}

		public bool IsChestTargetMissing(ChestInteractionAttempt attempt, FloorObjectEvidenceSnapshot? evidence)
		{
			return false;
		}

		public bool TryChestInteract(ChestInteractionAttempt attempt, FloorObjectEvidenceSnapshot evidence, out ChestLifecycleSnapshot snapshot, out bool retry)
		{
			if (attempt.Gold is {AwaitingReopen:true} g)
            {
                RetryEntity=attempt.EntityId;
                g.Begin(attempt,RetryEntity,24000);g.End(attempt,true);
            }
            if (attempt.AwaitingSilverReopen)
			{
				RetryEntity = attempt.EntityId;
				attempt.AwaitingSilverReopen = false;
				attempt.SilverReopenDispatched = true;
			}
			TryChestInteractCalls++;
			Accepted = AcceptOnInteract;
			snapshot = default;
			retry = false;
			return true;
		}

		public float ChestOpenTimeoutSeconds(ChestInteractionTarget waypoint)
		{
			return TimeoutSeconds;
		}

		internal bool AllowStart = true;
        public bool CanStartChest(ChestInteractionAttempt attempt) => AllowStart;

		public ChestPositionObservation ObserveChestPosition(ChestInteractionAttempt attempt, FloorObjectEvidenceSnapshot? evidence)
		{
			return Observation;
		}

		public EnemyChaseTarget? ChaseTarget(Vector3 playerPos, bool allowNewTargets)
		{
			return null;
		}
	}
}
