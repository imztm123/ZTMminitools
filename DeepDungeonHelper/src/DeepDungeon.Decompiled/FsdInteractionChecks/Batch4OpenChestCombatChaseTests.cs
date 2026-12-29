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

	private static FloorFacts Facts(Vector3 playerPosition, bool inCombat = false, bool dead = false)
	{
		return new FloorFacts(1, 0, new Observation<int>(0, T0, 1L), playerPosition, ActorPose.Ordinary(playerPosition, dead, inCombat), inCombat, dead, false, null);
	}

	private sealed class FakeNativeBoundary : INativeBoundary
	{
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
			return Chase;
		}
	}
}
