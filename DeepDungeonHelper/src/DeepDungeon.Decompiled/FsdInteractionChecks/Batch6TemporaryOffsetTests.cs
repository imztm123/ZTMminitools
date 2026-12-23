// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-22.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;
using System.Collections;
using System.Numerics;
using System.Reflection;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Dalamud.Coord;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;
using MasterPlayer.MechanicRuntime;
using NewFolder3;
using Xunit;

namespace FsdInteractionChecks;

public sealed class Batch6TemporaryOffsetTests
{
	private static readonly DateTime T0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

	[Fact]
	public void Temporary_zero_offset_is_runtime_only_and_never_rewrites_configured_offset()
	{
		Configuration configuration = new Configuration { MovementYSubtract = -7f };
		YAxisAdjustController controller = new YAxisAdjustController(configuration, null!, null!, null!);

		controller.BeginTemporaryZeroOffset();
		Assert.True(controller.TemporaryZeroOffsetActive);
		Assert.Equal(-7f, configuration.MovementYSubtract);

		controller.EndTemporaryZeroOffset();
		Assert.False(controller.TemporaryZeroOffsetActive);
		Assert.Equal(-7f, configuration.MovementYSubtract);
	}

	[Fact]
	public void Near_chest_unreachable_uses_small_real_step_and_starts_temporary_zero_offset()
	{
		Vector3 chest = new Vector3(0.988f, 0f, 0f);
		FakeNativeBoundary boundary = new FakeNativeBoundary
		{
			Observation = SightObservation(chest, CombatSight.Clear, CombatSight.Blocked, hasYOffset: true)
		};
		OpenChestOp op = CreateOp(chest, hoardMode: true);

		Assert.Equal(OpStatus.Running, op.Tick(Facts(Vector3.Zero), boundary, T0, Authority()));
		Assert.True(op.OnNavUnreachable(CreateExhaustion(chest), T0.AddSeconds(0.1), boundary, inCombat: false, playerDead: false));
		Assert.Equal(1, boundary.BeginTemporaryZeroOffsetCalls);
		Assert.Equal(0, boundary.EndTemporaryZeroOffsetCalls);

		Assert.Equal(OpStatus.Running, op.Tick(Facts(Vector3.Zero), boundary, T0.AddSeconds(0.2), Authority()));
		Assert.True(op.Claim.Verb is GoToVerb);
		GoToVerb fallback = (GoToVerb)op.Claim.Verb;
		Assert.Equal(chest, fallback.Dest);
		Assert.Equal(0.35f, fallback.Radius, 3);
		Assert.Null(op.Failure);
	}

	[Fact]
	public void Very_near_chest_unreachable_uses_nearby_stand_micro_step()
	{
		Vector3 chest = new Vector3(0.3f, 0f, 0f);
		Vector3 nearby = new Vector3(0.45f, 0f, 0f);
		FakeNativeBoundary boundary = new FakeNativeBoundary
		{
			Observation = SightObservation(chest, CombatSight.Clear, CombatSight.Blocked, hasYOffset: true),
			NearbyPoint = nearby
		};
		OpenChestOp op = CreateOp(chest, hoardMode: true);

		Assert.Equal(OpStatus.Running, op.Tick(Facts(Vector3.Zero), boundary, T0, Authority()));
		Assert.True(op.OnNavUnreachable(CreateExhaustion(chest), T0.AddSeconds(0.1), boundary, inCombat: false, playerDead: false));
		Assert.Equal(1, boundary.TryFindNearbyStandPointCalls);
		Assert.Equal(OpStatus.Running, op.Tick(Facts(Vector3.Zero), boundary, T0.AddSeconds(0.2), Authority()));
		Assert.True(op.Claim.Verb is GoToVerb);
		GoToVerb fallback = (GoToVerb)op.Claim.Verb;
		Assert.Equal(nearby, fallback.Dest);
		Assert.Equal(0.1f, fallback.Radius, 3);
	}

	[Fact]
	public void Temporary_zero_offset_requires_all_hidden_treasure_sight_conditions()
	{
		Vector3 chest = new Vector3(0.988f, 0f, 0f);
		Assert.Equal(0, BeginCount(chest, SightObservation(chest, CombatSight.Clear, CombatSight.Clear, hasYOffset: true), hoardMode: true, inCombat: false, playerDead: false, kind: FloorChestKind.Banded));
		Assert.Equal(0, BeginCount(chest, SightObservation(chest, CombatSight.Clear, CombatSight.Blocked, hasYOffset: false), hoardMode: true, inCombat: false, playerDead: false, kind: FloorChestKind.Banded));
		Assert.Equal(0, BeginCount(chest, SightObservation(chest, CombatSight.Blocked, CombatSight.Clear, hasYOffset: true), hoardMode: true, inCombat: false, playerDead: false, kind: FloorChestKind.Banded));
		Assert.Equal(0, BeginCount(chest, SightObservation(chest, CombatSight.Clear, CombatSight.Blocked, hasYOffset: true), hoardMode: false, inCombat: false, playerDead: false, kind: FloorChestKind.Banded));
		Assert.Equal(0, BeginCount(chest, SightObservation(chest, CombatSight.Clear, CombatSight.Blocked, hasYOffset: true), hoardMode: true, inCombat: true, playerDead: false, kind: FloorChestKind.Banded));
		Assert.Equal(0, BeginCount(chest, SightObservation(chest, CombatSight.Clear, CombatSight.Blocked, hasYOffset: true), hoardMode: true, inCombat: false, playerDead: true, kind: FloorChestKind.Banded));
		Assert.Equal(0, BeginCount(chest, SightObservation(chest, CombatSight.Clear, CombatSight.Blocked, hasYOffset: true), hoardMode: true, inCombat: false, playerDead: false, kind: FloorChestKind.Gold));
	}

	[Fact]
	public void Temporary_zero_offset_is_ended_on_retire_preempt_combat_timeout_and_success()
	{
		Vector3 chest = new Vector3(0.988f, 0f, 0f);
		FakeNativeBoundary retiredBoundary = BeginBoundary(chest);
		OpenChestOp retiredOp = CreateOp(chest, hoardMode: true);
		BeginTemporary(retiredOp, retiredBoundary, chest);
		retiredOp.OnRetired();
		Assert.Equal(1, retiredBoundary.EndTemporaryZeroOffsetCalls);

		FakeNativeBoundary preemptedBoundary = BeginBoundary(chest);
		OpenChestOp preemptedOp = CreateOp(chest, hoardMode: true);
		BeginTemporary(preemptedOp, preemptedBoundary, chest);
		preemptedOp.OnPreempted();
		Assert.Equal(1, preemptedBoundary.EndTemporaryZeroOffsetCalls);

		FakeNativeBoundary combatBoundary = BeginBoundary(chest);
		OpenChestOp combatOp = CreateOp(chest, hoardMode: true);
		BeginTemporary(combatOp, combatBoundary, chest);
		Assert.Equal(OpStatus.Running, combatOp.Tick(Facts(Vector3.Zero, inCombat: true), combatBoundary, T0.AddSeconds(0.2), Authority()));
		Assert.Equal(1, combatBoundary.EndTemporaryZeroOffsetCalls);

		FakeNativeBoundary timeoutBoundary = BeginBoundary(chest);
		OpenChestOp timeoutOp = CreateOp(chest, hoardMode: true);
		BeginTemporary(timeoutOp, timeoutBoundary, chest);
		Assert.Equal(OpStatus.Failed, timeoutOp.Tick(Facts(Vector3.Zero), timeoutBoundary, T0.AddSeconds(4), Authority()));
		Assert.Equal(1, timeoutBoundary.EndTemporaryZeroOffsetCalls);

		FakeNativeBoundary successBoundary = BeginBoundary(chest);
		OpenChestOp successOp = CreateOp(chest, hoardMode: true);
		BeginTemporary(successOp, successBoundary, chest);
		successBoundary.Accepted = true;
		Assert.Equal(OpStatus.Succeeded, successOp.Tick(Facts(Vector3.Zero), successBoundary, T0.AddSeconds(0.2), Authority()));
		Assert.Equal(1, successBoundary.EndTemporaryZeroOffsetCalls);
	}

	private static void BeginTemporary(OpenChestOp op, FakeNativeBoundary boundary, Vector3 chest)
	{
		Assert.Equal(OpStatus.Running, op.Tick(Facts(Vector3.Zero), boundary, T0, Authority()));
		Assert.True(op.OnNavUnreachable(CreateExhaustion(chest), T0.AddSeconds(0.1), boundary, inCombat: false, playerDead: false));
		Assert.Equal(1, boundary.BeginTemporaryZeroOffsetCalls);
	}

	private static FakeNativeBoundary BeginBoundary(Vector3 chest)
	{
		return new FakeNativeBoundary
		{
			Observation = SightObservation(chest, CombatSight.Clear, CombatSight.Blocked, hasYOffset: true)
		};
	}

	private static int BeginCount(Vector3 chest, ChestPositionObservation observation, bool hoardMode, bool inCombat, bool playerDead, FloorChestKind kind)
	{
		FakeNativeBoundary boundary = new FakeNativeBoundary { Observation = observation };
		OpenChestOp op = CreateOp(chest, hoardMode, kind);
		Assert.Equal(OpStatus.Running, op.Tick(Facts(Vector3.Zero, inCombat: inCombat, dead: playerDead), boundary, T0, Authority()));
		Assert.True(op.OnNavUnreachable(CreateExhaustion(chest), T0.AddSeconds(0.1), boundary, inCombat, playerDead));
		return boundary.BeginTemporaryZeroOffsetCalls;
	}

	private static OpenChestOp CreateOp(Vector3 chest, bool hoardMode, FloorChestKind kind = FloorChestKind.Banded)
	{
		return new OpenChestOp(
			new ChestInteractionTarget(chest, kind),
			default(SiteWorkToken),
			1,
			null,
			null,
			() => hoardMode);
	}

	private static ChestPositionObservation SightObservation(Vector3 chest, CombatSight normal, CombatSight offset, bool hasYOffset)
	{
		return new ChestPositionObservation(
			true,
			false,
			true,
			normal == CombatSight.Blocked || (hasYOffset && offset == CombatSight.Blocked),
			1uL,
			chest,
			new NavigationRange(2f),
			normal,
			offset,
			hasYOffset);
	}

	private static FloorFacts Facts(Vector3 playerPosition, bool inCombat = false, bool dead = false)
	{
		return new FloorFacts(1, 0, new Observation<int>(0, T0, 1L), playerPosition, ActorPose.Ordinary(playerPosition, dead, inCombat), inCombat, dead, false, null);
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

		internal bool Accepted { get; set; }

		internal Vector3? NearbyPoint { get; set; }

		internal int BeginTemporaryZeroOffsetCalls { get; private set; }

		internal int EndTemporaryZeroOffsetCalls { get; private set; }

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
			snapshot = default;
			retry = false;
			return false;
		}

		public float ChestOpenTimeoutSeconds(ChestInteractionTarget waypoint)
		{
			return 30f;
		}

		public bool CanStartChest(ChestInteractionAttempt attempt)
		{
			return true;
		}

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
