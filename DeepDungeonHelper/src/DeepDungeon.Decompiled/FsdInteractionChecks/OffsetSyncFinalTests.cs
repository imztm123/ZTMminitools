using System;
using System.Collections.Generic;
using System.Numerics;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud;
using Xunit;

namespace FsdInteractionChecks;

[Collection("FixedPartyOffsetBridge")]
public sealed class OffsetSyncFinalTests
{
	[Fact]
	public void ComputeAppliedOffset_clamps_and_respects_hook_and_zero_lease()
	{
		TemporaryOffsetLeaseSet leases = new TemporaryOffsetLeaseSet();
		Assert.Equal(0f, TemporaryOffsetLeaseSet.ComputeAppliedOffset(-7f, leases, hookActive: false));
		Assert.Equal(-7f, TemporaryOffsetLeaseSet.ComputeAppliedOffset(-7f, leases, hookActive: true));
		leases.Acquire("combat:raise", -3.5f, DateTime.UtcNow);
		Assert.Equal(0f, TemporaryOffsetLeaseSet.ComputeAppliedOffset(0f, leases, hookActive: true));
		Assert.Equal(-3.5f, TemporaryOffsetLeaseSet.ComputeAppliedOffset(-7f, leases, hookActive: true));
		leases.Acquire("zero", 0f, DateTime.UtcNow);
		Assert.Equal(0f, leases.EffectiveOffset(5f));
		leases.Clear();
		leases.Acquire("deep", -3.5f, DateTime.UtcNow);
		Assert.Equal(-2f, leases.EffectiveOffset(-2f));
		Assert.Equal(0f, leases.EffectiveOffset(0f));
		leases.Acquire("bad", float.NaN, DateTime.UtcNow);
		Assert.Equal(0f, leases.EffectiveOffset(-7f));
		leases.Clear();
		leases.Acquire("over", -99f, DateTime.UtcNow);
		Assert.Equal(-15f, leases.EffectiveOffset(-15f));
		Assert.Equal(0f, leases.EffectiveOffset(float.PositiveInfinity));
	}

	[Fact]
	public void Offset_pulse_machine_retains_casting_then_starts_and_runs_two_frames()
	{
		OffsetSyncPulseMachine machine = new OffsetSyncPulseMachine();
		DateTime t0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
		Vector3 p = Vector3.Zero;
		machine.Request(-7f, -3.2f, t0);
		Assert.Equal(OffsetSyncPulseTickAction.None, machine.Tick(p, false, false, false, false, false, t0));
		Assert.Equal(OffsetSyncPulseTickAction.None, machine.Tick(p, true, false, false, false, false, t0.AddMilliseconds(20)));
		Assert.True(machine.HasPending);
		Assert.Equal(OffsetSyncPulseTickAction.Start, machine.Tick(p, false, false, false, false, false, t0.AddMilliseconds(30)));
		Assert.True(machine.IsActive);
		Assert.Equal(OffsetSyncPulseTickAction.Continue, machine.Tick(p, false, false, false, false, false, t0.AddMilliseconds(40)));
		Assert.Equal(OffsetSyncPulseTickAction.Stop, machine.Tick(p, false, false, false, false, false, t0.AddMilliseconds(50)));
		Assert.False(machine.IsActive);
	}

	[Fact]
	public void Offset_pulse_machine_rejects_moving_first_frame_and_expires_waiting_requests()
	{
		OffsetSyncPulseMachine machine = new OffsetSyncPulseMachine();
		DateTime t0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
		machine.Request(-7f, -3.2f, t0);
		Assert.Equal(OffsetSyncPulseTickAction.None, machine.Tick(Vector3.Zero, false, false, false, false, false, t0));
		Assert.Equal(OffsetSyncPulseTickAction.None, machine.Tick(new Vector3(1f, 0f, 0f), false, false, false, false, false, t0.AddMilliseconds(20)));
		Assert.False(machine.HasPending);
		machine.Request(-7f, -3.2f, t0.AddSeconds(10));
		machine.Tick(Vector3.Zero, false, false, false, false, false, t0.AddSeconds(10));
		Assert.Equal(OffsetSyncPulseTickAction.None, machine.Tick(Vector3.Zero, true, false, false, false, false, t0.AddSeconds(11)));
		Assert.Equal(OffsetSyncPulseTickAction.None, machine.Tick(Vector3.Zero, false, false, false, false, false, t0.AddSeconds(12.1)));
		Assert.False(machine.HasPending);
		machine.Stop();
		Assert.False(machine.IsActive);
		Assert.False(machine.HasPending);
	}

	[Fact]
	public void Offset_pulse_machine_cooldown_and_interrupts()
	{
		OffsetSyncPulseMachine machine = new OffsetSyncPulseMachine();
		DateTime t0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
		Vector3 p = Vector3.Zero;
		machine.Request(-7f, -3.2f, t0);
		machine.Tick(p, false, false, false, false, false, t0);
		Assert.Equal(OffsetSyncPulseTickAction.Start, machine.Tick(p, false, false, false, false, false, t0.AddMilliseconds(10)));
		machine.Request(-3.2f, -2.8f, t0.AddMilliseconds(20));
		machine.Stop();
		Assert.Equal(OffsetSyncPulseTickAction.None, machine.Tick(p, false, false, false, false, false, t0.AddMilliseconds(200)));
		Assert.False(machine.HasPending);
		machine.Request(-7f, -3.2f, t0.AddMilliseconds(360));
		Assert.Equal(OffsetSyncPulseTickAction.Start, machine.Tick(p, false, false, false, false, false, t0.AddMilliseconds(360)));
		Assert.Equal(OffsetSyncPulseTickAction.Continue, machine.Tick(p, false, false, false, false, false, t0.AddMilliseconds(370)));
		Assert.Equal(OffsetSyncPulseTickAction.Stop, machine.Tick(p, false, true, false, false, false, t0.AddMilliseconds(380)));
	}

	[Fact]
	public void Bridge_refcounts_rolls_back_errors_and_updates_atomically()
	{
		int acquireCalls = 0;
		int releaseCalls = 0;
		bool throwOnAcquire = false;
		Action<string, float> acquire = (lease, target) =>
		{
			if (throwOnAcquire) throw new InvalidOperationException("test");
			acquireCalls++;
		};
		Action<string> release = lease => releaseCalls++;
		FixedPartyOffsetBridge.Register(acquire, release);
		try
		{
			FixedPartyOffsetBridge.AcquireOnce("test:lease", -3.2f);
			FixedPartyOffsetBridge.AcquireOnce("test:lease", -3.2f);
			Assert.Equal(1, acquireCalls);
			FixedPartyOffsetBridge.Acquire("test:lease", -3.2f);
			Assert.Equal(2, acquireCalls);
			FixedPartyOffsetBridge.Release("test:lease");
			Assert.Equal(0, releaseCalls);
			FixedPartyOffsetBridge.Release("test:lease");
			Assert.Equal(1, releaseCalls);
			Assert.False(FixedPartyOffsetBridge.IsActive("test:lease"));
			throwOnAcquire = true;
			Assert.Throws<InvalidOperationException>(() => FixedPartyOffsetBridge.AcquireOnce("test:bad", -3f));
			Assert.False(FixedPartyOffsetBridge.IsActive("test:bad"));
			throwOnAcquire = false;
			acquireCalls = releaseCalls = 0;
			FixedPartyOffsetBridge.AcquireOnce("test:update", -4f);
			FixedPartyOffsetBridge.AcquireOrUpdate("test:update", -3.6f);
			Assert.Equal(2, acquireCalls);
			Assert.Equal(0, releaseCalls);
			FixedPartyOffsetBridge.ForceRelease("test:update");
			Assert.Equal(1, releaseCalls);
		}
		finally
		{
			FixedPartyOffsetBridge.Unregister(acquire, release);
		}
	}

	[Fact]
	public void Overlay_policy_hides_zero_offset_outside_deep_dungeon_and_shows_active_lease_inside()
	{
		Assert.False(YAxisOverlayPolicy.ShouldDraw(0f, inDeepDungeon: false, hasTemporaryLease: false));
		Assert.False(YAxisOverlayPolicy.ShouldDraw(0f, inDeepDungeon: false, hasTemporaryLease: true));
		Assert.False(YAxisOverlayPolicy.ShouldDraw(0f, inDeepDungeon: true, hasTemporaryLease: false));
		Assert.True(YAxisOverlayPolicy.ShouldDraw(0f, inDeepDungeon: true, hasTemporaryLease: true));
		Assert.True(YAxisOverlayPolicy.ShouldDraw(-7f, inDeepDungeon: true, hasTemporaryLease: false));
		Assert.True(YAxisOverlayPolicy.ShouldDraw(-3.2f, inDeepDungeon: true, hasTemporaryLease: true));
		Assert.False(YAxisOverlayPolicy.ShouldDraw(-7f, inDeepDungeon: false, hasTemporaryLease: false));
		Assert.False(YAxisOverlayPolicy.ShouldDraw(float.NaN, inDeepDungeon: true, hasTemporaryLease: true));
		Assert.False(YAxisOverlayPolicy.ShouldDraw(float.PositiveInfinity, inDeepDungeon: true, hasTemporaryLease: false));
	}

	[Fact]
	public void Combat_offset_policy_separates_pull_aggro_doorway_pull_and_fallback_kill()
	{
		Assert.True(CombatOffsetRaisePolicy.ShouldRaiseForAggroPull(-7f, hasCombatTarget: true, targetAggroed: false, normalClear: true, offsetBlocked: true, attackRegionUnreachable: false));
		Assert.True(CombatOffsetRaisePolicy.ShouldRaiseForAggroPull(-7f, hasCombatTarget: true, targetAggroed: false, normalClear: false, offsetBlocked: false, attackRegionUnreachable: true));
		Assert.False(CombatOffsetRaisePolicy.ShouldRaiseForAggroPull(-7f, hasCombatTarget: true, targetAggroed: true, normalClear: true, offsetBlocked: true, attackRegionUnreachable: true));
		Assert.False(CombatOffsetRaisePolicy.ShouldRaiseForAggroPull(0f, hasCombatTarget: true, targetAggroed: false, normalClear: true, offsetBlocked: true, attackRegionUnreachable: true));

		Assert.True(CombatOffsetRaisePolicy.ShouldReleasePullAggroLease(CombatOffsetLeasePhase.PullAggro, targetAggroed: true, targetHpDropped: false));
		Assert.True(CombatOffsetRaisePolicy.ShouldReleasePullAggroLease(CombatOffsetLeasePhase.PullAggro, targetAggroed: false, targetHpDropped: true));
		Assert.False(CombatOffsetRaisePolicy.ShouldReleasePullAggroLease(CombatOffsetLeasePhase.PullAggro, targetAggroed: false, targetHpDropped: false));
		Assert.False(CombatOffsetRaisePolicy.ShouldReleasePullAggroLease(CombatOffsetLeasePhase.FallbackKill, targetAggroed: true, targetHpDropped: true));
		Assert.False(CombatOffsetRaisePolicy.ShouldReleasePullAggroLease(CombatOffsetLeasePhase.None, targetAggroed: true, targetHpDropped: true));

		Assert.True(CombatOffsetRaisePolicy.ShouldTryDoorwayPullBeforeFallback(targetAggroed: true, currentOffset: -7f, pullExhausted: false));
		Assert.False(CombatOffsetRaisePolicy.ShouldTryDoorwayPullBeforeFallback(targetAggroed: true, currentOffset: -7f, pullExhausted: true));
		Assert.False(CombatOffsetRaisePolicy.ShouldTryDoorwayPullBeforeFallback(targetAggroed: false, currentOffset: -7f, pullExhausted: false));

		Assert.True(CombatOffsetRaisePolicy.ShouldUseFallbackKillLease(targetAggroed: true, currentOffset: -7f, pullExhausted: true));
		Assert.False(CombatOffsetRaisePolicy.ShouldUseFallbackKillLease(targetAggroed: true, currentOffset: -7f, pullExhausted: false));
		Assert.False(CombatOffsetRaisePolicy.ShouldUseFallbackKillLease(targetAggroed: true, currentOffset: 0f, pullExhausted: true));
	}

	[Fact]
	public void Near_chest_and_combat_probe_points_clamp_far_players_near_target()
	{
		Vector3 chest = new Vector3(10f, 1.5f, 20f);
		Vector3 farPlayer = new Vector3(50f, 0.2f, 20f);
		Vector3 probe = ChestOffsetFallbackPolicy.ComputeNearChestProbePoint(farPlayer, chest, 1.2f);
		Assert.Equal(11.2f, probe.X, 3);
		Assert.Equal(1.5f, probe.Y, 3);
		Assert.Equal(20f, probe.Z, 3);

		Vector3 nearPlayer = new Vector3(10.5f, 1.4f, 20f);
		Assert.Equal(nearPlayer, ChestOffsetFallbackPolicy.ComputeNearChestProbePoint(nearPlayer, chest, 1.2f));

		Vector3 farCombatProbe = DeepDungeon.Fsd.Dalamud.Runtime.Floor.CombatPositionRecoveryController.ComputeSightProbeOrigin(
			new Vector3(40f, 0f, 0f), new Vector3(0f, 2f, 0f), 25f);
		Assert.Equal(10f, farCombatProbe.X, 3);
		Assert.Equal(2f, farCombatProbe.Y, 3);
		Assert.Equal(0f, farCombatProbe.Z, 3);

		Vector3 inRangePlayer = new Vector3(12f, 2f, 0f);
		Assert.Equal(inRangePlayer, DeepDungeon.Fsd.Dalamud.Runtime.Floor.CombatPositionRecoveryController.ComputeSightProbeOrigin(
			inRangePlayer, new Vector3(0f, 2f, 0f), 25f));
	}

	[Fact]
	public void Chest_interact_retry_offset_steps_quickly_into_vertical_interact_range_and_zero()
	{
		Assert.Equal(-2.0f, ChestOffsetFallbackPolicy.NextInteractRetryOffset(-7.0f), 3);
		Assert.Equal(-2.0f, ChestOffsetFallbackPolicy.NextInteractRetryOffset(-3.8f), 3);
		Assert.Equal(-1.0f, ChestOffsetFallbackPolicy.NextInteractRetryOffset(-2.0f), 3);
		Assert.Equal(0.0f, ChestOffsetFallbackPolicy.NextInteractRetryOffset(-1.0f), 3);
		Assert.Equal(0.0f, ChestOffsetFallbackPolicy.NextInteractRetryOffset(0.0f), 3);
	}

	[Fact]
	public void Offset_stall_timers_and_stationary_pull_escalation_speed_up_recovery_without_changing_zero_mode()
	{
		TimeSpan defInit = TimeSpan.FromSeconds(15);
		TimeSpan defRec = TimeSpan.FromSeconds(6);
		Assert.Equal(defInit, CombatOffsetRaisePolicy.GetNoProgressLimit(false, false, false, defInit, defRec));
		Assert.Equal(defRec, CombatOffsetRaisePolicy.GetNoProgressLimit(false, true, true, defInit, defRec));
		Assert.Equal(TimeSpan.FromSeconds(3.5), CombatOffsetRaisePolicy.GetNoProgressLimit(true, false, false, defInit, defRec));
		Assert.Equal(TimeSpan.FromSeconds(2.5), CombatOffsetRaisePolicy.GetNoProgressLimit(true, true, false, defInit, defRec));
		Assert.Equal(TimeSpan.FromSeconds(2.0), CombatOffsetRaisePolicy.GetNoProgressLimit(true, false, true, defInit, defRec));
		Assert.Equal(TimeSpan.FromSeconds(2.0), CombatOffsetRaisePolicy.GetNoProgressLimit(true, true, true, defInit, defRec));

		Assert.Equal(-2.4f, CombatOffsetRaisePolicy.NextStallStep(-3.2f), 3);
		Assert.Equal(0.0f, CombatOffsetRaisePolicy.NextStallStep(-0.5f), 3);

		Assert.True(CombatOffsetRaisePolicy.ShouldEscalateStationaryPullToFallback(true, -7f, 0.3f, 1));
		Assert.False(CombatOffsetRaisePolicy.ShouldEscalateStationaryPullToFallback(true, -7f, 1.4f, 1));
		Assert.False(CombatOffsetRaisePolicy.ShouldEscalateStationaryPullToFallback(true, -7f, 0.2f, 0));
		Assert.False(CombatOffsetRaisePolicy.ShouldEscalateStationaryPullToFallback(false, -7f, 0.2f, 1));
		Assert.False(CombatOffsetRaisePolicy.ShouldEscalateStationaryPullToFallback(true, 0f, 0.2f, 1));
	}

	[Fact]
	public void Action_evidence_detects_rejected_targeted_actions_without_effects()
	{
		using DeepDungeon.Fsd.Dalamud.Encounter.CombatActionEvidence evidence = new DeepDungeon.Fsd.Dalamud.Encounter.CombatActionEvidence(null);
		DateTime t0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
		Assert.False(evidence.HasRejectedTargetedActionSince(100uL, t0));

		evidence.Observe(new DeepDungeon.Fsd.Dalamud.Encounter.CombatActionEvidence.ActionCall(
			t0.AddMilliseconds(500), false, FFXIVClientStructs.FFXIV.Client.Game.ActionType.Action, 123u, 100uL, 100uL, null, BlockedByMechanic: true, ClientResult: false, null, null, null));
		Assert.False(evidence.HasRejectedTargetedActionSince(100uL, t0));

		evidence.Observe(new DeepDungeon.Fsd.Dalamud.Encounter.CombatActionEvidence.ActionCall(
			t0.AddSeconds(1), false, FFXIVClientStructs.FFXIV.Client.Game.ActionType.Action, 123u, 100uL, 100uL, null, BlockedByMechanic: false, ClientResult: false, null, null, null));
		Assert.True(evidence.HasRejectedTargetedActionSince(100uL, t0));

		evidence.Observe(new DeepDungeon.Fsd.Dalamud.Encounter.CombatActionEvidence.EffectReceipt(
			t0.AddSeconds(1.5), 1u, 1, 123u, 100uL, 1u, 1u, Array.Empty<MasterPlayer.MechanicRuntime.MechanicActionEffectTarget>()));
		Assert.False(evidence.HasRejectedTargetedActionSince(100uL, t0));
	}

	[Fact]
	public void Anchor_selector_finds_far_open_door_up_to_95m_and_snaps_narrow_doorways()
	{
		const int width = 400;
		const int height = 11;
		const float pixel = 0.25f;
		Vector3 player = new Vector3(10 * pixel, 0f, 5 * pixel);
		Vector3 target = new Vector3(18 * pixel, 0f, 5 * pixel);
		// Open doorway 85m away (cell 350 -> 340 * 0.25 = 85m), while room-center is 10m away.
		List<DeepDungeon.Fsd.Dalamud.Coord.NavBitmap.DoorAnchor> doors = new()
		{
			new DeepDungeon.Fsd.Dalamud.Coord.NavBitmap.DoorAnchor(13, new Vector3(350 * pixel, 0f, 5 * pixel))
		};
		(int Room, Vector3 Pos)[] rooms = { (14, new Vector3(50 * pixel, 0f, 5 * pixel)) };
		List<DeepDungeon.Fsd.Dalamud.Runtime.Floor.CombatPullAnchor> anchors =
			DeepDungeon.Fsd.Dalamud.Runtime.Floor.CombatPullAnchorSelector.Select(
				width, height, pixel,
				(x, y) => x >= 0 && y >= 0 && x < width && y < height,
				p => ((int)MathF.Round(p.X / pixel), (int)MathF.Round(p.Z / pixel)),
				(x, y) => new Vector3(x * pixel, 0f, y * pixel),
				rooms,
				doors,
				player,
				target);
		Assert.NotEmpty(anchors);
		Assert.Equal("open-door", anchors[0].Kind);
		Assert.InRange(anchors[0].PathDistanceMeters, 84f, 86f);
		Assert.Equal(TimeSpan.FromSeconds(1.5), CombatOffsetRaisePolicy.OffsetRegionSearchLimit);

		// Narrow 1-cell-wide corridor (only y == 5 is walkable), with door.Pos 1 cell off into the wall (y == 4).
		List<DeepDungeon.Fsd.Dalamud.Coord.NavBitmap.DoorAnchor> narrowDoors = new()
		{
			new DeepDungeon.Fsd.Dalamud.Coord.NavBitmap.DoorAnchor(9, new Vector3(60 * pixel, 0f, 4 * pixel))
		};
		List<DeepDungeon.Fsd.Dalamud.Runtime.Floor.CombatPullAnchor> narrowAnchors =
			DeepDungeon.Fsd.Dalamud.Runtime.Floor.CombatPullAnchorSelector.Select(
				100, 11, pixel,
				(x, y) => x >= 0 && x < 100 && y == 5,
				p => ((int)MathF.Round(p.X / pixel), (int)MathF.Round(p.Z / pixel)),
				(x, y) => new Vector3(x * pixel, 0f, y * pixel),
				Array.Empty<(int Room, Vector3 Pos)>(),
				narrowDoors,
				player,
				target);
		Assert.NotEmpty(narrowAnchors);
		Assert.Equal("open-door", narrowAnchors[0].Kind);
		Assert.Equal(5 * pixel, narrowAnchors[0].Position.Z, 3);
	}

	[Fact]
	public void Pull_state_scales_anchor_timeout_for_far_open_doors_without_changing_normal_8s_cap()
	{
		DateTime t0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
		var state = new DeepDungeon.Fsd.Dalamud.Runtime.Floor.CombatPullRecoveryState();
		Assert.True(state.TryBeginPull(
			1uL,
			Vector3.Zero,
			new[] { new DeepDungeon.Fsd.Dalamud.Runtime.Floor.CombatPullAnchor(new Vector3(60f, 0f, 0f), 60f, 55f, "open-door", -1, 13) },
			t0));
		Assert.Equal(TimeSpan.FromSeconds(12.0), state.EffectiveAnchorTimeout());
		// At 9s (beyond 8s base, still within 12s scaled timeout) it keeps moving instead of aborting early.
		Assert.Equal(DeepDungeon.Fsd.Dalamud.Runtime.Floor.CombatPullTickAction.ContinueMoving, state.Tick(Vector3.Zero, () => false, t0.AddSeconds(9.0)));
		// At 12s it still bounds and exhausts cleanly.
		Assert.Equal(DeepDungeon.Fsd.Dalamud.Runtime.Floor.CombatPullTickAction.Exhausted, state.Tick(Vector3.Zero, () => false, t0.AddSeconds(12.1)));

		state.ClearAll();
		Assert.True(state.TryBeginPull(
			2uL,
			Vector3.Zero,
			new[] { new DeepDungeon.Fsd.Dalamud.Runtime.Floor.CombatPullAnchor(new Vector3(90f, 0f, 0f), 90f, 85f, "open-door", -1, 13) },
			t0));
		Assert.Equal(TimeSpan.FromSeconds(16.0), state.EffectiveAnchorTimeout());

		state.ClearAll();
		Assert.True(state.TryBeginPull(
			3uL,
			Vector3.Zero,
			new[] { new DeepDungeon.Fsd.Dalamud.Runtime.Floor.CombatPullAnchor(new Vector3(15f, 0f, 0f), 15f, 10f, "open-door", -1, 13) },
			t0));
		Assert.Equal(TimeSpan.FromSeconds(8.0), state.EffectiveAnchorTimeout());

		// Dwell extension works up to maxTotalDwell and stops cleanly at the cap.
		Assert.Equal(DeepDungeon.Fsd.Dalamud.Runtime.Floor.CombatPullNavigationAction.Arrived, state.ObserveAnchorNavigation(DeepDungeon.Fsd.Dalamud.Runtime.Floor.CombatPullNavigationResult.Arrived, t0.AddSeconds(1.0)));
		Assert.True(state.TryExtendAnchorDwell(t0.AddSeconds(2.4), TimeSpan.FromSeconds(1.0), TimeSpan.FromSeconds(4.5)));
		Assert.Equal(t0.AddSeconds(3.4), state.AnchorDwellUntilUtc);
		Assert.True(state.TryExtendAnchorDwell(t0.AddSeconds(5.0), TimeSpan.FromSeconds(1.0), TimeSpan.FromSeconds(4.5)));
		Assert.Equal(t0.AddSeconds(5.5), state.AnchorDwellUntilUtc);
		Assert.False(state.TryExtendAnchorDwell(t0.AddSeconds(5.5), TimeSpan.FromSeconds(1.0), TimeSpan.FromSeconds(4.5)));
	}

	[Fact]
	public void Corridor_midpoints_target_middle_of_connecting_corridor_and_outrank_outer_door_rims()
	{
		Vector3?[] centers = new Vector3?[25];
		centers[3] = new Vector3(364f, 0f, -428f);
		centers[8] = new Vector3(364f, 0f, -364f);
		centers[9] = new Vector3(428f, 0f, -364f);
		ushort[] flags = new ushort[25];
		const ushort connN = (ushort)FFXIVClientStructs.FFXIV.Client.Game.InstanceContent.InstanceContentDeepDungeon.RoomFlags.ConnectionN;
		const ushort connS = (ushort)FFXIVClientStructs.FFXIV.Client.Game.InstanceContent.InstanceContentDeepDungeon.RoomFlags.ConnectionS;
		const ushort connW = (ushort)FFXIVClientStructs.FFXIV.Client.Game.InstanceContent.InstanceContentDeepDungeon.RoomFlags.ConnectionW;
		const ushort connE = (ushort)FFXIVClientStructs.FFXIV.Client.Game.InstanceContent.InstanceContentDeepDungeon.RoomFlags.ConnectionE;
		flags[3] = connS;
		flags[8] = (ushort)(connN | connE);
		flags[9] = connW;
		DeepDungeon.Fsd.Dalamud.Map.FloorMap.Door[] doors =
		{
			new(8, connE, Matrix4x4.CreateTranslation(383f, 0f, -364f)),
			new(9, connW, Matrix4x4.CreateTranslation(409f, 0f, -364f)),
			new(8, connN, Matrix4x4.CreateTranslation(364f, 0f, -383f)),
		};
		List<DeepDungeon.Fsd.Dalamud.Coord.NavBitmap.DoorAnchor> mids =
			DeepDungeon.Fsd.Dalamud.Coord.NavBitmap.CollectOpenCorridorMidpoints(doors, centers, flags);
		Assert.Equal(2, mids.Count);
		Assert.Contains(mids, m => MathF.Abs(m.Pos.X - 364f) < 0.01f && MathF.Abs(m.Pos.Z - (-396f)) < 0.01f);
		Assert.Contains(mids, m => MathF.Abs(m.Pos.X - 396f) < 0.01f && MathF.Abs(m.Pos.Z - (-364f)) < 0.01f);

		// Anchor selector prefers the corridor midpoint (cell 80 = 20m) over the outer door mouth (cell 40 = 10m).
		const float pixel = 0.25f;
		List<DeepDungeon.Fsd.Dalamud.Runtime.Floor.CombatPullAnchor> selected =
			DeepDungeon.Fsd.Dalamud.Runtime.Floor.CombatPullAnchorSelector.Select(
				120, 11, pixel,
				(x, y) => x >= 0 && x < 120 && y >= 0 && y < 11,
				p => ((int)MathF.Round(p.X / pixel), (int)MathF.Round(p.Z / pixel)),
				(x, y) => new Vector3(x * pixel, 0f, y * pixel),
				Array.Empty<(int Room, Vector3 Pos)>(),
				new[] { new DeepDungeon.Fsd.Dalamud.Coord.NavBitmap.DoorAnchor(8, new Vector3(40 * pixel, 0f, 5 * pixel)) },
				new Vector3(10 * pixel, 0f, 5 * pixel),
				new Vector3(18 * pixel, 0f, 5 * pixel),
				null,
				new[] { new DeepDungeon.Fsd.Dalamud.Coord.NavBitmap.DoorAnchor(8, new Vector3(80 * pixel, 0f, 5 * pixel)) });
		Assert.NotEmpty(selected);
		Assert.Equal("open-door", selected[0].Kind);
		Assert.Equal(80 * pixel, selected[0].Position.X, 3);
	}

	[Fact]
	public void Internal_suspend_guard_preserves_combat_raise_lease_while_external_suspend_releases_it()
	{
		int releaseCount = 0;
		Action<string, float> acquire = (_, _) => { };
		Action<string> release = _ => releaseCount++;
		FixedPartyOffsetBridge.Register(acquire, release);
		try
		{
			var controller = new DeepDungeon.Fsd.Dalamud.Runtime.Floor.CombatPositionRecoveryController(
				null!, null!, null, null!, _ => { }, (_, _) => { });
			FixedPartyOffsetBridge.AcquireOnce(FixedPartyOffsetBridge.CombatRaiseLease, -3.2f);
			var leaseField = typeof(DeepDungeon.Fsd.Dalamud.Runtime.Floor.CombatPositionRecoveryController)
				.GetField("_combatRaiseLease", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
			var suppressField = typeof(DeepDungeon.Fsd.Dalamud.Runtime.Floor.CombatPositionRecoveryController)
				.GetField("_suppressLeaseReleaseOnSuspend", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
			leaseField.SetValue(controller, true);
			suppressField.SetValue(controller, true);

			controller.Suspend();
			Assert.True((bool)leaseField.GetValue(controller)!);
			Assert.Equal(0, releaseCount);

			suppressField.SetValue(controller, false);
			controller.Suspend();
			Assert.False((bool)leaseField.GetValue(controller)!);
			Assert.Equal(1, releaseCount);
		}
		finally
		{
			FixedPartyOffsetBridge.ForceRelease(FixedPartyOffsetBridge.CombatRaiseLease);
			FixedPartyOffsetBridge.Unregister(acquire, release);
		}
	}

	[Fact]
	public void Fallback_kill_return_guard_blocks_instant_bounce_and_detects_dot_masked_unanswered_actions()
	{
		Assert.False(CombatOffsetRaisePolicy.CanReturnFromFallbackKill(TimeSpan.FromMilliseconds(20), 0f, 0f, enteredFromStall: false));
		Assert.False(CombatOffsetRaisePolicy.CanReturnFromFallbackKill(TimeSpan.FromSeconds(5), 0.5f, 1.0f, enteredFromStall: true));
		Assert.True(CombatOffsetRaisePolicy.CanReturnFromFallbackKill(TimeSpan.FromSeconds(5), 3.2f, 0f, enteredFromStall: true));
		Assert.True(CombatOffsetRaisePolicy.CanReturnFromFallbackKill(TimeSpan.FromSeconds(5), 0f, 3.1f, enteredFromStall: true));
		Assert.True(CombatOffsetRaisePolicy.CanReturnFromFallbackKill(TimeSpan.FromSeconds(3.5), 0f, 0f, enteredFromStall: false));

		using var evidence = new DeepDungeon.Fsd.Dalamud.Encounter.CombatActionEvidence(null);
		DateTime t0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
		evidence.Observe(new DeepDungeon.Fsd.Dalamud.Encounter.CombatActionEvidence.ActionCall(
			t0.AddSeconds(0.5), false, FFXIVClientStructs.FFXIV.Client.Game.ActionType.Action, 123u, 200uL, 200uL, null, false, true, null, null, null));
		Assert.False(evidence.HasUnansweredTargetedActionsSince(200uL, t0, minCalls: 2));

		evidence.Observe(new DeepDungeon.Fsd.Dalamud.Encounter.CombatActionEvidence.ActionCall(
			t0.AddSeconds(1.5), false, FFXIVClientStructs.FFXIV.Client.Game.ActionType.Action, 123u, 200uL, 200uL, null, false, true, null, null, null));
		Assert.True(evidence.HasUnansweredTargetedActionsSince(200uL, t0, minCalls: 2));

		evidence.Observe(new DeepDungeon.Fsd.Dalamud.Encounter.CombatActionEvidence.EffectReceipt(
			t0.AddSeconds(2.0), 1u, 1, 123u, 200uL, 1u, 1u, Array.Empty<MasterPlayer.MechanicRuntime.MechanicActionEffectTarget>()));
		Assert.False(evidence.HasUnansweredTargetedActionsSince(200uL, t0, minCalls: 2));
	}
}
