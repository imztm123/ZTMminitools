#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.Numerics;
using System.Reflection;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Dalamud.Coord;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;
using DeepDungeon.Fsd.Runtime;
using MasterPlayer.MechanicRuntime;
using Xunit;

namespace FsdInteractionChecks;

[Collection("FixedPartyOffsetBridge")]
public sealed partial class FlexibleDynamicOffsetTests
{
	[Fact]
	public void Flexible_dynamic_offset_defaults_off_and_settings_validate_cleanly()
	{
		FsdSettings settings = new FsdSettings();
		Assert.False(settings.FlexibleDynamicOffsetEnabled);
		FsdSettingsValidator.ValidateOrThrow(settings);

		settings.FlexibleDynamicOffsetEnabled = true;
		FsdSettingsValidator.ValidateOrThrow(settings);
	}

	[Fact]
	public void Combat_and_chest_policies_lock_offset_when_disabled_and_enforce_priority_and_safety_when_enabled()
	{
		// Disabled -> never raises in combat or chest.
		Assert.False(FlexibleDynamicOffsetPolicy.AllowsCombatDynamicOffset(false));
		Assert.False(FlexibleDynamicOffsetPolicy.AllowsUnaggroedCombatRaise(false, hasOtherUntriedHostileOnFloor: false));
		Assert.False(FlexibleDynamicOffsetPolicy.AllowsChestDynamicOffset(false, anyHostileNearby: false));

		// Enabled -> combat unaggroed raise waits until no other untried hostile remains on floor.
		Assert.True(FlexibleDynamicOffsetPolicy.AllowsCombatDynamicOffset(true));
		Assert.False(FlexibleDynamicOffsetPolicy.AllowsUnaggroedCombatRaise(true, hasOtherUntriedHostileOnFloor: true));
		Assert.True(FlexibleDynamicOffsetPolicy.AllowsUnaggroedCombatRaise(true, hasOtherUntriedHostileOnFloor: false));

		// Enabled -> chest raise requires zero hostiles nearby.
		Assert.False(FlexibleDynamicOffsetPolicy.AllowsChestDynamicOffset(true, anyHostileNearby: true));
		Assert.True(FlexibleDynamicOffsetPolicy.AllowsChestDynamicOffset(true, anyHostileNearby: false));

		// Safety radius checks BOTH player and chest positions.
		Vector3 player = new Vector3(0f, 0f, 0f);
		Vector3 chest = new Vector3(10f, 0f, 0f);
		Assert.True(FlexibleDynamicOffsetPolicy.IsAnyHostileWithinSafetyRadius(player, chest, new[] { new Vector3(-12f, 0f, 0f) }));
		Assert.True(FlexibleDynamicOffsetPolicy.IsAnyHostileWithinSafetyRadius(player, chest, new[] { new Vector3(24f, 0f, 0f) }));
		Assert.False(FlexibleDynamicOffsetPolicy.IsAnyHostileWithinSafetyRadius(player, chest, new[] { new Vector3(40f, 0f, 0f), new Vector3(-25f, 0f, 20f) }));

		// Room-aware check: mob behind wall in another room at 12m does NOT block; same-room mob at 14m or any mob <=9.5m DOES block.
		Assert.False(FlexibleDynamicOffsetPolicy.IsAnyHostileThreateningChest(
			player, playerRoomIndex: 3, chest, chestRoomIndex: 3,
			new[] { new HostilePresence(new Vector3(-12f, 0f, 0f), RoomIndex: 4) }));
		Assert.True(FlexibleDynamicOffsetPolicy.IsAnyHostileThreateningChest(
			player, playerRoomIndex: 3, chest, chestRoomIndex: 3,
			new[] { new HostilePresence(new Vector3(-14f, 0f, 0f), RoomIndex: 3) }));
		Assert.True(FlexibleDynamicOffsetPolicy.IsAnyHostileThreateningChest(
			player, playerRoomIndex: 3, chest, chestRoomIndex: 3,
			new[] { new HostilePresence(new Vector3(18f, 0f, 0f), RoomIndex: 4) })); // 8m from chest (x=10)
	}

	[Fact]
	public void Hoard_mode_gold_chest_raises_when_flexible_gate_allows_and_defers_for_hoard_stepping_during_combat()
	{
		DateTime t0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
		Vector3 chest = new Vector3(0f, 0f, 0f);
		FakeBoundary boundary = new FakeBoundary
		{
			Obs = new ChestPositionObservation(
				Available: true, WaitingForReply: false, InRange: false, SightBlocked: true,
				GameObjectId: 200uL, Position: chest, Range: new NavigationRange(2f),
				NormalSight: CombatSight.Clear, OffsetSight: CombatSight.Blocked, HasYOffset: true)
		};

		// Gold chest in Hoard mode with flexible gate ON + room clear must NOT be blocked by "not-banded".
		OpenChestOp hoardGoldOp = new OpenChestOp(
			new ChestInteractionTarget(chest, FloorChestKind.Gold),
			hoardMode: () => true,
			allowChestOffsetRaise: (_, _) => true);
		Assert.Equal(OpStatus.Running, hoardGoldOp.Tick(MakeFacts(new Vector3(10.5f, 0f, 0f)), boundary, t0, MakeAuth()));
		Assert.Equal(1, boundary.BeginTempZeroCalls);

		// In Hoard mode while in combat, ConfirmedChest defers to walkable Hoard/HoardIndicator/Candidate spots.
		Assert.True(ObjectiveSiteDriver.ShouldDeferChestForHoardDuringCombat(hoardMode: true, inCombat: true, commitProtected: false, ObjectiveSiteKind.ConfirmedChest));
		Assert.False(ObjectiveSiteDriver.ShouldDeferChestForHoardDuringCombat(hoardMode: true, inCombat: false, commitProtected: false, ObjectiveSiteKind.ConfirmedChest));
		Assert.False(ObjectiveSiteDriver.ShouldDeferChestForHoardDuringCombat(hoardMode: true, inCombat: true, commitProtected: true, ObjectiveSiteKind.ConfirmedChest));
		Assert.False(ObjectiveSiteDriver.ShouldDeferChestForHoardDuringCombat(hoardMode: false, inCombat: true, commitProtected: false, ObjectiveSiteKind.ConfirmedChest));
		Assert.True(ObjectiveSiteDriver.IsCombatWalkableHoardSite(ObjectiveSiteKind.Hoard));
		Assert.True(ObjectiveSiteDriver.IsCombatWalkableHoardSite(ObjectiveSiteKind.HoardIndicator));
		Assert.True(ObjectiveSiteDriver.IsCombatWalkableHoardSite(ObjectiveSiteKind.Candidate));
		Assert.False(ObjectiveSiteDriver.IsCombatWalkableHoardSite(ObjectiveSiteKind.ConfirmedChest));
	}

	[Fact]
	public void Disabling_flexible_dynamic_offset_immediately_releases_combat_and_chest_raise_leases()
	{
		List<string> released = new List<string>();
		Action<string, float> acquire = (_, _) => { };
		Action<string> release = lease => released.Add(lease);
		FixedPartyOffsetBridge.Register(acquire, release);
		try
		{
			FixedPartyOffsetBridge.AcquireOnce(FixedPartyOffsetBridge.CombatRaiseLease, -3.2f);
			FixedPartyOffsetBridge.AcquireOnce(FixedPartyOffsetBridge.ChestRaiseLease, -2.0f);
			Assert.True(FixedPartyOffsetBridge.IsActive(FixedPartyOffsetBridge.CombatRaiseLease));
			Assert.True(FixedPartyOffsetBridge.IsActive(FixedPartyOffsetBridge.ChestRaiseLease));

			FlexibleOffsetHotkeyBridge.NotifyFlexibleOffsetStateChanged(enabled: false);
			Assert.False(FixedPartyOffsetBridge.IsActive(FixedPartyOffsetBridge.CombatRaiseLease));
			Assert.False(FixedPartyOffsetBridge.IsActive(FixedPartyOffsetBridge.ChestRaiseLease));
			Assert.Contains(FixedPartyOffsetBridge.CombatRaiseLease, released);
			Assert.Contains(FixedPartyOffsetBridge.ChestRaiseLease, released);
		}
		finally
		{
			FixedPartyOffsetBridge.Unregister(acquire, release);
		}
	}

	[Fact]
	public void OpenChestOp_respects_flexible_offset_gate_and_cancels_active_raise_when_hostile_approaches()
	{
		DateTime t0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
		Vector3 chest = new Vector3(0f, 0f, 0f);
		bool allowRaise = false;
		FakeBoundary boundary = new FakeBoundary
		{
			Obs = new ChestPositionObservation(
				Available: true, WaitingForReply: false, InRange: false, SightBlocked: true,
				GameObjectId: 100uL, Position: chest, Range: new NavigationRange(2f),
				NormalSight: CombatSight.Clear, OffsetSight: CombatSight.Blocked, HasYOffset: true)
		};

		// Gate closed -> never starts temporary offset raise, even when walking closer via fallback.
		OpenChestOp blockedOp = new OpenChestOp(
			new ChestInteractionTarget(chest, FloorChestKind.Gold),
			hoardMode: () => false,
			allowChestOffsetRaise: (_, _) => allowRaise);
		Assert.Equal(OpStatus.Running, blockedOp.Tick(MakeFacts(new Vector3(10.5f, 0f, 0f)), boundary, t0, MakeAuth()));
		Assert.Equal(0, boundary.BeginTempZeroCalls);
		Assert.True(blockedOp.OnNavUnreachable(CreateExhaustion(chest), t0.AddSeconds(0.1), boundary, false, false));
		Assert.Equal(0, boundary.BeginTempZeroCalls);

		// Gate open -> acquires temporary raise, then gate closes (hostile enters 16m or hotkey toggled off) -> immediately ends raise.
		allowRaise = true;
		OpenChestOp dynamicOp = new OpenChestOp(
			new ChestInteractionTarget(chest, FloorChestKind.Gold),
			hoardMode: () => false,
			allowChestOffsetRaise: (_, _) => allowRaise);
		Assert.Equal(OpStatus.Running, dynamicOp.Tick(MakeFacts(new Vector3(10.5f, 0f, 0f)), boundary, t0, MakeAuth()));
		Assert.Equal(1, boundary.BeginTempZeroCalls);
		Assert.Equal(0, boundary.EndTempZeroCalls);

		allowRaise = false;
		Assert.Equal(OpStatus.Running, dynamicOp.Tick(MakeFacts(new Vector3(8.0f, 0f, 0f)), boundary, t0.AddSeconds(0.2), MakeAuth()));
		Assert.Equal(1, boundary.EndTempZeroCalls);
	}

	[Fact]
	public void Banded_chest_blocked_by_nearby_hostile_clears_mob_first_then_raises_and_skips_when_no_attackable_mob()
	{
		DateTime t0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
		Vector3 chest = new Vector3(0f, 0f, 0f);
		ChestOffsetRaiseGateResult gate = ChestOffsetRaiseGateResult.BlockedByHostile;
		FakeBoundary boundary = new FakeBoundary
		{
			Obs = new ChestPositionObservation(
				Available: true, WaitingForReply: false, InRange: true, SightBlocked: true,
				GameObjectId: 300uL, Position: chest, Range: new NavigationRange(2f),
				NormalSight: CombatSight.Clear, OffsetSight: CombatSight.Blocked, HasYOffset: true),
			NearbyChase = new EnemyChaseTarget(9001uL, new Vector3(4.3f, 0f, 0f))
		};

		// 1) Mob 4.3m away blocks chest raise -> OpenChestOp emits AttackTargetVerb instead of raising or exhausting.
		OpenChestOp op = new OpenChestOp(
			new ChestInteractionTarget(chest, FloorChestKind.Banded),
			hoardMode: () => true,
			evaluateChestOffsetRaise: (_, _) => gate);
		Assert.Equal(OpStatus.Running, op.Tick(MakeFacts(new Vector3(5.0f, 0f, 0f)), boundary, t0, MakeAuth()));
		Assert.True(op.OnNavUnreachable(CreateExhaustion(chest), t0.AddSeconds(0.1), boundary, false, false));
		Assert.Equal(0, boundary.BeginTempZeroCalls);
		// Arrive at 0.2m -> PostFallbackVerify -> BlockedByHostile -> issues AttackTargetVerb on mob 9001!
		Assert.Equal(OpStatus.Running, op.Tick(MakeFacts(new Vector3(0.2f, 0f, 0f)), boundary, t0.AddSeconds(0.2), MakeAuth()));
		Assert.Equal(OpStatus.Running, op.Tick(MakeFacts(new Vector3(0.2f, 0f, 0f)), boundary, t0.AddSeconds(0.3), MakeAuth()));
		Assert.Null(op.Failure);
		Assert.Equal(0, boundary.BeginTempZeroCalls);
		AttackTargetVerb attackVerb = Assert.IsType<AttackTargetVerb>(op.Claim.Verb);
		Assert.Equal(9001uL, attackVerb.TargetId);
		Assert.True(attackVerb.AllowUnaggroedRaise);

		// Mob dies -> gate becomes Allowed -> next tick safely raises to open the hoard chest!
		gate = ChestOffsetRaiseGateResult.Allowed;
		boundary.NearbyChase = null;
		Assert.Equal(OpStatus.Running, op.Tick(MakeFacts(new Vector3(0.2f, 0f, 0f)), boundary, t0.AddSeconds(1.0), MakeAuth()));
		Assert.Equal(1, boundary.BeginTempZeroCalls);

		// 2) Already standing in interact range (0.75m, zero displacement) when fallback times out under BlockedByHostile ->
		// enters PostFallbackVerify and clears the blocking mob instead of failing fallback-timeout.
		gate = ChestOffsetRaiseGateResult.BlockedByHostile;
		boundary.NearbyChase = new EnemyChaseTarget(9002uL, new Vector3(4.0f, 0f, 0f));
		boundary.BeginTempZeroCalls = 0;
		OpenChestOp stationaryOp = new OpenChestOp(
			new ChestInteractionTarget(chest, FloorChestKind.Banded),
			hoardMode: () => true,
			evaluateChestOffsetRaise: (_, _) => gate);
		Assert.Equal(OpStatus.Running, stationaryOp.Tick(MakeFacts(new Vector3(0.75f, 0f, 0f)), boundary, t0, MakeAuth()));
		Assert.True(stationaryOp.OnNavUnreachable(CreateExhaustion(chest), t0.AddSeconds(0.1), boundary, false, false));
		Assert.Equal(OpStatus.Running, stationaryOp.Tick(MakeFacts(new Vector3(0.75f, 0f, 0f)), boundary, t0.AddSeconds(3.2), MakeAuth()));
		Assert.Null(stationaryOp.Failure);
		Assert.Equal(OpStatus.Running, stationaryOp.Tick(MakeFacts(new Vector3(0.75f, 0f, 0f)), boundary, t0.AddSeconds(3.3), MakeAuth()));
		AttackTargetVerb stationaryAttack = Assert.IsType<AttackTargetVerb>(stationaryOp.Claim.Verb);
		Assert.Equal(9002uL, stationaryAttack.TargetId);
		Assert.True(stationaryAttack.AllowUnaggroedRaise);

		// 3) Only excluded elite nearby (ChaseTarget returns null) -> fails cleanly without pulling or raising.
		gate = ChestOffsetRaiseGateResult.BlockedByHostile;
		boundary.NearbyChase = null;
		boundary.BeginTempZeroCalls = 0;
		OpenChestOp eliteBlockedOp = new OpenChestOp(
			new ChestInteractionTarget(chest, FloorChestKind.Banded),
			hoardMode: () => true,
			evaluateChestOffsetRaise: (_, _) => gate);
		Assert.Equal(OpStatus.Running, eliteBlockedOp.Tick(MakeFacts(new Vector3(5.0f, 0f, 0f)), boundary, t0, MakeAuth()));
		Assert.True(eliteBlockedOp.OnNavUnreachable(CreateExhaustion(chest), t0.AddSeconds(0.1), boundary, false, false));
		Assert.Equal(OpStatus.Running, eliteBlockedOp.Tick(MakeFacts(new Vector3(0.2f, 0f, 0f)), boundary, t0.AddSeconds(0.2), MakeAuth()));
		Assert.Equal(OpStatus.Failed, eliteBlockedOp.Tick(MakeFacts(new Vector3(0.2f, 0f, 0f)), boundary, t0.AddSeconds(0.3), MakeAuth()));
		Assert.Equal(0, boundary.BeginTempZeroCalls);
	}

	private static readonly DateTime Start = new(2026, 12, 26, 11, 22, 38, DateTimeKind.Utc);

	private static (OpenChestOp Op, FakeBoundary Boundary) ClearingChest(HoardChestRetryEntry? retry = null)
	{
		var boundary = new FakeBoundary
		{
			Obs = new ChestPositionObservation(true, false, true, true, 1073773907, Vector3.Zero,
				new NavigationRange(2f), CombatSight.Clear, CombatSight.Blocked, true),
			NearbyChase = new EnemyChaseTarget(9001, new Vector3(4, 0, 0))
		};
		var op = new OpenChestOp(new ChestInteractionTarget(Vector3.Zero, FloorChestKind.Banded),
			hoardChest: retry, hoardMode: () => true, evaluateChestOffsetRaise: (_, _) => boundary.NearbyChase.HasValue
				? ChestOffsetRaiseGateResult.BlockedByHostile : ChestOffsetRaiseGateResult.Allowed);
		StartClear(op, boundary, Start);
		return (op, boundary);
	}

	private static void StartClear(OpenChestOp op, FakeBoundary boundary, DateTime now)
	{
		boundary.Obs = boundary.Obs with { InRange = true, NormalSight = CombatSight.Clear };
		boundary.NearbyChase = new EnemyChaseTarget(9001, new Vector3(4, 0, 0));
		Assert.Equal(OpStatus.Running, op.Tick(MakeFacts(new Vector3(5, 0, 0)), boundary, now, MakeAuth()));
		Assert.True(op.OnNavUnreachable(CreateExhaustion(Vector3.Zero), now.AddSeconds(.1), boundary, false, false));
		var near = MakeFacts(new Vector3(.25f, 0, 0));
		Assert.Equal(OpStatus.Running, op.Tick(near, boundary, now.AddSeconds(.2), MakeAuth()));
		Assert.Equal(OpStatus.Running, op.Tick(near, boundary, now.AddSeconds(.3), MakeAuth()));
		Assert.IsType<AttackTargetVerb>(op.Claim.Verb);
	}

	[Theory]
	[InlineData(true)]
	[InlineData(false)]
	public void Floor21_pulled_49m_away_reapproaches_after_combat_even_without_live_observation(bool visible)
	{
		var (op, boundary) = ClearingChest();
		var far = MakeFacts(new Vector3(49.4f, 0, 0));
		boundary.NearbyChase = null;
		boundary.Obs = boundary.Obs with { Available = visible, InRange = false, NormalSight = CombatSight.Blocked };
		Assert.Equal(OpStatus.Running, op.Tick(far with { InCombat = true }, boundary, Start.AddSeconds(1), MakeAuth()));
		Assert.Null(op.Claim.Verb);
		Assert.Equal(OpStatus.Running, op.Tick(far, boundary, Start.AddSeconds(90), MakeAuth()));
		if (visible) Assert.Equal(1073773907UL, Assert.IsType<ChestTargetVerb>(op.Claim.Verb).TargetId);
		else Assert.IsType<GoToVerb>(op.Claim.Verb);
		Assert.Equal(0, boundary.BeginTempZeroCalls);
		Assert.False(op.ProtectsCommit);
		boundary.Obs = boundary.Obs with { Available = true, InRange = true, NormalSight = CombatSight.Clear,
			OffsetSight = CombatSight.Clear, SightBlocked = false };
		var near = MakeFacts(new Vector3(.25f, 0, 0));
		op.Tick(near, boundary, Start.AddSeconds(97), MakeAuth());
		op.OnNavArrived();
		op.Tick(near, boundary, Start.AddSeconds(97.1), MakeAuth());
		Assert.Equal(OpenChestActivityPhase.WaitingResult, op.GetActivityProjection().Phase);
	}

	[Fact]
	public void Approaching_blocker_before_combat_does_not_consume_a_return()
	{
		var (op, boundary) = ClearingChest();
		boundary.Obs = boundary.Obs with { InRange = false, NormalSight = CombatSight.Blocked };
		var far = MakeFacts(new Vector3(6, 0, 0));
		Assert.Equal(OpStatus.Running, op.Tick(far, boundary, Start.AddSeconds(2), MakeAuth()));
		Assert.IsType<AttackTargetVerb>(op.Claim.Verb);
		op.Tick(far with { InCombat = true }, boundary, Start.AddSeconds(3), MakeAuth());
		Assert.Equal(OpStatus.Running, op.Tick(far, boundary, Start.AddSeconds(60), MakeAuth()));
		Assert.IsType<ChestTargetVerb>(op.Claim.Verb);
	}

	[Fact]
	public void Clear_gate_without_clear_sight_cannot_restart_verification_forever()
	{
		var (op, boundary) = ClearingChest();
		boundary.NearbyChase = null;
		boundary.Obs = boundary.Obs with { NormalSight = CombatSight.Blocked };
		var near = MakeFacts(new Vector3(.25f, 0, 0));
		Assert.Equal(OpStatus.Running, op.Tick(near, boundary, Start.AddSeconds(1), MakeAuth()));
		Assert.Equal(OpStatus.Failed, op.Tick(near, boundary, Start.AddSeconds(2), MakeAuth()));
		Assert.Equal(FailureKind.Unreachable, op.Failure);
		Assert.Equal(0, boundary.BeginTempZeroCalls);
	}

	[Fact]
	public void Repeated_displacement_exhausts_chest_without_fake_completion()
	{
		var entry = new HoardChestRetryEntry(21, Vector3.Zero, 1073773907);
		var (op, boundary) = ClearingChest(entry);
		for (int pass = 0; pass < 3; pass++)
		{
			var now = Start.AddSeconds(pass * 3);
			if (pass > 0) StartClear(op, boundary, now);
			boundary.NearbyChase = null;
			boundary.Obs = boundary.Obs with { InRange = false, NormalSight = CombatSight.Blocked };
			var status = op.Tick(MakeFacts(new Vector3(49.4f, 0, 0)), boundary, now.AddSeconds(1), MakeAuth());
			Assert.Equal(pass < 2 ? OpStatus.Running : OpStatus.Failed, status);
		}
		Assert.Equal(HoardChestLifecycleState.ExhaustedUnconfirmed, entry.State);
		Assert.Null(op.Claim.Verb);
		Assert.False(op.ProtectsCommit);
	}

	[Fact]
	public void No_progress_guard_ignores_combat_and_masked_time_but_not_jitter_or_missing_authority()
	{
		var op = new OpenChestOp(new ChestInteractionTarget(Vector3.Zero, FloorChestKind.Gold));
		var boundary = new FakeBoundary { Obs = new ChestPositionObservation(true, false, false, true, 3, Vector3.Zero) };
		var far = MakeFacts(new Vector3(25, 0, 0));
		op.Tick(far, boundary, Start, OpAuthority.None);
		op.Tick(far with { InCombat = true }, boundary, Start.AddSeconds(1), MakeAuth());
		op.Tick(far, boundary, Start.AddSeconds(61), new OpAuthority(false, 0, .1f));
		Assert.Equal(OpStatus.Running, op.Tick(far, boundary, Start.AddSeconds(120), OpAuthority.None));
		var closer = MakeFacts(new Vector3(15, 0, 0));
		Assert.Equal(OpStatus.Running, op.Tick(closer, boundary, Start.AddSeconds(150), OpAuthority.None));
		Assert.Equal(OpStatus.Running, op.Tick(MakeFacts(new Vector3(14.95f, 0, 0)), boundary, Start.AddSeconds(184), OpAuthority.None));
		Assert.Equal(OpStatus.Failed, op.Tick(closer, boundary, Start.AddSeconds(185), OpAuthority.None));
		Assert.Equal(FailureKind.Unreachable, op.Failure);
		Assert.Null(op.Claim.Verb);
	}


	[Fact]
	public void Mimic_guard_uses_horizontal_distance_to_player_and_destination()
	{
		Vector3 player = new(0, -7, 0), destination = new(40, -7, 0);
		Assert.True(FlexibleDynamicOffsetPolicy.MimicThreatens(player, destination, new(-25, 0, 0)));
		Assert.True(FlexibleDynamicOffsetPolicy.MimicThreatens(player, destination, new(50, 0, 0)));
		Assert.False(FlexibleDynamicOffsetPolicy.MimicThreatens(player, destination, new(0, 0, 27)));
	}

	[Fact]
	public void Excluded_only_chest_is_retired_without_a_pull_raise_or_false_completion()
	{
		var entry = new HoardChestRetryTracker(1).GetOrCreate(Vector3.Zero);
		var op = new OpenChestOp(new ChestInteractionTarget(Vector3.Zero, FloorChestKind.Banded), hoardChest: entry,
			evaluateChestOffsetRaise: (_, _) => ChestOffsetRaiseGateResult.OnlyExcludedHostiles);
		var boundary = new FakeBoundary { NearbyChase = new EnemyChaseTarget(99, Vector3.One) };
		Assert.Equal(OpStatus.Failed, op.Tick(MakeFacts(Vector3.Zero), boundary, Start, MakeAuth()));
		Assert.True(entry.IsExhausted);
		Assert.Equal("chest-only-excluded-hostiles", entry.LastFailureReason);
		Assert.Equal(0, boundary.BeginTempZeroCalls);
		Assert.Null(op.Claim.Verb);
	}

	private static FloorFacts MakeFacts(Vector3 pos)
	{
		DateTime t0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
		return new FloorFacts(21, 1, new Observation<int>(1, t0, 1L), pos, ActorPose.Ordinary(pos, false, false), InCombat: false, PlayerDead: false, PassageOpen: false, Evidence: null);
	}

	private static OpAuthority MakeAuth()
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

	[Theory]
    [InlineData(0.23574407f)]
    [InlineData(0.6015021f)]
    [InlineData(0.09981598f)]
    [InlineData(0.1677513f)]
    public void Orthos27_open_passage_hoard_clears_only_the_blocker_then_rechecks_and_opens(float distance)
    {
        var chest = new Vector3(-230.73209f,0.01f,297.2853f);
        var player = chest + Vector3.UnitX * distance;
        var facts = MakeFacts(player) with { Floor=27, PassageOpen=true,
            Evidence=new FloorObjectEvidenceSnapshot(true,1,1,Start,player,1,[],[],[],[]) };
        var gate = ChestOffsetRaiseGateResult.BlockedByHostile;
        var boundary = new FakeBoundary {
            Obs = new(true,false,true,true,1073776065,chest,new NavigationRange(2),CombatSight.Clear,CombatSight.Blocked,true),
            NearbyChase = new EnemyChaseTarget(777, chest + Vector3.UnitX),
            Blocker = new EnemyChaseTarget(9001,chest + Vector3.UnitX*4)
        };
        var op = new OpenChestOp(new ChestInteractionTarget(chest,FloorChestKind.Banded),
            hoardMode:()=>true, hoardTarget:()=>true, evaluateChestOffsetRaise:(_,_)=>gate);
        Assert.Equal(OpStatus.Running,op.Tick(facts,boundary,Start,MakeAuth()));
        Assert.True(op.OnNavUnreachable(CreateExhaustion(chest),Start.AddSeconds(.1),boundary,false,false));
        Assert.Equal(OpStatus.Running,op.Tick(facts,boundary,Start.AddSeconds(.2),MakeAuth()));
        var attack=Assert.IsType<AttackTargetVerb>(op.Claim.Verb);
        Assert.True(attack.IsHoardBlocker);
        Assert.False(attack.AllowUnaggroedRaise);
        Assert.Equal(9001UL,attack.TargetId);
        Assert.Equal(0,boundary.BeginTempZeroCalls);
        Assert.Equal(0,boundary.Interactions);
        Assert.Equal(OpStatus.Running,op.Tick(facts with {InCombat=true},boundary,Start.AddSeconds(.3),MakeAuth()));
        Assert.Equal(1,boundary.BlockerQueries);
        gate = ChestOffsetRaiseGateResult.Allowed;
        boundary.Blocker = null;
        Assert.Equal(OpStatus.Running,op.Tick(facts,boundary,Start.AddSeconds(1),MakeAuth()));
        Assert.Equal(1,boundary.BeginTempZeroCalls);
        boundary.Obs=boundary.Obs with {SightBlocked=false,OffsetSight=CombatSight.Clear};
        op.Tick(facts,boundary,Start.AddSeconds(1.1),MakeAuth());
        Assert.Equal(1,boundary.Interactions);
        op.OnRetired();
        Assert.Equal(1,boundary.EndTempZeroCalls);
    }

    [Fact]
    public void Open_passage_hoard_uses_clear_offset_stand_before_any_pull()
    {
        var facts=MakeFacts(new(.2f,0,0)) with {PassageOpen=true};
        var point = new Vector3(0,0,1);
        var boundary = new FakeBoundary {
            Obs = new(true,false,true,true,1073776065,Vector3.Zero,new NavigationRange(2),CombatSight.Clear,CombatSight.Blocked,true),
            Stand=point, Blocker=new EnemyChaseTarget(9001, Vector3.UnitX*5)
        };
        var op=new OpenChestOp(new ChestInteractionTarget(Vector3.Zero,FloorChestKind.Banded),
            hoardMode:()=>true, hoardTarget:()=>true,evaluateChestOffsetRaise:(_,_)=>ChestOffsetRaiseGateResult.BlockedByHostile);
        op.Tick(facts,boundary,Start,MakeAuth());
        Assert.True(op.OnNavUnreachable(CreateExhaustion(Vector3.Zero),Start.AddSeconds(.1),boundary,false,false));
        op.Tick(facts,boundary,Start.AddSeconds(.2),MakeAuth());
        op.Tick(facts,boundary,Start.AddSeconds(.3),MakeAuth());
        Assert.Equal(point, Assert.IsType<GoToVerb>(op.Claim.Verb).Dest);
        boundary.Obs=boundary.Obs with {SightBlocked=false,OffsetSight=CombatSight.Clear};
        op.Tick(facts with {PlayerPosition=point,Evidence=new(true,1,1,Start,point,1,[],[],[],[])},
            boundary,Start.AddSeconds(.6),MakeAuth());
        Assert.Equal(1,boundary.Interactions);
        Assert.Equal(0,boundary.BlockerQueries);
        Assert.Equal(0,boundary.BeginTempZeroCalls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Hoard_cannot_fall_back_to_generic_chase_or_follow_a_distant_blocker(bool distant)
    {
        var facts=MakeFacts(new(31,0,0)) with {PassageOpen=true};
        var boundary=new FakeBoundary {
            Obs=new(true,false,false,true,1073776065,Vector3.Zero,new NavigationRange(2),CombatSight.Clear,CombatSight.Blocked,true),
            NearbyChase=new EnemyChaseTarget(888,Vector3.UnitX),
            Blocker=distant ? new EnemyChaseTarget(111,new Vector3(18.1f,0,0)) : null
        };
        var op=new OpenChestOp(new ChestInteractionTarget(Vector3.Zero,FloorChestKind.Banded),
            hoardMode:()=>true,hoardTarget:()=>true,evaluateChestOffsetRaise:(_,_)=>ChestOffsetRaiseGateResult.BlockedByHostile);
        op.Tick(facts,boundary,Start,MakeAuth());
        Assert.True(op.OnNavUnreachable(CreateExhaustion(Vector3.Zero),Start.AddSeconds(.1),boundary,false,false));
        boundary.Obs=boundary.Obs with {InRange=true};
        var near=facts with {PlayerPosition=new(.23f,0,0)};
        Assert.Equal(OpStatus.Running,op.Tick(near,boundary,Start.AddSeconds(2),MakeAuth()));
        Assert.Equal(OpStatus.Failed,op.Tick(near,boundary,Start.AddSeconds(2.1),MakeAuth()));
        Assert.Equal(1,boundary.BlockerQueries);
        Assert.Equal(0,boundary.Interactions);
        Assert.Equal(0,boundary.BeginTempZeroCalls);
        Assert.Null(op.Claim.Verb);
    }

    private sealed class FakeBoundary : INativeBoundary
	{
        public IHoardField? HoardField { get; set; }
		public ChestPositionObservation Obs;
		public int BeginTempZeroCalls;
		public int EndTempZeroCalls;
		public EnemyChaseTarget? NearbyChase;
        public int Interactions, BlockerQueries;
        public Vector3? Stand;
        public EnemyChaseTarget? Blocker;
        public bool TryHoardStand(Vector3 player, Vector3 chest, float radius, Vector3? previous, out Vector3 stand)
        {
            stand=Stand.GetValueOrDefault();
            return Stand.HasValue && previous==null;
        }
        public EnemyChaseTarget? HoardBlocker(Vector3 player, Vector3 chest, ulong previous)
        {
            BlockerQueries++;
            return Blocker;
        }
		public SiteSearchBoundary? Search => null;
		public NavResult Execute(IClaimVerb? verb) => new NavResult(NavOutcome.Pending);
		public NavOutcome Navigate(Vector3 dest, float arrivalRadius) => NavOutcome.Pending;
		public void CancelMovement() { }
		public float? RemainingDistance(Vector3 dest, float radius) => 5f;
		public bool IsChestAccepted(ChestInteractionAttempt attempt, FloorObjectEvidenceSnapshot? evidence, out ChestLifecycleSnapshot snapshot) { snapshot = default; return false; }
		public bool IsChestTargetMissing(ChestInteractionAttempt attempt, FloorObjectEvidenceSnapshot? evidence) => false;
		public ChestPositionObservation ObserveChestPosition(ChestInteractionAttempt attempt, FloorObjectEvidenceSnapshot? evidence) => Obs;
		public bool CanStartChest(ChestInteractionAttempt attempt) => true;
		public ChestOvercapProgress ResolveChestOvercap(ChestInteractionAttempt attempt) => ChestOvercapProgress.Ready;
		public bool TryChestInteract(ChestInteractionAttempt attempt, FloorObjectEvidenceSnapshot evidence, out ChestLifecycleSnapshot snapshot, out bool retry) { Interactions++; snapshot = default; retry = false; return true; }
		public float ChestOpenTimeoutSeconds(ChestInteractionTarget waypoint) => 30f;
		public void ResetChestRegion() { }
		public bool TryFindNearbyStandPoint(Vector3 player, Vector3 target, float minDistance, float maxDistance, out Vector3 point) { point = default; return false; }
		public void BeginTemporaryZeroOffset() => BeginTempZeroCalls++;
		public void EndTemporaryZeroOffset() => EndTempZeroCalls++;
		public EnemyChaseTarget? ChaseTarget(Vector3 player, bool allowNewTargets) => NearbyChase;
	}
}
