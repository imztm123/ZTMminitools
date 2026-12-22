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
using MasterPlayer.MechanicRuntime;
using Xunit;

namespace FsdInteractionChecks;

public sealed class Batch4OpenChestUnreachableFallbackTests
{
	private static readonly DateTime T0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

	[Fact]
	public void First_unreachable_enters_single_goto_fallback_without_failure()
	{
		Vector3 waypoint = Vector3.Zero;
		Vector3 observedPosition = new Vector3(0.6f, 0f, 0.4f);
		HoardChestRetryEntry entry = new HoardChestRetryTracker(1).GetOrCreate(waypoint);
		OpenChestOp op = CreateOp(waypoint, entry);
		FakeNativeBoundary boundary = new FakeNativeBoundary
		{
			Observation = new ChestPositionObservation(true, false, false, false, 1uL, observedPosition, new NavigationRange(1.5f))
		};

		// Establish the live observed chest position/range before simulating a region search failure.
		Assert.Equal(OpStatus.Running, op.Tick(Facts(new Vector3(5f, 0f, 0f)), boundary, T0, new OpAuthority(true, 0.1f, 0f)));
		Assert.True(op.OnNavUnreachable(CreateExhaustion(observedPosition), T0.AddSeconds(0.1)));
		Assert.Null(op.Failure);
		Assert.Equal(HoardChestLifecycleState.RevealedUnopened, entry.State);

		Assert.Equal(OpStatus.Running, op.Tick(Facts(new Vector3(5f, 0f, 0f)), boundary, T0.AddSeconds(0.2), new OpAuthority(true, 0.1f, 0f)));
		Assert.True(op.Claim.Verb is GoToVerb);
		GoToVerb goTo = (GoToVerb)op.Claim.Verb;
		Assert.Equal(observedPosition, goTo.Dest);
		Assert.InRange(goTo.Radius, 0.8f, 1.2f);
		Assert.Equal(1.2f, goTo.Radius, 3);
		Assert.Null(op.Failure);
		Assert.Equal(0, entry.ObservationFailures);
	}

	[Fact]
	public void Fallback_arrival_returns_to_chest_target_and_resets_region()
	{
		Vector3 waypoint = Vector3.Zero;
		OpenChestOp op = CreateOp(waypoint, null);
		FakeNativeBoundary boundary = new FakeNativeBoundary
		{
			Observation = new ChestPositionObservation(true, false, true, false, 1uL, waypoint, new NavigationRange(2f)),
			CanStart = true
		};

		Assert.True(op.OnNavUnreachable(CreateExhaustion(waypoint), T0));
		Assert.Equal(OpStatus.Running, op.Tick(Facts(waypoint), boundary, T0.AddSeconds(1), new OpAuthority(true, 0.1f, 0f)));
		Assert.Equal(1, boundary.ResetChestRegionCalls);
		Assert.Null(op.Failure);
		Assert.Null(op.Claim.Verb);

		Assert.Equal(OpStatus.Running, op.Tick(Facts(waypoint), boundary, T0.AddSeconds(1.1), new OpAuthority(true, 0.1f, 0f)));
		Assert.True(op.Claim.Verb is ChestTargetVerb);
	}

	[Fact]
	public void Combat_pause_during_fallback_does_not_consume_timeout_budget()
	{
		Vector3 waypoint = Vector3.Zero;
		OpenChestOp op = CreateOp(waypoint, null);
		FakeNativeBoundary boundary = new FakeNativeBoundary();

		Assert.True(op.OnNavUnreachable(CreateExhaustion(waypoint), T0));
		Assert.Equal(OpStatus.Running, op.Tick(Facts(new Vector3(5f, 0f, 0f), inCombat: true), boundary, T0.AddSeconds(5), new OpAuthority(true, 0.1f, 0f)));
		Assert.Null(op.Claim.Verb);

		// 55 seconds of combat pause must shift the fallback start rather than time it out.
		Assert.Equal(OpStatus.Running, op.Tick(Facts(new Vector3(5f, 0f, 0f)), boundary, T0.AddSeconds(60), new OpAuthority(true, 0.1f, 0f)));
		Assert.True(op.Claim.Verb is GoToVerb);
		Assert.Null(op.Failure);
	}

	[Fact]
	public void Second_unreachable_after_fallback_is_terminal_failure()
	{
		Vector3 waypoint = Vector3.Zero;
		OpenChestOp op = CreateOp(waypoint, null);

		Assert.True(op.OnNavUnreachable(CreateExhaustion(waypoint), T0));
		Assert.Equal(OpStatus.Running, op.Tick(Facts(waypoint), new FakeNativeBoundary(), T0.AddSeconds(1), new OpAuthority(true, 0.1f, 0f)));
		Assert.Null(op.Failure);

		Assert.False(op.OnNavUnreachable(CreateExhaustion(waypoint), T0.AddSeconds(2)));
		Assert.Equal(FailureKind.Unreachable, op.Failure);
	}

	[Fact]
	public void Fallback_timeout_fails_with_unreachable_and_preserves_observation_failures()
	{
		Vector3 waypoint = Vector3.Zero;
		HoardChestRetryEntry entry = new HoardChestRetryTracker(1).GetOrCreate(waypoint);
		entry.RecordFailure(navigationFailure: true, interrupted: false, "prior", T0.AddSeconds(-10));
		entry.BeginAttemptIfReady(T0.AddSeconds(-5));
		OpenChestOp op = CreateOp(waypoint, entry);
		FakeNativeBoundary boundary = new FakeNativeBoundary();

		Assert.True(op.OnNavUnreachable(CreateExhaustion(waypoint), T0));
		Assert.Equal(OpStatus.Failed, op.Tick(Facts(new Vector3(5f, 0f, 0f)), boundary, T0.AddSeconds(12.1), new OpAuthority(true, 0.1f, 0f)));
		Assert.Equal(FailureKind.Unreachable, op.Failure);
		Assert.Equal(1, entry.ObservationFailures);
	}

	[Fact]
	public void Fallback_goto_navigation_failure_fails_as_unreachable()
	{
		Vector3 waypoint = Vector3.Zero;
		OpenChestOp op = CreateOp(waypoint, null);
		FakeNativeBoundary boundary = new FakeNativeBoundary();

		Assert.True(op.OnNavUnreachable(CreateExhaustion(waypoint), T0));
		Assert.Equal(OpStatus.Running, op.Tick(Facts(new Vector3(5f, 0f, 0f)), boundary, T0.AddSeconds(1), new OpAuthority(true, 0.1f, 0f)));
		Assert.True(op.Claim.Verb is GoToVerb);
		op.OnNavFailed(T0.AddSeconds(2));
		Assert.Equal(OpStatus.Failed, op.Tick(Facts(new Vector3(5f, 0f, 0f)), boundary, T0.AddSeconds(2.1), new OpAuthority(true, 0.1f, 0f)));
		Assert.Equal(FailureKind.Unreachable, op.Failure);
	}

	private static OpenChestOp CreateOp(Vector3 waypoint, HoardChestRetryEntry? entry)
	{
		return new OpenChestOp(new ChestInteractionTarget(waypoint, FloorChestKind.Banded), default(SiteWorkToken), 1, null, entry);
	}

	private static FloorFacts Facts(Vector3 playerPosition, bool inCombat = false, bool dead = false)
	{
		return new FloorFacts(1, 0, new Observation<int>(0, T0, 1L), playerPosition, ActorPose.Ordinary(playerPosition, dead, inCombat), inCombat, dead, false, null);
	}

	private static NavigationRegionExhaustion CreateExhaustion(Vector3 target)
	{
		Type navigationGridType = typeof(NavigationRegionExhaustion).Assembly.GetType("MasterPlayer.MechanicRuntime.INavigationGrid", throwOnError: true)!;
		ConstructorInfo constructor = typeof(NavigationRegionExhaustion).GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic, null, new[] { navigationGridType, typeof(Vector3), typeof(float), typeof(BitArray) }, null)
			?? throw new InvalidOperationException("NavigationRegionExhaustion constructor unavailable.");
		return (NavigationRegionExhaustion)constructor.Invoke(new object?[] { null, target, 0f, new BitArray(1) });
	}

	private sealed class FakeNativeBoundary : INativeBoundary
	{
		internal ChestPositionObservation Observation { get; set; }

		internal bool CanStart { get; set; } = true;

		internal bool TargetMissing { get; set; }

		internal int ResetChestRegionCalls { get; private set; }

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

		public EnemyChaseTarget? ChaseTarget(Vector3 playerPos, bool allowNewTargets)
		{
			return null;
		}
	}
}
