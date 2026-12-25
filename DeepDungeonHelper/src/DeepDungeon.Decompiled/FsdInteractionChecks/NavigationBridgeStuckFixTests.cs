// Deep Dungeon Helper modification notice:
// Regression tests for bridge-layer navigation, continuation, chest fallback and movement watchdog fixes.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.Numerics;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Dalamud.Coord;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;
using MasterPlayer.MechanicRuntime;
using Xunit;

namespace FsdInteractionChecks;

public sealed class NavigationBridgeStuckFixTests
{
	private static readonly DateTime T0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
	private static readonly Vector3 Chest = Vector3.Zero;

	[Fact]
	public void Layer_check_rejects_cliff_but_allows_continuous_total_height_change()
	{
		NavigationCliffCheck cliff = NavigationBridgeSafety.CheckHeightContinuity(new[] { 0f, 4.3f });
		Assert.False(cliff.Allowed);
		Assert.Equal("step-height-cliff", cliff.Reason);
		Assert.Equal(0f, cliff.FromY);
		Assert.Equal(4.3f, cliff.ToY);

		// A real cliff in the sampled ground path: player is on the lower layer, ground jumps 4.3m.
		NavigationCliffCheck pathCliff = NavigationBridgeSafety.CheckPath(
			new Vector3(0f, 0f, 0f),
			new[] { new Vector2(2f, 0f) },
			(seed, _) => seed.X >= 0.75f ? 4.3f : 0f,
			0.5f,
			1.5f,
			4.3f);
		Assert.False(pathCliff.Allowed);
		Assert.Equal("step-height-cliff", pathCliff.Reason);

		// Total 4m rise through 0.25m adjacent samples: a continuous ramp must pass.
		NavigationCliffCheck ramp = NavigationBridgeSafety.CheckPath(
			new Vector3(0f, 0f, 0f),
			new[] { new Vector2(8f, 0f) },
			(seed, _) => seed.X * 0.5f,
			0.5f,
			1.5f,
			4f);
		Assert.True(ramp.Allowed, ramp.Reason);
		Assert.True(NavigationBridgeSafety.StepHeightAllowed(0f, 0.5f));
		Assert.False(NavigationBridgeSafety.StepHeightAllowed(0f, 0.51f, 0.5f));
	}

	[Fact]
	public void Projected_upper_bridge_layer_is_rejected_if_adjacent_samples_cliff()
	{
		NavigationCliffCheck check = NavigationBridgeSafety.CheckPath(
			new Vector3(0f, 0.01f, 0f),
			new[] { new Vector2(1.5f, 0f) },
			(seed, _) => seed.X < 0.5f ? 0.01f : 4.295251f,
			0.5f,
			1.5f,
			4.295251f);
		Assert.False(check.Allowed);
		Assert.False(check.EndpointMismatch);
		Assert.True(float.IsFinite(check.FromY));
		Assert.Equal(4.295251f, check.ToY);
	}

	[Fact]
	public void Single_isolated_ground_projection_miss_is_skipped_but_consecutive_misses_or_following_cliff_fail()
	{
		Vector3 player = new Vector3(0f, 0f, 0f);
		Vector2[] path = new[] { new Vector2(2f, 0f) };
		NavigationCliffCheck isolated = NavigationBridgeSafety.CheckPath(
			player,
			path,
			(seed, _) => MathF.Abs(seed.X - 1f) < 0.05f ? null : 0f,
			0.5f,
			1.5f,
			0f);
		Assert.True(isolated.Allowed, isolated.Reason);

		NavigationCliffCheck cliffAfterMiss = NavigationBridgeSafety.CheckPath(
			player,
			path,
			(seed, _) => MathF.Abs(seed.X - 1f) < 0.05f ? null : (seed.X > 1.25f ? 4.3f : 0f),
			0.5f,
			1.5f,
			0f);
		Assert.False(cliffAfterMiss.Allowed);
		Assert.Equal("step-height-cliff", cliffAfterMiss.Reason);

		NavigationCliffCheck consecutive = NavigationBridgeSafety.CheckPath(
			player,
			new[] { new Vector2(2.5f, 0f) },
			(seed, _) => seed.X >= 0.95f && seed.X <= 1.55f ? null : 0f,
			0.5f,
			1.5f,
			0f);
		Assert.False(consecutive.Allowed);
		Assert.Equal("ground-projection-missing", consecutive.Reason);
	}

	[Fact]
	public void Projection_misses_are_inconclusive_and_log_pattern_does_not_reject_region_route()
	{
		float startY = 0.1158607f;
		float lastValidY = 0.72806406f;
		int calls = 0;
		NavigationCliffCheck logPattern = NavigationBridgeSafety.CheckPath(
			new Vector3(0f, startY, 0f),
			new[] { new Vector2(30f, 0f) },
			(seed, referenceY) =>
			{
				calls++;
				if (calls > 27)
				{
					return null;
				}
				return startY + (lastValidY - startY) * ((calls - 1) / 26f);
			});
		Assert.False(logPattern.Allowed);
		Assert.Equal("ground-projection-missing", logPattern.Reason);
		Assert.Equal(28, logPattern.StepIndex);
		Assert.Equal(lastValidY, logPattern.FromY);
		Assert.False(logPattern.EndpointMismatch);
		Assert.True(float.IsNaN(logPattern.ToY));
		Assert.False(NavigationBridgeSafety.ShouldRejectRegionRoute(logPattern));

		NavigationCliffCheck allMissing = NavigationBridgeSafety.CheckPath(
			new Vector3(0f, 0.2f, 0f),
			new[] { new Vector2(3f, 0f) },
			(_, _) => null);
		Assert.False(allMissing.Allowed);
		Assert.Equal("ground-projection-missing", allMissing.Reason);
		Assert.False(NavigationBridgeSafety.ShouldRejectRegionRoute(allMissing));

		Assert.False(NavigationBridgeSafety.ShouldRejectRegionRoute(NavigationBridgeSafety.CheckPath(new Vector3(0f, 0f, 0f), new[] { new Vector2(2f, 0f) }, null)));
		Assert.False(NavigationBridgeSafety.ShouldRejectRegionRoute(NavigationBridgeSafety.CheckHeightContinuity(Array.Empty<float>())));
	}

	[Fact]
	public void Only_confirmed_cliff_or_invalid_path_data_rejects_region_route()
	{
		NavigationCliffCheck stepCliff = NavigationBridgeSafety.CheckHeightContinuity(new[] { 0f, 4.3f });
		Assert.Equal("step-height-cliff", stepCliff.Reason);
		Assert.True(NavigationBridgeSafety.ShouldRejectRegionRoute(stepCliff));

		NavigationCliffCheck endpointMismatch = NavigationBridgeSafety.CheckHeightContinuity(new[] { 0f, 0f }, intendedEndY: 4.3f);
		Assert.False(endpointMismatch.Allowed);
		Assert.True(endpointMismatch.EndpointMismatch);
		Assert.Equal("endpoint-layer-mismatch", endpointMismatch.Reason);
		Assert.True(NavigationBridgeSafety.ShouldRejectRegionRoute(endpointMismatch));

		NavigationCliffCheck nonFiniteWaypoint = NavigationBridgeSafety.CheckPath(
			new Vector3(0f, 0f, 0f),
			new[] { new Vector2(float.NaN, 0f) },
			(_, _) => 0f);
		Assert.Equal("non-finite-waypoint", nonFiniteWaypoint.Reason);
		Assert.True(NavigationBridgeSafety.ShouldRejectRegionRoute(nonFiniteWaypoint));

		NavigationCliffCheck nonFiniteHeight = NavigationBridgeSafety.CheckHeightContinuity(new[] { 0f, float.NaN });
		Assert.Equal("non-finite-height", nonFiniteHeight.Reason);
		Assert.True(NavigationBridgeSafety.ShouldRejectRegionRoute(nonFiniteHeight));

		// A continuous ramp still passes and is never rejected as a cliff.
		NavigationCliffCheck ramp = NavigationBridgeSafety.CheckPath(
			new Vector3(0f, 0f, 0f),
			new[] { new Vector2(8f, 0f) },
			(seed, _) => seed.X * 0.5f,
			0.5f,
			1.5f,
			4f);
		Assert.True(ramp.Allowed, ramp.Reason);
		Assert.False(NavigationBridgeSafety.ShouldRejectRegionRoute(ramp));
	}

	[Fact]
	public void Correction_guard_rejects_cross_layer_and_allows_endpoint_only_once()
	{
		NavigationCorrectionGuard guard = new NavigationCorrectionGuard();
		Vector2 endpoint = new Vector2(-350.375f, 356.125f);

		Assert.Equal(NavigationCorrectionDecision.CrossLayerRejected, guard.Evaluate(1L, endpoint, 0.01f, 4.295251f));
		Assert.Equal(NavigationCorrectionDecision.Allow, guard.Evaluate(2L, endpoint, 0.01f, 0.01f));
		// A new plan id for the same endpoint must not bypass the one-correction limit.
		Assert.Equal(NavigationCorrectionDecision.RepeatedEndpointRejected, guard.Evaluate(3L, endpoint, 0.01f, 0.01f));
		Assert.Equal(NavigationCorrectionDecision.Allow, guard.Evaluate(4L, endpoint + new Vector2(1f, 0f), 0.01f, 0.01f));
		guard.Reset();
		Assert.Equal(NavigationCorrectionDecision.Allow, guard.Evaluate(5L, endpoint, 0.01f, 0.01f));
	}

	[Fact]
	public void Repeated_endpoint_correction_is_ignored_for_fixed_goals_and_rejected_for_active_regions()
	{
		Assert.False(NativeNavigationOutput.MustAbortForRejectedCorrection(NavigationCorrectionDecision.RepeatedEndpointRejected, hasActiveRegion: false));
		Assert.True(NativeNavigationOutput.MustAbortForRejectedCorrection(NavigationCorrectionDecision.RepeatedEndpointRejected, hasActiveRegion: true));
		Assert.True(NativeNavigationOutput.MustAbortForRejectedCorrection(NavigationCorrectionDecision.CrossLayerRejected, hasActiveRegion: false));
		Assert.True(NativeNavigationOutput.MustAbortForRejectedCorrection(NavigationCorrectionDecision.CrossLayerRejected, hasActiveRegion: true));
	}

	[Fact]
	public void Continuation_geometry_accepts_player_on_leg_and_rejects_deviation_or_exit_displacement()
	{
		Vector2 from = new Vector2(-350.47366f, 356.36255f);
		Vector2 to = new Vector2(-350.375f, 356.125f);
		Vector2 onLeg = Vector2.Lerp(from, to, 0.5f);
		Assert.True(NavigationBridgeSafety.IsPlayerOnLeg(onLeg, from, to, 0.01f, 0.01f, 0.01f));
		// Normal slope along the same walkable leg is still allowed.
		Assert.True(NavigationBridgeSafety.IsPlayerOnLeg(onLeg, from, to, 0.4f, 0f, 0.8f));

		Vector2 displaced = new Vector2(-351.9664f, 356.3345f);
		Assert.False(NavigationBridgeSafety.IsPlayerOnLeg(displaced, from, to, 0.01f, 0.01f, 0.01f));
		Vector2 offsetLeg = new Vector2(0f, 0.61f);
		Assert.False(NavigationBridgeSafety.IsPlayerOnLeg(offsetLeg, Vector2.Zero, new Vector2(2f, 0f), 0f, 0f, 0f));
		Assert.False(NavigationBridgeSafety.IsPlayerOnLeg(onLeg, from, to, 4.3f, 0.01f, 0.01f));

		Assert.True(NavigationBridgeSafety.IsAbruptDisplacement(new Vector3(-350.47f, 0.01f, 356.36f), new Vector3(-352.29f, 0.01f, 360.33f)));
		Assert.False(NavigationBridgeSafety.IsAbruptDisplacement(new Vector3(-350.47f, 0.01f, 356.36f), new Vector3(-350.57f, 0.01f, 356.36f)));
	}

	[Fact]
	public void Movement_watchdog_uses_monotonic_net_progress_and_allows_two_recoveries_then_fails()
	{
		NavigationMovementWatchdog watchdog = new NavigationMovementWatchdog();
		Vector2 target = new Vector2(5f, 0f);
		watchdog.Observe(T0, true, Vector2.Zero, target);
		// Sideways jitter and small (<0.5m) progress must not reset the stall window.
		Assert.Equal(NavigationMovementWatchdogAction.None, watchdog.Observe(T0.AddSeconds(1), true, new Vector2(0.15f, 0.4f), target).Action);
		Assert.Equal(NavigationMovementWatchdogAction.None, watchdog.Observe(T0.AddSeconds(2), true, new Vector2(0.2f, -0.35f), target).Action);
		Assert.Equal(NavigationMovementWatchdogAction.None, watchdog.Observe(T0.AddSeconds(2.99), true, new Vector2(0.25f, 0f), target).Action);
		NavigationMovementWatchdogDecision first = watchdog.Observe(T0.AddSeconds(3.0), true, new Vector2(0.25f, 0f), target);
		// 0.25m net progress is below 0.5m, so 3s still triggers recovery.
		Assert.Equal(NavigationMovementWatchdogAction.Recover, first.Action);
		Assert.Equal(1, first.RecoveryAttempts);

		// After recovery, remain blocked for another window: second recovery, then failure after the third window.
		Assert.Equal(NavigationMovementWatchdogAction.None, watchdog.Observe(T0.AddSeconds(4.0), true, new Vector2(0.25f, 0f), target).Action);
		Assert.Equal(NavigationMovementWatchdogAction.Recover, watchdog.Observe(T0.AddSeconds(6.01), true, new Vector2(0.25f, 0f), target).Action);
		Assert.Equal(NavigationMovementWatchdogAction.None, watchdog.Observe(T0.AddSeconds(7.0), true, new Vector2(0.25f, 0f), target).Action);
		NavigationMovementWatchdogDecision failed = watchdog.Observe(T0.AddSeconds(9.02), true, new Vector2(0.25f, 0f), target);
		Assert.Equal(NavigationMovementWatchdogAction.Fail, failed.Action);
		Assert.Equal(2, failed.RecoveryAttempts);
		Assert.True(watchdog.FailureLatched);
		NavigationMovementWatchdogDecision nextTarget = watchdog.Observe(T0.AddSeconds(9.1), true, new Vector2(0.25f, 0f), new Vector2(6f, 0f));
		Assert.Equal(NavigationMovementWatchdogAction.None, nextTarget.Action);
		Assert.Equal(0, nextTarget.RecoveryAttempts);
		Assert.False(watchdog.FailureLatched);
	}

	[Fact]
	public void Movement_watchdog_ignores_holding_locked_and_stopped_time_and_restarts_cleanly()
	{
		NavigationMovementWatchdog watchdog = new NavigationMovementWatchdog();
		Vector2 target = new Vector2(5f, 0f);
		watchdog.Observe(T0, true, Vector2.Zero, target);
		// Holding-in-range / movement lock / waiting must reset the active window.
		Assert.Equal(NavigationMovementWatchdogAction.None, watchdog.Observe(T0.AddSeconds(2.5), false, Vector2.Zero, target).Action);
		Assert.Equal(NavigationMovementWatchdogAction.None, watchdog.Observe(T0.AddSeconds(1), true, Vector2.Zero, target).Action);
		Assert.Equal(NavigationMovementWatchdogAction.None, watchdog.Observe(T0.AddSeconds(3.9), true, Vector2.Zero, target).Action);
		// Only 2.9s after restarting active driving: no recovery yet.
		Assert.Equal(NavigationMovementWatchdogAction.Recover, watchdog.Observe(T0.AddSeconds(4.01), true, Vector2.Zero, target).Action);
	}

	[Fact]
	public void Movement_watchdog_allows_real_progress_and_does_not_reset_on_endpoint_rebound()
	{
		NavigationMovementWatchdog watchdog = new NavigationMovementWatchdog();
		Vector2 target = new Vector2(0.6f, 0f);
		watchdog.Observe(T0, true, Vector2.Zero, target);
		// Real 0.6m progress reaches the target and starts a new progress window.
		Assert.Equal(NavigationMovementWatchdogAction.None, watchdog.Observe(T0.AddSeconds(1), true, target, target).Action);
		// Rebounds to the previous position; historical best progress is retained and must not reset the timer.
		Assert.Equal(NavigationMovementWatchdogAction.None, watchdog.Observe(T0.AddSeconds(2), true, Vector2.Zero, target).Action);
		Assert.Equal(NavigationMovementWatchdogAction.None, watchdog.Observe(T0.AddSeconds(3.9), true, Vector2.Zero, target).Action);
		Assert.Equal(NavigationMovementWatchdogAction.Recover, watchdog.Observe(T0.AddSeconds(4.01), true, Vector2.Zero, target).Action);
	}

	[Fact]
	public void Movement_watchdog_budget_is_bound_to_final_goal_not_shifted_progress_waypoint()
	{
		NavigationMovementWatchdog watchdog = new NavigationMovementWatchdog();
		Vector2 budgetGoal = new Vector2(10f, 0f);
		Vector2 progress = new Vector2(5f, 0f);
		watchdog.Observe(T0, true, Vector2.Zero, progress, budgetGoal);
		Assert.Equal(NavigationMovementWatchdogAction.Recover, watchdog.Observe(T0.AddSeconds(3.0), true, Vector2.Zero, progress, budgetGoal).Action);
		Assert.Equal(1, watchdog.RecoveryAttempts);

		// The intermediate waypoint shifted by 0.25m after recovery, but the final goal is unchanged.
		Vector2 shiftedProgress = new Vector2(5.25f, 0f);
		NavigationMovementWatchdogDecision shifted = watchdog.Observe(T0.AddSeconds(3.5), true, new Vector2(0.25f, 0f), shiftedProgress, budgetGoal);
		Assert.Equal(NavigationMovementWatchdogAction.None, shifted.Action);
		Assert.Equal(1, shifted.RecoveryAttempts);
		Assert.Equal(NavigationMovementWatchdogAction.None, watchdog.Observe(T0.AddSeconds(6.49), true, new Vector2(0.25f, 0f), shiftedProgress, budgetGoal).Action);
		NavigationMovementWatchdogDecision second = watchdog.Observe(T0.AddSeconds(6.51), true, new Vector2(0.25f, 0f), shiftedProgress, budgetGoal);
		Assert.Equal(NavigationMovementWatchdogAction.Recover, second.Action);
		Assert.Equal(2, second.RecoveryAttempts);
		Assert.Equal(NavigationMovementWatchdogAction.None, watchdog.Observe(T0.AddSeconds(7f), true, new Vector2(0.25f, 0f), shiftedProgress, budgetGoal).Action);
		NavigationMovementWatchdogDecision failed = watchdog.Observe(T0.AddSeconds(9.52), true, new Vector2(0.25f, 0f), shiftedProgress, budgetGoal);
		Assert.Equal(NavigationMovementWatchdogAction.Fail, failed.Action);
		Assert.Equal(2, failed.RecoveryAttempts);
	}

	[Fact]
	public void Ordinary_far_unreachable_chest_does_not_start_raw_coordinate_fallback()
	{
		FakeNativeBoundary boundary = new FakeNativeBoundary
		{
			Observation = Observation(Chest, inRange: false, CombatSight.Clear, CombatSight.Clear, hasYOffset: false)
		};
		OpenChestOp op = CreateOp(FloorChestKind.Gold, hoardMode: false);
		Assert.Equal(OpStatus.Running, op.Tick(Facts(new Vector3(10.5f, 0f, 0f)), boundary, T0, Authority()));
		Assert.False(op.OnNavUnreachable(CreateExhaustion(Chest), T0.AddSeconds(0.1), boundary, inCombat: false, playerDead: false));
		Assert.Equal(FailureKind.Unreachable, op.Failure);
		Assert.Null(op.Claim.Verb);
		Assert.Equal(0, boundary.ResetChestRegionCalls);
		Assert.Equal(0, boundary.BeginTemporaryZeroOffsetCalls);
	}

	[Fact]
	public void Ordinary_blocked_offset_chest_triggers_temporary_zero_retry_and_releases_on_success()
	{
		List<(string Event, object Data)> events = new List<(string, object)>();
		FakeNativeBoundary boundary = new FakeNativeBoundary
		{
			Observation = Observation(Chest, inRange: false, CombatSight.Clear, CombatSight.Blocked, hasYOffset: true, sightBlocked: true),
			AcceptOnInteract = true
		};
		OpenChestOp op = CreateOp(FloorChestKind.Gold, hoardMode: false, events);
		Assert.Equal(OpStatus.Running, op.Tick(Facts(new Vector3(10.5f, 0f, 0f)), boundary, T0, Authority()));
		Assert.Equal(1, boundary.BeginTemporaryZeroOffsetCalls);
		Assert.Equal(1, boundary.ResetChestRegionCalls);
		Assert.Null(op.Failure);
		Assert.Null(op.Claim.Verb);
		Assert.Contains(events, e => e.Event == "chest-fallback-state" && JsonSerializer.Serialize(e.Data).Contains("proactive-temp-zero-retry", StringComparison.Ordinal));

		// With temporary zero offset active, normal sight is clear and the chest is in range.
		boundary.Observation = Observation(Chest, inRange: true, CombatSight.Clear, CombatSight.Clear, hasYOffset: false);
		OpStatus status = op.Tick(Facts(new Vector3(0.14f, 0f, 0f)), boundary, T0.AddSeconds(0.2), Authority());
		op.OnNavArrived();
		if (status != OpStatus.Succeeded)
		{
			status = op.Tick(Facts(new Vector3(0.14f, 0f, 0f)), boundary, T0.AddSeconds(0.3), Authority());
		}
		if (status != OpStatus.Succeeded)
		{
			status = op.Tick(Facts(new Vector3(0.14f, 0f, 0f)), boundary, T0.AddSeconds(0.4), Authority());
		}
		Assert.Equal(OpStatus.Succeeded, status);
		Assert.True(boundary.TryChestInteractCalls >= 1);
		Assert.True(boundary.EndTemporaryZeroOffsetCalls >= 1);
	}

	[Fact]
	public void Ordinary_temp_zero_retry_is_single_use_and_second_unreachable_fails_and_releases_offset()
	{
		List<(string Event, object Data)> events = new List<(string, object)>();
		FakeNativeBoundary boundary = new FakeNativeBoundary
		{
			Observation = Observation(Chest, inRange: false, CombatSight.Clear, CombatSight.Blocked, hasYOffset: true, sightBlocked: true)
		};
		OpenChestOp op = CreateOp(FloorChestKind.Gold, hoardMode: false, events);
		Assert.Equal(OpStatus.Running, op.Tick(Facts(new Vector3(10.5f, 0f, 0f)), boundary, T0, Authority()));
		Assert.Equal(1, boundary.BeginTemporaryZeroOffsetCalls);
		Assert.Equal(1, boundary.ResetChestRegionCalls);
		Assert.Null(op.Failure);

		// The retry did not produce an interaction stand; a second unreachable must not retry zero offset again.
		Assert.False(op.OnNavUnreachable(CreateExhaustion(Chest), T0.AddSeconds(0.1), boundary, inCombat: false, playerDead: false));
		Assert.Equal(FailureKind.Unreachable, op.Failure);
		Assert.Equal(1, boundary.BeginTemporaryZeroOffsetCalls);
		Assert.Equal(1, boundary.ResetChestRegionCalls);
		Assert.Equal(1, boundary.EndTemporaryZeroOffsetCalls);
		Assert.Null(op.Claim.Verb);
		Assert.Contains(events, e => e.Event == "chest-fallback-state" && JsonSerializer.Serialize(e.Data).Contains("nav-unreachable-temp-zero-retry-exhausted", StringComparison.Ordinal));
	}

	[Fact]
	public void Ordinary_blocked_offset_is_forbidden_in_combat_or_dead_and_cleans_up_on_combat()
	{
		foreach ((bool inCombat, bool dead) in new[] { (true, false), (false, true) })
		{
			FakeNativeBoundary boundary = new FakeNativeBoundary
			{
				Observation = Observation(Chest, inRange: false, CombatSight.Clear, CombatSight.Blocked, hasYOffset: true, sightBlocked: true)
			};
			OpenChestOp op = CreateOp(FloorChestKind.Gold, hoardMode: false);
			Assert.Equal(OpStatus.Running, op.Tick(Facts(new Vector3(10.5f, 0f, 0f), inCombat, dead), boundary, T0, Authority()));
			Assert.False(op.OnNavUnreachable(CreateExhaustion(Chest), T0.AddSeconds(0.1), boundary, inCombat, dead));
			Assert.Equal(0, boundary.BeginTemporaryZeroOffsetCalls);
			Assert.Equal(FailureKind.Unreachable, op.Failure);
		}

		FakeNativeBoundary cleanupBoundary = new FakeNativeBoundary
		{
			Observation = Observation(Chest, inRange: false, CombatSight.Clear, CombatSight.Blocked, hasYOffset: true, sightBlocked: true)
		};
		OpenChestOp cleanupOp = CreateOp(FloorChestKind.Gold, hoardMode: false);
		Assert.Equal(OpStatus.Running, cleanupOp.Tick(Facts(new Vector3(10.5f, 0f, 0f)), cleanupBoundary, T0, Authority()));
		Assert.Equal(1, cleanupBoundary.BeginTemporaryZeroOffsetCalls);
		Assert.Equal(OpStatus.Running, cleanupOp.Tick(Facts(new Vector3(10.5f, 0f, 0f), inCombat: true, dead: false), cleanupBoundary, T0.AddSeconds(0.2), Authority()));
		Assert.Equal(1, cleanupBoundary.EndTemporaryZeroOffsetCalls);

		// Once combat ends, the interrupted ordinary chest retry can be re-acquired instead of permanently exhausting.
		Assert.Equal(OpStatus.Running, cleanupOp.Tick(Facts(new Vector3(10.5f, 0f, 0f), inCombat: false, dead: false), cleanupBoundary, T0.AddSeconds(0.4), Authority()));
		Assert.Equal(2, cleanupBoundary.BeginTemporaryZeroOffsetCalls);
		Assert.Null(cleanupOp.Failure);
	}

	[Fact]
	public void Ordinary_blocked_normal_sight_waits_two_seconds_before_proactive_temp_zero_retry()
	{
		List<(string Event, object Data)> events = new List<(string, object)>();
		FakeNativeBoundary boundary = new FakeNativeBoundary
		{
			Observation = Observation(Chest, inRange: false, CombatSight.Blocked, CombatSight.Blocked, hasYOffset: true, sightBlocked: true)
		};
		OpenChestOp op = CreateOp(FloorChestKind.Gold, hoardMode: false, events);
		Vector3 player = new Vector3(10.5f, 0f, 0f);
		Assert.Equal(OpStatus.Running, op.Tick(Facts(player), boundary, T0, Authority()));
		Assert.Equal(0, boundary.BeginTemporaryZeroOffsetCalls);
		Assert.Equal(0, boundary.ResetChestRegionCalls);

		Assert.Equal(OpStatus.Running, op.Tick(Facts(player), boundary, T0.AddSeconds(1.9), Authority()));
		Assert.Equal(0, boundary.BeginTemporaryZeroOffsetCalls);
		Assert.Equal(0, boundary.ResetChestRegionCalls);

		Assert.Equal(OpStatus.Running, op.Tick(Facts(player), boundary, T0.AddSeconds(2.0), Authority()));
		Assert.Equal(1, boundary.BeginTemporaryZeroOffsetCalls);
		Assert.Equal(1, boundary.ResetChestRegionCalls);
		Assert.Null(op.Failure);
		Assert.Null(op.Claim.Verb);
		Assert.Contains(events, e => e.Event == "chest-fallback-state" && JsonSerializer.Serialize(e.Data).Contains("proactive-temp-zero-search-timeout-retry", StringComparison.Ordinal));

		// The single proactive retry is already consumed; another navigation exhaustion must fail and release it.
		Assert.False(op.OnNavUnreachable(CreateExhaustion(Chest), T0.AddSeconds(2.1), boundary, inCombat: false, playerDead: false));
		Assert.Equal(FailureKind.Unreachable, op.Failure);
		Assert.Equal(1, boundary.BeginTemporaryZeroOffsetCalls);
		Assert.Equal(1, boundary.ResetChestRegionCalls);
		Assert.Equal(1, boundary.EndTemporaryZeroOffsetCalls);
		Assert.Contains(events, e => e.Event == "chest-fallback-state" && JsonSerializer.Serialize(e.Data).Contains("nav-unreachable-temp-zero-retry-exhausted", StringComparison.Ordinal));
	}

	[Fact]
	public void Ordinary_chest_behind_wall_with_offset_retries_on_nav_unreachable_before_giving_up()
	{
		List<(string Event, object Data)> events = new List<(string, object)>();
		FakeNativeBoundary boundary = new FakeNativeBoundary
		{
			Observation = Observation(Chest, inRange: false, CombatSight.Blocked, CombatSight.Blocked, hasYOffset: true, sightBlocked: true)
		};
		OpenChestOp op = CreateOp(FloorChestKind.Gold, hoardMode: false, events);
		Assert.Equal(OpStatus.Running, op.Tick(Facts(new Vector3(58f, 0f, 0f)), boundary, T0, Authority()));
		Assert.Equal(0, boundary.BeginTemporaryZeroOffsetCalls);

		// Region search exhausted before 2s while player is in another room behind a wall:
		// ordinary chest must retry with temporary offset instead of immediately failing as Unreachable.
		Assert.True(op.OnNavUnreachable(CreateExhaustion(Chest), T0.AddSeconds(0.5), boundary, inCombat: false, playerDead: false));
		Assert.Equal(1, boundary.BeginTemporaryZeroOffsetCalls);
		Assert.Equal(1, boundary.ResetChestRegionCalls);
		Assert.Null(op.Failure);
		Assert.Contains(events, e => e.Event == "chest-fallback-state" && JsonSerializer.Serialize(e.Data).Contains("nav-unreachable-temp-zero-retry", StringComparison.Ordinal));
	}

	[Fact]
	public void Proactive_temp_zero_search_timeout_is_forbidden_in_combat_death_or_without_offset()
	{
		foreach (bool inCombat in new[] { true, false })
		{
			foreach (bool dead in new[] { true, false })
			{
				if (!inCombat && !dead)
				{
					continue;
				}
				FakeNativeBoundary boundary = new FakeNativeBoundary
				{
					Observation = Observation(Chest, inRange: false, CombatSight.Blocked, CombatSight.Blocked, hasYOffset: true, sightBlocked: true)
				};
				OpenChestOp op = CreateOp(FloorChestKind.Gold, hoardMode: false);
				Vector3 player = new Vector3(10.5f, 0f, 0f);
				Assert.Equal(OpStatus.Running, op.Tick(Facts(player, inCombat, dead), boundary, T0, Authority()));
				Assert.Equal(OpStatus.Running, op.Tick(Facts(player, inCombat, dead), boundary, T0.AddSeconds(3.0), Authority()));
				Assert.Equal(0, boundary.BeginTemporaryZeroOffsetCalls);
				Assert.Equal(0, boundary.ResetChestRegionCalls);
			}
		}

		FakeNativeBoundary noOffsetBoundary = new FakeNativeBoundary
		{
			Observation = Observation(Chest, inRange: false, CombatSight.Clear, CombatSight.Blocked, hasYOffset: false, sightBlocked: true)
		};
		OpenChestOp noOffsetOp = CreateOp(FloorChestKind.Gold, hoardMode: false);
		Vector3 farPlayer = new Vector3(10.5f, 0f, 0f);
		Assert.Equal(OpStatus.Running, noOffsetOp.Tick(Facts(farPlayer), noOffsetBoundary, T0, Authority()));
		Assert.Equal(OpStatus.Running, noOffsetOp.Tick(Facts(farPlayer), noOffsetBoundary, T0.AddSeconds(3.0), Authority()));
		Assert.Equal(0, noOffsetBoundary.BeginTemporaryZeroOffsetCalls);
		Assert.Equal(0, noOffsetBoundary.ResetChestRegionCalls);
	}

	[Fact]
	public void Proactive_temp_zero_search_timeout_resets_on_movement_progress()
	{
		FakeNativeBoundary boundary = new FakeNativeBoundary
		{
			Observation = Observation(Chest, inRange: false, CombatSight.Blocked, CombatSight.Blocked, hasYOffset: true, sightBlocked: true)
		};
		OpenChestOp op = CreateOp(FloorChestKind.Gold, hoardMode: false);
		Assert.Equal(OpStatus.Running, op.Tick(Facts(new Vector3(10.5f, 0f, 0f)), boundary, T0, Authority()));
		// Moving 0.3m is real progress and restarts the two-second search wait.
		Assert.Equal(OpStatus.Running, op.Tick(Facts(new Vector3(10.2f, 0f, 0f)), boundary, T0.AddSeconds(1.9), Authority()));
		Assert.Equal(0, boundary.BeginTemporaryZeroOffsetCalls);
		Assert.Equal(OpStatus.Running, op.Tick(Facts(new Vector3(10.2f, 0f, 0f)), boundary, T0.AddSeconds(2.1), Authority()));
		Assert.Equal(0, boundary.BeginTemporaryZeroOffsetCalls);
		Assert.Equal(OpStatus.Running, op.Tick(Facts(new Vector3(10.2f, 0f, 0f)), boundary, T0.AddSeconds(3.89), Authority()));
		Assert.Equal(0, boundary.BeginTemporaryZeroOffsetCalls);
		Assert.Equal(OpStatus.Running, op.Tick(Facts(new Vector3(10.2f, 0f, 0f)), boundary, T0.AddSeconds(3.9), Authority()));
		Assert.Equal(1, boundary.BeginTemporaryZeroOffsetCalls);
	}

	[Fact]
	public void Legacy_banded_hoard_far_fallback_remains_unchanged()
	{
		FakeNativeBoundary boundary = new FakeNativeBoundary
		{
			Observation = Observation(Chest, inRange: false, CombatSight.Clear, CombatSight.Blocked, hasYOffset: true, sightBlocked: true)
		};
		OpenChestOp op = CreateOp(FloorChestKind.Banded, hoardMode: true);
		Assert.Equal(OpStatus.Running, op.Tick(Facts(new Vector3(10.5f, 0f, 0f)), boundary, T0, Authority()));
		Assert.True(op.OnNavUnreachable(CreateExhaustion(Chest), T0.AddSeconds(0.1), boundary, inCombat: false, playerDead: false));
		Assert.Equal(OpStatus.Running, op.Tick(Facts(new Vector3(0.5f, 0f, 0f)), boundary, T0.AddSeconds(0.2), Authority()));
		Assert.IsType<GoToVerb>(op.Claim.Verb);
		Assert.Null(op.Failure);
	}

	[Fact]
	public void Blocked_approach_tracker_blocks_same_target_endpoint_until_ttl_expiry_or_target_reset()
	{
		NavigationBlockedApproachTracker tracker = new NavigationBlockedApproachTracker();
		DateTime now = T0;
		ulong targetId = 1073780509uL;
		Vector2 blockedEndpoint = new Vector2(381.375f, -350.125f);
		tracker.Block(targetId, blockedEndpoint, now);

		Assert.True(tracker.IsBlocked(targetId, blockedEndpoint, now.AddSeconds(1)));
		Assert.True(tracker.IsBlocked(targetId, blockedEndpoint + new Vector2(0.1f, 0f), now.AddSeconds(2)));
		Assert.True(tracker.IsBlockedInPoints(targetId, new[] { new Vector2(381.69f, -359.1f), blockedEndpoint, new Vector2(382.38f, -359.88f) }, now.AddSeconds(2)));
		Assert.False(tracker.IsBlocked(targetId + 1uL, blockedEndpoint, now.AddSeconds(2)));
		Assert.False(tracker.IsBlocked(targetId, blockedEndpoint + new Vector2(1f, 0f), now.AddSeconds(2)));
		Assert.True(tracker.IsBlocked(targetId, blockedEndpoint, now.AddSeconds(6.9)));
		Assert.False(tracker.IsBlocked(targetId, blockedEndpoint, now.AddSeconds(7.01)));

		tracker.Block(targetId, blockedEndpoint, now.AddSeconds(10));
		tracker.ClearTarget(targetId);
		Assert.False(tracker.IsBlocked(targetId, blockedEndpoint, now.AddSeconds(11)));

		tracker.Block(targetId, blockedEndpoint, now.AddSeconds(12));
		tracker.Reset();
		Assert.False(tracker.IsBlocked(targetId, blockedEndpoint, now.AddSeconds(13)));
	}

	[Fact]
	public void Background_attack_approach_is_held_for_found_region_and_confirmed_cliff_is_rejected_while_r3_inconclusive_remains_allowed()
	{
		ulong approachTarget = 1073780509uL;
		Assert.True(NavigationBridgeSafety.ShouldHoldBackgroundApproachForRegion(approachTarget, approachTarget, activeRegionHasPath: true));
		Assert.False(NavigationBridgeSafety.ShouldHoldBackgroundApproachForRegion(approachTarget, approachTarget + 1uL, activeRegionHasPath: true));
		Assert.False(NavigationBridgeSafety.ShouldHoldBackgroundApproachForRegion(approachTarget, approachTarget, activeRegionHasPath: false));
		Assert.False(NavigationBridgeSafety.ShouldHoldBackgroundApproachForRegion(0uL, 0uL, activeRegionHasPath: true));

		// A background approach cannot be adopted while the matching region has a found path;
		// the region's own path must pass the same confirmed-cliff rejection.
		NavigationCliffCheck confirmedCliff = NavigationBridgeSafety.CheckHeightContinuity(new[] { 0.01f, 3.6226385f });
		Assert.Equal("step-height-cliff", confirmedCliff.Reason);
		Assert.True(NavigationBridgeSafety.ShouldRejectRegionRoute(confirmedCliff));

		// r3 contract is preserved: unavailable projection is inconclusive, never a cliff.
		NavigationCliffCheck inconclusive = NavigationBridgeSafety.CheckPath(
			new Vector3(0f, 0.1f, 0f),
			new[] { new Vector2(10f, 0f) },
			(_, _) => null);
		Assert.Equal("ground-projection-missing", inconclusive.Reason);
		Assert.False(NavigationBridgeSafety.ShouldRejectRegionRoute(inconclusive));

		NavigationCliffCheck ramp = NavigationBridgeSafety.CheckPath(
			new Vector3(0f, 0f, 0f),
			new[] { new Vector2(8f, 0f) },
			(seed, _) => seed.X * 0.5f,
			0.5f,
			1.5f,
			4f);
		Assert.True(ramp.Allowed);
		Assert.False(NavigationBridgeSafety.ShouldRejectRegionRoute(ramp));
	}

	[Fact]
	public void Continuous_projection_misses_still_confirm_endpoint_layer_mismatch_but_same_layer_stays_inconclusive()
	{
		// All projections miss: the player's starting height is still compared with the intended stand height.
		NavigationCliffCheck allMissingHigh = NavigationBridgeSafety.CheckPath(
			new Vector3(0f, 1.34f, 0f),
			new[] { new Vector2(10f, 0f) },
			(_, _) => null,
			intendedEndY: 4.80f);
		Assert.False(allMissingHigh.Allowed);
		Assert.Equal("endpoint-layer-mismatch", allMissingHigh.Reason);
		Assert.True(allMissingHigh.EndpointMismatch);
		Assert.True(NavigationBridgeSafety.ShouldRejectRegionRoute(allMissingHigh));

		// First half valid, second half misses: last valid height is still compared with intendedEndY.
		int calls = 0;
		NavigationCliffCheck halfMissingHigh = NavigationBridgeSafety.CheckPath(
			new Vector3(0f, 1.34f, 0f),
			new[] { new Vector2(10f, 0f) },
			(_, _) => ++calls <= 3 ? 1.34f : (float?)null,
			intendedEndY: 4.80f);
		Assert.False(halfMissingHigh.Allowed);
		Assert.Equal("endpoint-layer-mismatch", halfMissingHigh.Reason);
		Assert.True(NavigationBridgeSafety.ShouldRejectRegionRoute(halfMissingHigh));

		// Same-layer misses after valid samples stay inconclusive (r3 contract).
		int sameCalls = 0;
		NavigationCliffCheck sameLayerMiss = NavigationBridgeSafety.CheckPath(
			new Vector3(0f, 0.115f, 0f),
			new[] { new Vector2(10f, 0f) },
			(_, _) => ++sameCalls <= 2 ? (sameCalls == 1 ? 0.4f : 0.728f) : (float?)null,
			intendedEndY: 0.172f);
		Assert.False(sameLayerMiss.Allowed);
		Assert.Equal("ground-projection-missing", sameLayerMiss.Reason);
		Assert.False(NavigationBridgeSafety.ShouldRejectRegionRoute(sameLayerMiss));
		Assert.Equal(0.728f, sameLayerMiss.FromY);

		// Missing samples followed by a valid high sample must still report the confirmed step cliff.
		int cliffCalls = 0;
		NavigationCliffCheck missedThenCliff = NavigationBridgeSafety.CheckPath(
			new Vector3(0f, 0f, 0f),
			new[] { new Vector2(3f, 0f) },
			(_, _) => ++cliffCalls is 1 or 2 ? (float?)null : 4.3f,
			intendedEndY: null);
		Assert.False(missedThenCliff.Allowed);
		Assert.Equal("step-height-cliff", missedThenCliff.Reason);
		Assert.True(NavigationBridgeSafety.ShouldRejectRegionRoute(missedThenCliff));

		// Continuous 4m ramp still passes.
		NavigationCliffCheck ramp = NavigationBridgeSafety.CheckPath(
			new Vector3(0f, 0f, 0f),
			new[] { new Vector2(8f, 0f) },
			(seed, _) => seed.X * 0.5f,
			0.5f,
			1.5f,
			4f);
		Assert.True(ramp.Allowed);
		Assert.False(NavigationBridgeSafety.ShouldRejectRegionRoute(ramp));
	}

	[Fact]
	public void Blocked_approach_failure_policy_triggers_on_recovery_budget_skip_count_or_short_timeout()
	{
		Assert.Equal("no-progress:blocked-approach", NavigationBridgeSafety.BlockedApproachFailureReason);
		Assert.True(NavigationBridgeSafety.BlockedApproachFailureReason.StartsWith("no-progress", StringComparison.Ordinal));
		Assert.False(NavigationBridgeSafety.ShouldFailBlockedApproach(1, 5, 0.99));
		Assert.True(NavigationBridgeSafety.ShouldFailBlockedApproach(2, 1, 0.0));
		Assert.True(NavigationBridgeSafety.ShouldFailBlockedApproach(1, 6, 0.0));
		Assert.True(NavigationBridgeSafety.ShouldFailBlockedApproach(1, 1, 1.0));
	}

	[Fact]
	public void Temporary_collision_obstacle_blocks_forward_area_exempts_foot_and_retreat_and_expires_at_twelve_seconds()
	{
		TemporaryCollisionObstacleTracker tracker = new TemporaryCollisionObstacleTracker();
		Vector2 player = new Vector2(0f, 0f);
		Vector2 toward = new Vector2(5f, 0f);
		Vector2 retreat = new Vector2(0.25f, 0.1f);
		Assert.True(tracker.BlockCollision(player, toward, T0, retreat));
		Vector2 forwardCenter = player + Vector2.Normalize(toward - player) * TemporaryCollisionObstacleTracker.ForwardDistance;
		Assert.True(tracker.IsBlocked(forwardCenter, T0.AddSeconds(1)));
		Assert.False(tracker.IsBlocked(new Vector2(0.25f, 0f), T0.AddSeconds(1)));
		Assert.False(tracker.IsBlocked(retreat, T0.AddSeconds(1)));
		Assert.False(tracker.IsBlocked(forwardCenter + new Vector2(0f, 2f), T0.AddSeconds(1)));
		Assert.True(tracker.IsBlocked(forwardCenter, T0.AddSeconds(11.9)));
		Assert.False(tracker.IsBlocked(forwardCenter, T0.AddSeconds(12.01)));

		// No targetId is part of the obstacle key: it remains effective across target switches.
		Assert.True(tracker.BlockCollision(player, toward, T0.AddSeconds(2)));
		Assert.True(tracker.IsBlocked(forwardCenter, T0.AddSeconds(5)));
		tracker.Reset();
		Assert.False(tracker.IsBlocked(forwardCenter, T0.AddSeconds(5)));
	}

	[Fact]
	public void Temporary_blocked_grid_makes_astar_detour_and_can_report_no_route_in_narrow_corridor()
	{
		TemporaryCollisionObstacleTracker tracker = new TemporaryCollisionObstacleTracker();
		DateTime now = T0;
		SimpleFlatGrid flat = new SimpleFlatGrid(40, 9);
		Vector3 start = new Vector3(0.125f, 0f, 1.125f);
		Vector3 goal = new Vector3(9.875f, 0f, 1.125f);
		Assert.True(tracker.BlockCollision(new Vector2(start.X, start.Z), new Vector2(goal.X, goal.Z), now));
		TemporaryBlockedNavigationGrid wrapper = new TemporaryBlockedNavigationGrid(flat, tracker, tracker.Version, () => now);
		Assert.Same(wrapper, wrapper.Topology);
		Assert.True(wrapper.IsFree(0, 4));
		Assert.False(wrapper.IsFree(3, 4));
		List<Vector3> path = new List<Vector3>();
		List<Vector3> raw = new List<Vector3>();
		Assert.True(GridAStar.TryFindPath(wrapper, start, goal, path, raw));
		Assert.NotEmpty(path);
		Assert.Contains(raw, p => p.Z > 1.6f || p.Z < 0.7f);
		Assert.DoesNotContain(raw, p => tracker.IsBlocked(new Vector2(p.X, p.Z), now));
		now = T0.AddSeconds(12.01);
		Assert.True(wrapper.IsFree(3, 4));

		SimpleFlatGrid narrow = new SimpleFlatGrid(20, 1);
		Vector3 narrowStart = new Vector3(0.125f, 0f, 0.125f);
		Vector3 narrowGoal = new Vector3(4.875f, 0f, 0.125f);
		now = T0;
		Assert.True(tracker.BlockCollision(new Vector2(narrowStart.X, narrowStart.Z), new Vector2(narrowGoal.X, narrowGoal.Z), now));
		TemporaryBlockedNavigationGrid narrowWrapper = new TemporaryBlockedNavigationGrid(narrow, tracker, tracker.Version, () => now);
		List<Vector3> noPath = new List<Vector3>();
		Assert.False(GridAStar.TryFindPath(narrowWrapper, narrowStart, narrowGoal, noPath));
		tracker.Reset();
		Assert.True(narrowWrapper.IsFree(3, 0));
	}

	[Fact]
	public void Temporary_collision_tracker_reads_and_writes_are_thread_safe_under_concurrent_pressure()
	{
		TemporaryCollisionObstacleTracker tracker = new TemporaryCollisionObstacleTracker();
		SimpleFlatGrid grid = new SimpleFlatGrid(40, 9);
		TemporaryBlockedNavigationGrid wrapper = new TemporaryBlockedNavigationGrid(grid, tracker, tracker.Version, () => T0);
		Vector2 player = new Vector2(0.125f, 1.125f);
		Vector2 toward = new Vector2(9.875f, 1.125f);
		using ManualResetEventSlim start = new ManualResetEventSlim(false);
		Task[] tasks = new Task[5];
		for (int reader = 0; reader < 4; reader++)
		{
			int readerIndex = reader;
			tasks[reader] = Task.Run(() =>
			{
				start.Wait();
				for (int i = 0; i < 20000; i++)
				{
					_ = tracker.IsBlocked(new Vector2((i % 40) * 0.25f, ((i + readerIndex) % 9) * 0.25f), T0);
					_ = wrapper.IsFree(i % 40, (i + readerIndex) % 9);
					_ = wrapper.CanTraverse(new Vector3(0.125f, 0f, 1.125f), new Vector3(9.875f, 0f, 1.125f));
					_ = tracker.HasActiveObstacles(T0.AddSeconds(2));
					_ = tracker.Version;
				}
			});
		}
		tasks[4] = Task.Run(() =>
		{
			start.Wait();
			for (int i = 0; i < 4000; i++)
			{
				_ = tracker.BlockCollision(player, toward, T0, player - new Vector2(0.25f, 0f));
				if (i % 3 == 0)
				{
					tracker.Prune(T0.AddSeconds(12.1));
				}
				if (i % 5 == 0)
				{
					tracker.Reset();
				}
			}
		});
		start.Set();
		Exception? failure = Record.Exception(() => Assert.True(Task.WaitAll(tasks, TimeSpan.FromSeconds(30))));
		Assert.Null(failure);
	}

	private static OpenChestOp CreateOp(FloorChestKind kind, bool hoardMode, List<(string Event, object Data)>? events = null)
	{
		return new OpenChestOp(
			new ChestInteractionTarget(Chest, kind),
			default(SiteWorkToken),
			1,
			null,
			null,
			() => hoardMode,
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

	private sealed class SimpleFlatGrid : INavigationGrid
	{
		private const float CellSize = 0.25f;

		public INavigationGrid Topology => this;

		public int Width { get; }

		public int Height { get; }

		internal SimpleFlatGrid(int width, int height)
		{
			Width = width;
			Height = height;
		}

		public (int x, int y) WorldToGrid(Vector3 point)
		{
			return ((int)MathF.Floor(point.X / CellSize), (int)MathF.Floor(point.Z / CellSize));
		}

		public Vector3 GridToWorld(int x, int y)
		{
			return new Vector3((x + 0.5f) * CellSize, 0f, (y + 0.5f) * CellSize);
		}

		public bool IsFree(int x, int y)
		{
			return x >= 0 && y >= 0 && x < Width && y < Height;
		}

		public bool CanStand(Vector3 position)
		{
			(int x, int y) = WorldToGrid(position);
			return IsFree(x, y);
		}

		public bool CanTraverse(Vector3 from, Vector3 to)
		{
			return CanStand(from) && CanStand(to);
		}
	}

	private sealed class FakeNativeBoundary : INativeBoundary
	{
		internal ChestPositionObservation Observation { get; set; }

		internal bool AcceptOnInteract { get; set; }

		internal bool Accepted { get; private set; }

		internal int BeginTemporaryZeroOffsetCalls { get; private set; }

		internal int EndTemporaryZeroOffsetCalls { get; private set; }

		internal int TryChestInteractCalls { get; private set; }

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
			TryChestInteractCalls++;
			Accepted = AcceptOnInteract;
			snapshot = default;
			retry = false;
			return true;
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
