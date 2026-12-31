using System;
using System.Numerics;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Dalamud.Coord;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using MasterPlayer.MechanicRuntime;
using Xunit;

namespace FsdInteractionChecks;

[Collection("MechanicExecutionState")]
public sealed class Batch4OpenChestCombatChaseTests
{
	private static readonly DateTime T0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

	[Fact]
	public void Closed_passage_does_not_permit_new_pulls_until_combat_ends()
	{
		var op = new ChaseMobsOp(FloorObjectiveKind.FinishCombatBeforePassage);
		var boundary = new FakeNativeBoundary();
		var combat = Facts(Vector3.Zero, inCombat: true);
		var authority = new OpAuthority(true, 0.1f, 0f);
		Assert.Equal(OpStatus.Running, op.Tick(in combat, boundary, T0, authority));
		Assert.False(boundary.LastAllowNewTargets);
		Assert.IsType<HoldVerb>(op.Claim.Verb);

		boundary.Chase = new EnemyChaseTarget(42, Vector3.One);
		op.Tick(in combat, boundary, T0.AddSeconds(1), authority);
		Assert.False(boundary.LastAllowNewTargets);
		Assert.Equal(42uL, Assert.IsType<AttackTargetVerb>(op.Claim.Verb).TargetId);
		Assert.False(Assert.IsType<AttackTargetVerb>(op.Claim.Verb).IsProactivePull);

		var idle = Facts(Vector3.Zero);
		op.Tick(in idle, boundary, T0.AddSeconds(2), authority);
		Assert.True(boundary.LastAllowNewTargets);
		Assert.True(Assert.IsType<AttackTargetVerb>(op.Claim.Verb).IsProactivePull);
	}

	[Fact]
	public void Paused_combat_chase_uses_aggro_target_without_spending_budget()
	{
		Vector3 waypoint = Vector3.Zero;
		HoardChestRetryEntry entry = new HoardChestRetryTracker(1).GetOrCreate(waypoint);
		OpenChestOp op = CreateOp(waypoint, entry);
		FakeNativeBoundary boundary = new FakeNativeBoundary
		{
			Chase = new EnemyChaseTarget(42uL, new Vector3(1f, 0f, 0f))
		};
		FloorFacts facts = Facts(new Vector3(5f, 0f, 0f), inCombat: true);
		for (int i = 0; i < 100; i++)
		{
			Assert.Equal(OpStatus.Running, op.Tick(in facts, boundary, T0.AddSeconds(i), new OpAuthority(true, 0.1f, 0f)));
			Assert.True(op.Claim.Verb is AttackTargetVerb);
			AttackTargetVerb attack = (AttackTargetVerb)op.Claim.Verb;
			Assert.False(attack.IsProactivePull);
			Assert.Equal(42uL, attack.TargetId);
			Assert.Equal(new Vector3(1f, 0f, 0f), attack.Position);
		}
		Assert.Equal(0.0, entry.ActiveSeconds, 6);
		Assert.Null(op.Failure);
		Assert.False(op.ProtectsCommit);
		Assert.Equal(100, boundary.ChaseCalls);
		Assert.False(boundary.LastAllowNewTargets);
		op.OnNavFailed(T0.AddSeconds(10));
		Assert.Equal(0, op.Attempts);
		Assert.Null(op.Failure);
	}

	[Fact]
	public void Paused_combat_chase_is_not_requested_for_dead_movement_blocked_or_masked()
	{
		Vector3 waypoint = Vector3.Zero;
		FakeNativeBoundary boundary = new FakeNativeBoundary
		{
			Chase = new EnemyChaseTarget(42uL, new Vector3(1f, 0f, 0f))
		};
		OpenChestOp deadOp = CreateOp(waypoint, null);
		FloorFacts dead = Facts(waypoint, inCombat: true, dead: true);
		Assert.Equal(OpStatus.Running, deadOp.Tick(in dead, boundary, T0, new OpAuthority(true, 0.1f, 0f)));
		Assert.Null(deadOp.Claim.Verb);

		OpenChestOp maskedOp = CreateOp(waypoint, null);
		FloorFacts normal = Facts(waypoint, inCombat: true);
		Assert.Equal(OpStatus.Running, maskedOp.Tick(in normal, boundary, T0, new OpAuthority(true, 0.1f, 0.2f)));
		Assert.Null(maskedOp.Claim.Verb);

		OpenChestOp restrictedOp = CreateOp(waypoint, null);
		try
		{
			MechanicExecutionState.Publish(ExecutionRestrictions.Movement);
			Assert.Equal(OpStatus.Running, restrictedOp.Tick(in normal, boundary, T0, new OpAuthority(true, 0.1f, 0f)));
			Assert.Null(restrictedOp.Claim.Verb);
		}
		finally
		{
			MechanicExecutionState.Publish(ExecutionRestrictions.None);
		}
		Assert.Equal(0, boundary.ChaseCalls);
	}

	[Fact]
	public void Paused_combat_chase_without_aggro_keeps_no_claim()
	{
		Vector3 waypoint = Vector3.Zero;
		OpenChestOp op = CreateOp(waypoint, null);
		FakeNativeBoundary boundary = new FakeNativeBoundary { Chase = null };
		FloorFacts facts = Facts(waypoint, inCombat: true);
		Assert.Equal(OpStatus.Running, op.Tick(in facts, boundary, T0, new OpAuthority(true, 0.1f, 0f)));
		Assert.Null(op.Claim.Verb);
		Assert.Equal(1, boundary.ChaseCalls);
		Assert.False(boundary.LastAllowNewTargets);
	}

	[Fact]
	public void Combat_chase_after_combat_resumes_chest_navigation()
	{
		Vector3 waypoint = Vector3.Zero;
		Vector3 playerAfterCombat = new Vector3(5f, 0f, 0f);
		HoardChestRetryEntry entry = new HoardChestRetryTracker(1).GetOrCreate(waypoint);
		OpenChestOp op = CreateOp(waypoint, entry);
		FakeNativeBoundary boundary = new FakeNativeBoundary
		{
			Chase = new EnemyChaseTarget(42uL, new Vector3(6f, 0f, 0f))
		};
		FloorFacts combat = Facts(playerAfterCombat, inCombat: true);
		for (int i = 0; i < 20; i++)
		{
			Assert.Equal(OpStatus.Running, op.Tick(in combat, boundary, T0.AddSeconds(i), new OpAuthority(true, 0.1f, 0f)));
			Assert.True(op.Claim.Verb is AttackTargetVerb);
		}
		int chaseCallsInCombat = boundary.ChaseCalls;
		FloorFacts resumed = Facts(playerAfterCombat, inCombat: false);
		Assert.Equal(OpStatus.Running, op.Tick(in resumed, boundary, T0.AddSeconds(30), new OpAuthority(true, 0.1f, 0f)));
		Assert.True(op.Claim.Verb is GoToVerb);
		Assert.Null(op.Failure);
		Assert.True(entry.ActiveSeconds > 0.0);
		Assert.Equal(chaseCallsInCombat, boundary.ChaseCalls);
	}

	private static OpenChestOp CreateOp(Vector3 waypoint, HoardChestRetryEntry? entry)
	{
		return new OpenChestOp(new ChestInteractionTarget(waypoint, FloorChestKind.Banded), default(SiteWorkToken), 1, null, entry);
	}

    private static readonly Vector3 RoomCenter = new(-299.8572f, 0, 379.6748f);
    private static readonly Vector3 Bridge = new(-298, 0, 351);
    private static readonly EnemyChaseTarget Distant = new(1073762939, new Vector3(-222.75f, 0, 461.94f));
    private static readonly OpAuthority Drive = new(true, 0.1f, 0f);
    private static FloorFacts BridgeFacts => Facts(Bridge) with { Floor = 81, RoomIndex = 17 };
    private static FakeNativeBoundary NewPatrol() => new()
    {
        SearchResult = new(true, new QuotaSearchRoom(17, RoomCenter)), Proactive = true
    };

    private static void LoseTarget(ChaseMobsOp op, FakeNativeBoundary native, FloorFacts facts,
        EnemyChaseTarget target, double seconds)
    {
        native.Chase = target;
        op.Tick(facts, native, T0.AddSeconds(seconds), Drive);
        Assert.IsType<AttackTargetVerb>(op.Claim.Verb);
        native.Chase = null;
        op.Tick(facts, native, T0.AddSeconds(seconds + 0.70), Drive);
    }

    [Fact]
    public void Floor81_bridge_reacquisition_does_not_reverse_another_patrol()
    {
        var log = new System.Collections.Generic.List<string>();
        var op = new ChaseMobsOp(FloorObjectiveKind.FinishCombatBeforePassage, (key, _) => log.Add(key));
        var b = NewPatrol();
        LoseTarget(op, b, BridgeFacts, Distant, 0);
        Assert.Equal(RoomCenter, Assert.IsType<GoToVerb>(op.Claim.Verb).Dest);
        LoseTarget(op, b, BridgeFacts, Distant, 1.61);
        b.Chase = Distant;
        op.Tick(BridgeFacts, b, T0.AddSeconds(3.6), Drive);
        Assert.False(b.LastAllowNewTargets);
        Assert.Equal(RoomCenter, Assert.IsType<GoToVerb>(op.Claim.Verb).Dest);
        var arrived = BridgeFacts with { PlayerPosition = RoomCenter };
        op.Tick(arrived, b, T0.AddSeconds(5), Drive);
        Assert.Null(b.CompletedRoom);
        op.Tick(arrived, b, T0.AddSeconds(6.1), Drive);
        Assert.Equal(17, b.CompletedRoom);
        Assert.True(b.Reached);
        Assert.Equal(new[] { "quota-search-commit", "quota-search-complete" }, log);
        op.Tick(arrived, b, T0.AddSeconds(6.2), Drive);
        Assert.True(b.LastAllowNewTargets);
        Assert.IsType<AttackTargetVerb>(op.Claim.Verb);
    }

    [Theory]
    [InlineData(17, 1, 135, 2)]
    [InlineData(18, 1073762939, 135, 2)]
    [InlineData(17, 1073762939, 25, 2)]
    [InlineData(17, 1073762939, 135, 10)]
    public void No_commit_for_different_target_room_short_range_or_late_loss(int room, uint id, float distance, double gap)
    {
        var op = new ChaseMobsOp(FloorObjectiveKind.FinishCombatBeforePassage);
        var b = NewPatrol();
        var facts = BridgeFacts with { RoomIndex = room };
        LoseTarget(op, b, BridgeFacts, Distant, 0);
        LoseTarget(op, b, facts, new(id, Bridge + distance * Vector3.UnitX), gap);
        b.Chase = Distant;
        op.Tick(facts, b, T0.AddSeconds(gap + 1), Drive);
        Assert.True(b.LastAllowNewTargets);
        Assert.IsType<AttackTargetVerb>(op.Claim.Verb);
    }

    [Theory]
    [InlineData("combat")]
    [InlineData("passage")]
    [InlineData("timeout")]
    [InlineData("suspend")]
    [InlineData("unavailable")]
    [InlineData("exhausted")]
    [InlineData("early-aggro")]
    public void Patrol_yields_to_real_aggro_passage_and_bounded_fallback(string reason)
    {
        var op = new ChaseMobsOp(FloorObjectiveKind.FinishCombatBeforePassage);
        var b = NewPatrol();
        LoseTarget(op, b, BridgeFacts, Distant, 0);
        if (reason is "unavailable" or "exhausted") b.SearchResult = new(reason == "exhausted", null);
        LoseTarget(op, b, BridgeFacts, Distant, 2);
        b.Chase = Distant;
        if (reason == "passage")
        {
            Assert.Equal(OpStatus.Succeeded, op.Tick(BridgeFacts with { PassageOpen = true }, b, T0.AddSeconds(3), Drive));
            Assert.Null(op.Claim.Verb);
            return;
        }
        if (reason is "combat" or "early-aggro")
        {
            b.Proactive = false;
            b.Chase = new EnemyChaseTarget(42, Bridge);
            op.Tick(BridgeFacts with { InCombat = reason == "combat" }, b, T0.AddSeconds(3), Drive);
            Assert.False(b.LastAllowNewTargets);
            var attack = Assert.IsType<AttackTargetVerb>(op.Claim.Verb);
            Assert.Equal(42UL, attack.TargetId);
            Assert.False(attack.IsProactivePull);
            return;
        }
        if (reason == "suspend") op.OnSuspended();
        op.Tick(BridgeFacts, b, T0.AddSeconds(reason == "timeout" ? 18 : 3), Drive);
        Assert.True(b.LastAllowNewTargets);
        Assert.Equal(reason == "exhausted", b.UsedFallback);
        Assert.IsType<AttackTargetVerb>(op.Claim.Verb);
    }

	private static FloorFacts Facts(Vector3 playerPosition, bool inCombat = false, bool dead = false)
	{
		return new FloorFacts(1, 0, new Observation<int>(0, T0, 1L), playerPosition, ActorPose.Ordinary(playerPosition, dead, inCombat), inCombat, dead, false, null);
	}

	private sealed class FakeNativeBoundary : INativeBoundary
	{
        internal bool Proactive, Reached, UsedFallback;
        internal int? CompletedRoom;
        internal QuotaSearchResult SearchResult;

        public QuotaSearchResult NextQuotaSearchRoom(Vector3 position) => SearchResult;
        public void CompleteQuotaSearchRoom(int room, bool reached) => (CompletedRoom, Reached) = (room, reached);
        public EnemyChaseTarget? ChaseAfterQuotaSearch(Vector3 position)
        {
            UsedFallback = true;
            return ChaseTarget(position, true);
        }

		internal EnemyChaseTarget? Chase { get; set; }

		internal int ChaseCalls { get; private set; }

		internal bool LastAllowNewTargets { get; private set; } = true;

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
			return false;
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

		public EnemyChaseTarget? ChaseTarget(Vector3 playerPos, bool allowNewTargets)
		{
			ChaseCalls++;
			LastAllowNewTargets = allowNewTargets;
			return Proactive && !allowNewTargets ? null : Chase;
		}
	}

    [Theory]
    [InlineData(1073762939,4,true)]
    [InlineData(1073762941,4,false)]
    [InlineData(1073762939,10,false)]
    public void Alternating_distant_losses_require_a_repeated_id_in_one_short_window(uint last, double gap, bool commit)
    {
        var op=new ChaseMobsOp(FloorObjectiveKind.FinishCombatBeforePassage);
        var b=NewPatrol();
        var other=new EnemyChaseTarget(1073762940,Bridge - Vector3.UnitX*115);
        LoseTarget(op,b,BridgeFacts,Distant,0);
        LoseTarget(op,b,BridgeFacts,other,2);
        LoseTarget(op,b,BridgeFacts,new(last,Bridge+Vector3.UnitX*110),gap);
        b.Chase=other;
        op.Tick(BridgeFacts,b,T0.AddSeconds(gap+1),Drive);
        Assert.Equal(!commit,b.LastAllowNewTargets);
        if(!commit) return;
        Assert.Equal(RoomCenter,Assert.IsType<GoToVerb>(op.Claim.Verb).Dest);
        b.Proactive=false;
        b.Chase=new EnemyChaseTarget(42,Bridge);
        op.Tick(BridgeFacts with { InCombat=true },b,T0.AddSeconds(gap+1.3),Drive);
        Assert.Equal(42UL,Assert.IsType<AttackTargetVerb>(op.Claim.Verb).TargetId);
        Assert.Equal(OpStatus.Succeeded,op.Tick(BridgeFacts with { PassageOpen=true },b,T0.AddSeconds(gap+2),Drive));
    }

}
