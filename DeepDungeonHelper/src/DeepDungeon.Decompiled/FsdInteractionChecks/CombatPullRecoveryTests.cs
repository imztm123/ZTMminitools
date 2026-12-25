using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using DeepDungeon.Fsd.Dalamud.Coord;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;
using DeepDungeon.Fsd.Dalamud.Map;
using MasterPlayer.MechanicRuntime;
using Xunit;

namespace FsdInteractionChecks;

public sealed class CombatPullRecoveryTests
{
	private static readonly DateTime T0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

	private static List<CombatPullAnchor> ThreeAnchors()
	{
		return new List<CombatPullAnchor>
		{
			new(new Vector3(10f, 0f, 0f), 10f, 10f, "open-door", -1, 1),
			new(new Vector3(0f, 0f, 10f), 10f, 10f, "room-center", 2, -1),
			new(new Vector3(-10f, 0f, 0f), 10f, 10f, "corridor", -1, -1)
		};
	}

	[Fact]
	public void Trigger_requires_nonzero_eligible_conditions_and_two_seconds_or_three_completed_searches()
	{
		CombatPullRecoveryState state = new CombatPullRecoveryState();
		Assert.False(state.ObserveAttackBlocked(1UL, eligible: false, attackRegionSearching: false, T0.AddSeconds(10)));
		Assert.False(state.ObserveAttackBlocked(1UL, eligible: true, attackRegionSearching: true, T0));
		Assert.False(state.ObserveAttackBlocked(1UL, eligible: true, attackRegionSearching: true, T0.AddSeconds(1.9)));
		Assert.True(state.ObserveAttackBlocked(1UL, eligible: true, attackRegionSearching: false, T0.AddSeconds(2.0)));

		CombatPullRecoveryState completed = new CombatPullRecoveryState();
		completed.ObserveAttackBlocked(7UL, eligible: true, attackRegionSearching: true, T0);
		// Each true -> false transition is one completed Exhausted search.
		Assert.False(completed.ObserveAttackBlocked(7UL, eligible: true, attackRegionSearching: false, T0.AddMilliseconds(10)));
		completed.ObserveAttackBlocked(7UL, eligible: true, attackRegionSearching: true, T0.AddMilliseconds(20));
		Assert.False(completed.ObserveAttackBlocked(7UL, eligible: true, attackRegionSearching: false, T0.AddMilliseconds(30)));
		completed.ObserveAttackBlocked(7UL, eligible: true, attackRegionSearching: true, T0.AddMilliseconds(40));
		Assert.True(completed.ObserveAttackBlocked(7UL, eligible: true, attackRegionSearching: false, T0.AddMilliseconds(50)));
	}

	[Fact]
	public void Cooldown_uses_eight_second_ttl_and_releases_at_three_meters_xz()
	{
		CombatPullRecoveryState state = new CombatPullRecoveryState();
		Vector3 origin = new Vector3(100f, 0f, 100f);
		state.Cool(9UL, origin, T0);
		Assert.True(state.IsCooldownActive(9UL, origin + new Vector3(2.99f, 0f, 0f), T0.AddSeconds(1)));
		Assert.True(state.IsCooldownActive(9UL, origin + new Vector3(0f, 5f, -2.99f), T0.AddSeconds(1)));
		Assert.False(state.IsCooldownActive(9UL, origin + new Vector3(3.0f, 0f, 0f), T0.AddSeconds(1)));
		Assert.False(state.IsCooldownActive(9UL, origin, T0.AddSeconds(8.01)));
		Assert.Equal(0, state.CooldownCount);
	}

	[Fact]
	public void Cooldown_remove_and_clear_are_per_target_and_global()
	{
		CombatPullRecoveryState state = new CombatPullRecoveryState();
		state.Cool(1UL, Vector3.Zero, T0);
		state.Cool(2UL, Vector3.One, T0);
		state.RemoveCooldown(1UL);
		Assert.False(state.IsCooldownActive(1UL, Vector3.Zero, T0));
		Assert.True(state.IsCooldownActive(2UL, Vector3.One, T0));
		state.ClearAll();
		Assert.False(state.IsCooldownActive(2UL, Vector3.One, T0));
		Assert.Equal(0, state.CooldownCount);
	}

	[Fact]
	public void Open_door_anchor_collection_uses_only_open_connections_and_center_y()
	{
		FloorMap.Door[] doors =
		{
			new FloorMap.Door(0, 1, Matrix4x4.CreateTranslation(10f, 0f, -3f)),
			new FloorMap.Door(1, 4, Matrix4x4.CreateTranslation(20f, 0f, 4f)),
			new FloorMap.Door(2, 2, Matrix4x4.CreateTranslation(30f, 0f, 6f))
		};
		Vector3?[] centers = new Vector3?[25];
		centers[0] = new Vector3(0f, 2.5f, 0f);
		centers[1] = new Vector3(0f, 3.5f, 0f);
		centers[2] = null;
		ushort[] flags = new ushort[25];
		flags[0] = 1; // bit0 open
		flags[1] = 1; // bit2 closed
		flags[2] = 2; // open connection but no center
		List<NavBitmap.DoorAnchor> anchors = NavBitmap.CollectOpenDoorAnchors(doors, centers, flags);
		NavBitmap.DoorAnchor anchor = Assert.Single(anchors);
		Assert.Equal(0, anchor.Cell);
		Assert.Equal(new Vector3(10f, 2.5f, -3f), anchor.Pos);
	}

	[Fact]
	public void Anchor_selector_prefers_nearest_reachable_open_door_within_4_5_to_20_meters()
	{
		const int width = 101;
		const int height = 3;
		const float pixel = 0.25f;
		Vector3 player = GridToWorld(5, 1, pixel);
		Vector3 target = GridToWorld(8, 1, pixel);
		List<NavBitmap.DoorAnchor> doors = new List<NavBitmap.DoorAnchor>
		{
			new NavBitmap.DoorAnchor(30, GridToWorld(30, 1, pixel)),
			new NavBitmap.DoorAnchor(60, GridToWorld(60, 1, pixel))
		};
		List<CombatPullAnchor> anchors = CombatPullAnchorSelector.Select(
			width, height, pixel,
			(x, y) => x >= 0 && y >= 0 && x < width && y < height,
			p => WorldToGrid(p, pixel),
			(x, y) => GridToWorld(x, y, pixel),
			Array.Empty<(int Room, Vector3 Pos)>(),
			doors,
			player,
			target);
		Assert.NotEmpty(anchors);
		CombatPullAnchor first = anchors[0];
		Assert.Equal("open-door", first.Kind);
		Assert.InRange(first.PathDistanceMeters, 4.5f, 20f);
		Assert.Equal(6.25f, first.PathDistanceMeters, 3);
		Assert.True(first.TargetDistanceMeters >= 4.5f);
		Assert.True(anchors.Count <= CombatPullRecoveryState.MaxPullAnchors);
	}

	[Fact]
	public void Anchor_selector_falls_back_to_room_centers_then_wide_corridor_cells()
	{
		const int width = 101;
		const int height = 9;
		const float pixel = 0.25f;
		Vector3 player = GridToWorld(20, 4, pixel);
		Vector3 target = GridToWorld(34, 4, pixel);
		(int Room, Vector3 Pos)[] rooms =
		{
			(3, GridToWorld(55, 4, pixel))
		};
		List<CombatPullAnchor> roomAnchors = CombatPullAnchorSelector.Select(
			width, height, pixel,
			(x, y) => x >= 0 && y >= 0 && x < width && y < height,
			p => WorldToGrid(p, pixel),
			(x, y) => GridToWorld(x, y, pixel),
			rooms,
			Array.Empty<NavBitmap.DoorAnchor>(),
			player,
			target);
		CombatPullAnchor room = Assert.Single(roomAnchors);
		Assert.Equal("room-center", room.Kind);
		Assert.Equal(3, room.RoomIndex);
		Assert.InRange(room.PathDistanceMeters, 4.5f, 20f);

		List<CombatPullAnchor> corridor = CombatPullAnchorSelector.Select(
			width, height, pixel,
			(x, y) => x >= 0 && y >= 0 && x < width && y < height,
			p => WorldToGrid(p, pixel),
			(x, y) => GridToWorld(x, y, pixel),
			Array.Empty<(int Room, Vector3 Pos)>(),
			Array.Empty<NavBitmap.DoorAnchor>(),
			player,
			target);
		Assert.NotEmpty(corridor);
		Assert.All(corridor, a =>
		{
			Assert.Equal("corridor", a.Kind);
			Assert.InRange(a.PathDistanceMeters, 4.5f, 20f);
		});
		Assert.True(corridor.Count <= CombatPullRecoveryState.MaxPullAnchors);
	}

	[Fact]
	public void Anchor_selector_excludes_tried_points_and_points_too_close_to_target()
	{
		const int width = 101;
		const int height = 3;
		const float pixel = 0.25f;
		Vector3 player = GridToWorld(5, 1, pixel);
		Vector3 target = GridToWorld(15, 1, pixel);
		List<NavBitmap.DoorAnchor> doors = new List<NavBitmap.DoorAnchor>
		{
			new NavBitmap.DoorAnchor(30, GridToWorld(30, 1, pixel)),
			new NavBitmap.DoorAnchor(35, GridToWorld(35, 1, pixel))
		};
		Vector3 tried = GridToWorld(30, 1, pixel);
		List<CombatPullAnchor> anchors = CombatPullAnchorSelector.Select(
			width, height, pixel,
			(x, y) => x >= 0 && y >= 0 && x < width && y < height,
			p => WorldToGrid(p, pixel),
			(x, y) => GridToWorld(x, y, pixel),
			Array.Empty<(int Room, Vector3 Pos)>(),
			doors,
			player,
			target,
			new[] { tried });
		Assert.NotEmpty(anchors);
		Assert.DoesNotContain(anchors, a => Vector3.Distance(a.Position, tried) < 2f);
		Assert.All(anchors, a => Assert.True(a.PathDistanceMeters >= 4.5f));
	}

	[Fact]
	public void Probe_is_throttled_to_500ms_and_stand_clear_finishes_pull()
	{
		CombatPullRecoveryState state = new CombatPullRecoveryState();
		Assert.True(state.TryBeginPull(5UL, Vector3.Zero, ThreeAnchors(), T0));
		int probes = 0;
		bool? answer = false;
		CombatPullTickAction first = state.Tick(Vector3.Zero, () => { probes++; return answer; }, T0);
		Assert.Equal(CombatPullTickAction.ContinueMoving, first);
		Assert.Equal(0, probes);
		Assert.Equal(CombatPullTickAction.ContinueMoving, state.Tick(Vector3.Zero, () => { probes++; return answer; }, T0.AddMilliseconds(500)));
		Assert.Equal(1, probes);
		Assert.Equal(CombatPullTickAction.ContinueMoving, state.Tick(Vector3.Zero, () => { probes++; return answer; }, T0.AddMilliseconds(700)));
		Assert.Equal(1, probes);
		answer = true;
		CombatPullTickAction done = state.Tick(Vector3.Zero, () => { probes++; return answer; }, T0.AddSeconds(1));
		Assert.Equal(CombatPullTickAction.FinishedStandClear, done);
		Assert.Equal(2, probes);
		Assert.Equal(CombatPullPhase.Idle, state.Phase);
	}

	[Fact]
	public void Target_drift_of_3_5_meters_exits_immediately_without_probe()
	{
		CombatPullRecoveryState state = new CombatPullRecoveryState();
		Assert.True(state.TryBeginPull(5UL, Vector3.Zero, ThreeAnchors(), T0));
		int probes = 0;
		Func<bool?> probe = () => { probes++; return false; };
		Assert.Equal(CombatPullTickAction.ContinueMoving, state.Tick(new Vector3(3.49f, 0f, 0f), probe, T0.AddMilliseconds(500)));
		Assert.Equal(1, probes);
		Assert.Equal(CombatPullTickAction.FinishedDrift, state.Tick(new Vector3(3.5f, 0f, 0f), probe, T0.AddMilliseconds(600)));
		Assert.Equal(1, probes);
		Assert.Equal(CombatPullPhase.Idle, state.Phase);
	}

	[Fact]
	public void Failed_anchor_navigation_rotates_and_exhausts_after_three_anchors()
	{
		CombatPullRecoveryState state = new CombatPullRecoveryState();
		Assert.True(state.TryBeginPull(11UL, Vector3.Zero, ThreeAnchors(), T0));
		Assert.Equal(CombatPullNavigationResult.Failed, CombatPositionRecoveryController.ToPullNavigationResult(NavigationState.Failed));
		Assert.Equal(CombatPullNavigationResult.Failed, CombatPositionRecoveryController.ToPullNavigationResult(NavigationState.StuckGiveUp));
		Assert.Equal(CombatPullNavigationResult.Arrived, CombatPositionRecoveryController.ToPullNavigationResult(NavigationState.Arrived));

		Assert.Equal(CombatPullNavigationAction.Rotated, state.ObserveAnchorNavigation(CombatPullNavigationResult.Failed, T0.AddMilliseconds(100)));
		Assert.Equal(1, state.AnchorIndex);
		Assert.Equal(CombatPullPhase.Pulling, state.Phase);
		Assert.Equal(CombatPullNavigationAction.Rotated, state.ObserveAnchorNavigation(CombatPullNavigationResult.Failed, T0.AddMilliseconds(200)));
		Assert.Equal(2, state.AnchorIndex);
		Assert.Equal(CombatPullNavigationAction.Exhausted, state.ObserveAnchorNavigation(CombatPullNavigationResult.Failed, T0.AddMilliseconds(300)));
		Assert.Equal(CombatPullPhase.Idle, state.Phase);
	}

	[Fact]
	public void Arrival_waits_1500ms_then_rotates_or_finishes_when_stand_is_clear()
	{
		CombatPullRecoveryState state = new CombatPullRecoveryState();
		Assert.True(state.TryBeginPull(12UL, Vector3.Zero, ThreeAnchors(), T0));
		Assert.Equal(CombatPullNavigationAction.Moving, state.ObserveAnchorNavigation(CombatPullNavigationResult.Moving, T0));
		Assert.Equal(CombatPullNavigationAction.Arrived, state.ObserveAnchorNavigation(CombatPullNavigationResult.Arrived, T0.AddMilliseconds(100)));
		Assert.Equal(CombatPullPhase.WaitingAtAnchor, state.Phase);
		Assert.Equal(CombatPullTickAction.None, state.Tick(Vector3.Zero, null, T0.AddMilliseconds(500)));
		Assert.Equal(CombatPullTickAction.RotateAnchor, state.Tick(Vector3.Zero, null, T0.AddMilliseconds(1600)));
		Assert.Equal(1, state.AnchorIndex);
		Assert.Equal(CombatPullPhase.Pulling, state.Phase);

		CombatPullRecoveryState clear = new CombatPullRecoveryState();
		Assert.True(clear.TryBeginPull(12UL, Vector3.Zero, ThreeAnchors(), T0));
		clear.ObserveAnchorNavigation(CombatPullNavigationResult.Arrived, T0);
		Assert.Equal(CombatPullTickAction.FinishedStandClear, clear.Tick(Vector3.Zero, () => true, T0.AddMilliseconds(600)));
		Assert.Equal(CombatPullPhase.Idle, clear.Phase);
	}

	[Fact]
	public void Anchor_timeout_and_total_timeout_are_bounded()
	{
		CombatPullRecoveryState state = new CombatPullRecoveryState();
		Assert.True(state.TryBeginPull(13UL, Vector3.Zero, ThreeAnchors(), T0));
		Assert.Equal(CombatPullTickAction.RotateAnchor, state.Tick(Vector3.Zero, () => false, T0.AddSeconds(8)));
		Assert.Equal(1, state.AnchorIndex);
		Assert.Equal(CombatPullTickAction.RotateAnchor, state.Tick(Vector3.Zero, () => false, T0.AddSeconds(16)));
		Assert.Equal(2, state.AnchorIndex);
		Assert.Equal(CombatPullTickAction.Exhausted, state.Tick(Vector3.Zero, () => false, T0.AddSeconds(24)));
		Assert.Equal(CombatPullPhase.Idle, state.Phase);
	}

	[Fact]
	public void Pull_cycles_are_capped_at_two_per_target_and_progress_does_not_reset_them()
	{
		CombatPullRecoveryState state = new CombatPullRecoveryState();
		Assert.True(state.TryBeginPull(21UL, Vector3.Zero, ThreeAnchors(), T0));
		Assert.Equal(1, state.CyclesForTarget(21UL));
		state.Tick(new Vector3(3.5f, 0f, 0f), null, T0.AddMilliseconds(100));
		Assert.True(state.TryBeginPull(21UL, Vector3.Zero, ThreeAnchors(), T0.AddSeconds(1)));
		Assert.Equal(2, state.CyclesForTarget(21UL));
		state.Tick(new Vector3(3.5f, 0f, 0f), null, T0.AddSeconds(1.1));
		Assert.False(state.TryBeginPull(21UL, Vector3.Zero, ThreeAnchors(), T0.AddSeconds(2)));
		state.OnTargetProgress(21UL);
		Assert.Equal(2, state.CyclesForTarget(21UL));
		Assert.False(state.TryBeginPull(21UL, Vector3.Zero, ThreeAnchors(), T0.AddSeconds(3)));
		state.ForgetTarget(21UL);
		Assert.True(state.TryBeginPull(21UL, Vector3.Zero, ThreeAnchors(), T0.AddSeconds(3)));
		state.ClearAll();
		Assert.Equal(0, state.CyclesForTarget(21UL));
	}

	[Fact]
	public void Zero_offset_excludes_blocked_aggro_only_when_an_alternative_exists()
	{
		Assert.False(CombatPullRecoveryState.ShouldExcludeBlockedAggro(
			hasYOffset: true, blockedAggroId: 7UL, hasAlternativeAggro: true));
		Assert.False(CombatPullRecoveryState.ShouldExcludeBlockedAggro(
			hasYOffset: false, blockedAggroId: 0UL, hasAlternativeAggro: true));
		Assert.False(CombatPullRecoveryState.ShouldExcludeBlockedAggro(
			hasYOffset: false, blockedAggroId: 7UL, hasAlternativeAggro: false));
		Assert.True(CombatPullRecoveryState.ShouldExcludeBlockedAggro(
			hasYOffset: false, blockedAggroId: 7UL, hasAlternativeAggro: true));
	}

	[Fact]
	public void Dot_progress_during_pull_does_not_finish_motion_or_reset_cycles()
	{
		CombatPullRecoveryState state = new CombatPullRecoveryState();
		Assert.True(state.TryBeginPull(41UL, Vector3.Zero, ThreeAnchors(), T0));
		state.Cool(41UL, Vector3.Zero, T0);
		state.OnTargetProgress(41UL);
		Assert.Equal(CombatPullPhase.Pulling, state.Phase);
		Assert.Equal(1, state.CyclesForTarget(41UL));
		Assert.False(state.IsCooldownActive(41UL, Vector3.Zero, T0));
		Assert.Equal(
			CombatPullTickAction.ContinueMoving,
			state.Tick(Vector3.Zero, () => false, T0.AddMilliseconds(500)));
		Assert.Equal(CombatPullPhase.Pulling, state.Phase);
	}

	[Fact]
	public void Pull_exhausted_blocks_repeated_cycles_and_unlocks_only_after_three_meter_drift()
	{
		CombatPullRecoveryState state = new CombatPullRecoveryState();
		Vector3 origin = new Vector3(10f, 0f, 10f);
		state.Cool(51UL, origin, T0);
		Assert.True(state.TryMarkPullExhausted(51UL, origin));
		Assert.False(state.TryMarkPullExhausted(51UL, origin));
		Assert.Equal(1, state.ExhaustedCount);
		Assert.True(state.IsPullExhaustedActive(51UL, origin + new Vector3(2.99f, 0f, 0f), T0.AddSeconds(21)));
		Assert.True(state.IsTargetUnavailable(51UL, origin + new Vector3(2.99f, 0f, 0f), T0.AddSeconds(21)));
		Assert.False(state.TryBeginPull(51UL, origin, ThreeAnchors(), T0.AddSeconds(21)));
		Assert.False(state.IsPullExhaustedActive(51UL, origin + new Vector3(3.0f, 0f, 0f), T0.AddSeconds(22)));
		Assert.False(state.IsTargetUnavailable(51UL, origin + new Vector3(3.0f, 0f, 0f), T0.AddSeconds(22)));
		Assert.Equal(0, state.ExhaustedCount);
		Assert.True(state.TryBeginPull(51UL, origin, ThreeAnchors(), T0.AddSeconds(22)));
	}

	[Fact]
	public void External_preemption_cancels_motion_preserves_cooldowns_and_resets_pull_timer()
	{
		CombatPullRecoveryState state = new CombatPullRecoveryState();
		state.Cool(61UL, Vector3.One, T0);
		Assert.True(state.TryBeginPull(62UL, Vector3.Zero, ThreeAnchors(), T0));
		state.CancelMotionKeepCooldowns();
		Assert.Equal(CombatPullPhase.Idle, state.Phase);
		Assert.True(state.IsCooldownActive(61UL, Vector3.One, T0));
		Assert.Equal(1, state.CyclesForTarget(62UL));
		Assert.True(state.TryBeginPull(62UL, Vector3.Zero, ThreeAnchors(), T0.AddSeconds(20)));
		Assert.Equal(
			CombatPullTickAction.ContinueMoving,
			state.Tick(Vector3.Zero, () => false, T0.AddSeconds(21)));
	}

	[Fact]
	public void Live_but_untargetable_actor_keeps_pull_state_while_dead_or_missing_clears_it()
	{
		Assert.True(CombatPositionRecoveryController.ShouldKeepPullState(
			found: true, alive: true, targetable: false, hp: 1));
		Assert.False(CombatPositionRecoveryController.ShouldKeepPullState(
			found: true, alive: false, targetable: true, hp: 1));
		Assert.False(CombatPositionRecoveryController.ShouldKeepPullState(
			found: false, alive: true, targetable: true, hp: 1));
		Assert.False(CombatPositionRecoveryController.ShouldKeepPullState(
			found: true, alive: true, targetable: true, hp: 0));
	}

	[Fact]
	public void Wall_adjacent_open_door_snaps_to_a_reachable_three_by_three_clear_cell()
	{
		const int width = 101;
		const int height = 5;
		const float pixel = 0.25f;
		Vector3 player = GridToWorld(5, 3, pixel);
		Vector3 target = GridToWorld(6, 3, pixel);
		List<NavBitmap.DoorAnchor> doors = new List<NavBitmap.DoorAnchor>
		{
			new NavBitmap.DoorAnchor(25, GridToWorld(25, 2, pixel))
		};
		List<CombatPullAnchor> anchors = CombatPullAnchorSelector.Select(
			width, height, pixel,
			(x, y) => x >= 0 && y >= 2 && y <= 4 && x < width,
			p => WorldToGrid(p, pixel),
			(x, y) => GridToWorld(x, y, pixel),
			Array.Empty<(int Room, Vector3 Pos)>(),
			doors,
			player,
			target);
		CombatPullAnchor anchor = Assert.Single(anchors);
		Assert.Equal("open-door", anchor.Kind);
		Assert.Equal(25, anchor.DoorCell);
		Assert.Equal(GridToWorld(25, 3, pixel), anchor.Position);
	}

	[Fact]
	public void Player_death_reset_clears_motion_cooldowns_cycles_and_exhaustion()
	{
		CombatPullRecoveryState state = new CombatPullRecoveryState();
		state.Cool(71UL, Vector3.One, T0);
		Assert.True(state.TryBeginPull(71UL, Vector3.One, ThreeAnchors(), T0));
		Assert.True(state.TryMarkPullExhausted(71UL, Vector3.One));
		state.ClearAll();
		Assert.Equal(CombatPullPhase.Idle, state.Phase);
		Assert.Equal(0, state.CooldownCount);
		Assert.Equal(0, state.ExhaustedCount);
		Assert.Equal(0, state.CyclesForTarget(71UL));
		Assert.False(state.HasTransientState);
	}

	[Fact]
	public void Attack_suspended_guard_preserves_new_pull_and_harness_clears_motion_otherwise()
	{
		CombatPullRecoveryState state = new CombatPullRecoveryState();
		state.Cool(2UL, Vector3.One, T0);
		Assert.True(state.TryBeginPull(22UL, Vector3.Zero, ThreeAnchors(), T0));
		state.SuppressAttackSuspendedReset = true;
		Assert.False(state.HandleAttackSuspended());
		Assert.Equal(CombatPullPhase.Pulling, state.Phase);
		state.SuppressAttackSuspendedReset = false;
		Assert.True(state.HandleAttackSuspended());
		Assert.Equal(CombatPullPhase.Idle, state.Phase);
		Assert.True(state.IsCooldownActive(2UL, Vector3.One, T0));
	}

	[Fact]
	public void Full_lifecycle_reset_clears_cooldowns_cycles_and_target_state_without_touching_offset()
	{
		CombatPullRecoveryState state = new CombatPullRecoveryState();
		state.Cool(31UL, Vector3.One, T0);
		state.Cool(32UL, Vector3.One, T0);
		Assert.True(state.TryBeginPull(31UL, Vector3.Zero, ThreeAnchors(), T0));
		state.ForgetTarget(31UL);
		Assert.Equal(CombatPullPhase.Idle, state.Phase);
		Assert.False(state.IsCooldownActive(31UL, Vector3.One, T0));
		Assert.True(state.IsCooldownActive(32UL, Vector3.One, T0));
		state.ClearAll();
		Assert.False(state.IsCooldownActive(32UL, Vector3.One, T0));
		Assert.Equal(0, state.CyclesForTarget(31UL));
		Assert.False(state.HasTransientState);
		// There is deliberately no temporary-zero API on this state machine.
		Assert.DoesNotContain(typeof(CombatPullRecoveryState).GetMethods(
			System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic),
			m => m.Name.Contains("TemporaryZero", StringComparison.OrdinalIgnoreCase));
	}

	private static Vector3 GridToWorld(int x, int y, float pixel)
	{
		return new Vector3((x + 0.5f) * pixel, 0f, (y + 0.5f) * pixel);
	}

	private static (int x, int y) WorldToGrid(Vector3 p, float pixel)
	{
		return ((int)(p.X / pixel), (int)(p.Z / pixel));
	}
}
