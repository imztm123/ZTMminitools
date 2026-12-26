#nullable enable
// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-24.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;
using System.Collections.Generic;
using System.Text.Json;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using DeepDungeon.Fsd.Runtime;
using Xunit;

namespace FsdInteractionChecks;

public sealed class SpeedLevelingModeTests
{
	private static FarmingPlan SpeedPlan(uint dungeonId, int startFloor)
	{
		Assert.True(FarmingPlan.TryCreate(FarmingMode.SpeedLeveling, SaveUse.Create, startFloor, 1, infinite: false, hoard: false, gold: true, silver: true, bronze: false, out FarmingPlan? plan, out string error, dungeonId: dungeonId), error);
		return Assert.IsType<FarmingPlan>(plan);
	}

	[Theory]
	[InlineData(1u, 1)]
	[InlineData(1u, 51)]
	[InlineData(2u, 1)]
	[InlineData(2u, 21)]
	[InlineData(3u, 1)]
	[InlineData(3u, 21)]
	[InlineData(4u, 1)]
	[InlineData(4u, 21)]
	[InlineData(4u, 31)]
	[InlineData(4u, 51)]
	[InlineData(4u, 71)]
	public void Eleven_direct_entry_pairs_create_speed_plan(uint dungeonId, int startFloor)
	{
		FarmingPlan plan = SpeedPlan(dungeonId, startFloor);
		Assert.Equal(FarmingMode.SpeedLeveling, plan.Mode);
		Assert.Equal(dungeonId, plan.DungeonId);
		Assert.Equal(startFloor, plan.StartFloor);
		Assert.Equal(SaveUse.Create, plan.SaveUse);
		Assert.Equal("速刷练级", plan.DisplayName);
		Assert.Equal("速刷轮数", plan.CycleUnit);
		Assert.False(plan.ReusesSave);
		Assert.False(plan.ShowsDetailedMap);
		Assert.False(plan.StopsForTerminalReview);
		Assert.False(plan.HoldAfterClear);
		Assert.False(plan.HoldOnFailure);
		Assert.Null(plan.StopAfterFloor);
	}

	[Theory]
	[InlineData(1u, 21)]
	[InlineData(1u, 11)]
	[InlineData(2u, 51)]
	[InlineData(2u, 11)]
	[InlineData(3u, 31)]
	[InlineData(3u, 11)]
	[InlineData(4u, 41)]
	[InlineData(4u, 91)]
	[InlineData(4u, 81)]
	[InlineData(9u, 1)]
	public void Invalid_speed_entry_pairs_are_rejected(uint dungeonId, int startFloor)
	{
		Assert.False(FarmingPlan.TryCreate(FarmingMode.SpeedLeveling, SaveUse.Create, startFloor, 1, infinite: false, hoard: false, gold: true, silver: true, bronze: false, out FarmingPlan? plan, out string error, dungeonId: dungeonId));
		Assert.Null(plan);
		Assert.NotEmpty(error);
	}

	[Fact]
	public void Speed_plan_rejects_prepared_save_and_invalid_targets()
	{
		Assert.False(FarmingPlan.TryCreate(FarmingMode.SpeedLeveling, SaveUse.Prepared, 21, 1, infinite: false, hoard: false, gold: true, silver: true, bronze: false, out _, out _, dungeonId: 3u));
		Assert.False(FarmingPlan.TryCreate(FarmingMode.SpeedLeveling, SaveUse.Create, 21, 1, infinite: false, hoard: true, gold: true, silver: true, bronze: false, out _, out _, dungeonId: 4u));
		Assert.False(FarmingPlan.TryCreate(FarmingMode.SpeedLeveling, SaveUse.Create, 21, 0, infinite: false, hoard: false, gold: true, silver: true, bronze: false, out _, out _, dungeonId: 4u));
	}

	[Fact]
	public void Speed_target_policy_only_locks_hoard_and_accepts_arbitrary_chest_combinations()
	{
		Assert.True(FarmingTargetPolicy.LocksHoard(FarmingMode.SpeedLeveling));
		Assert.False(FarmingTargetPolicy.LocksGold(FarmingMode.SpeedLeveling));
		Assert.False(FarmingTargetPolicy.LocksSilverBronze(FarmingMode.SpeedLeveling));
		FarmingTargets constrained = FarmingTargetPolicy.Constrain(FarmingMode.SpeedLeveling, new FarmingTargets(Hoard: true, Gold: false, Silver: true, Bronze: true));
		Assert.Equal(new FarmingTargets(Hoard: false, Gold: false, Silver: true, Bronze: true), constrained);
		Assert.True(FarmingTargetPolicy.IsValid(FarmingMode.SpeedLeveling, in constrained));
		Assert.True(FarmingTargetPolicy.IsValid(FarmingMode.SpeedLeveling, new FarmingTargets(Hoard: false, Gold: true, Silver: true, Bronze: true)));
		Assert.True(FarmingTargetPolicy.IsValid(FarmingMode.SpeedLeveling, new FarmingTargets(Hoard: false, Gold: false, Silver: false, Bronze: false)));
		Assert.False(FarmingTargetPolicy.IsValid(FarmingMode.SpeedLeveling, new FarmingTargets(Hoard: true, Gold: false, Silver: false, Bronze: false)));
	}

	[Theory]
	[InlineData(false, false, false)]
	[InlineData(false, false, true)]
	[InlineData(false, true, false)]
	[InlineData(false, true, true)]
	[InlineData(true, false, false)]
	[InlineData(true, false, true)]
	[InlineData(true, true, false)]
	[InlineData(true, true, true)]
	public void Speed_eight_chest_combinations_pass_policy_plan_and_floor_work_policy(bool gold, bool silver, bool bronze)
	{
		FarmingTargets requested = new FarmingTargets(Hoard: false, Gold: gold, Silver: silver, Bronze: bronze);
		FarmingTargets constrained = FarmingTargetPolicy.Constrain(FarmingMode.SpeedLeveling, in requested);
		Assert.Equal(requested, constrained);
		Assert.True(FarmingTargetPolicy.IsValid(FarmingMode.SpeedLeveling, in constrained));
		Assert.False(FarmingTargetPolicy.IsValid(FarmingMode.SpeedLeveling, new FarmingTargets(Hoard: true, Gold: gold, Silver: silver, Bronze: bronze)));
		Assert.True(FarmingPlan.TryCreate(FarmingMode.SpeedLeveling, SaveUse.Create, 51, 1, infinite: false, hoard: false, gold: gold, silver: silver, bronze: bronze, out FarmingPlan? plan, out string error, dungeonId: 1u), error);
		FarmingPlan created = Assert.IsType<FarmingPlan>(plan);
		Assert.True(created.OpenGold == gold);
		Assert.True(created.OpenSilver == silver);
		Assert.True(created.OpenBronze == bronze);
		Assert.False(created.BandedEnabled);
		Assert.False(FarmingPlan.TryCreate(FarmingMode.SpeedLeveling, SaveUse.Create, 51, 1, infinite: false, hoard: true, gold: gold, silver: silver, bronze: bronze, out _, out _, dungeonId: 1u));
		FloorWorkPolicy work = FloorWorkPolicyBuilder.Build(created, new RunOptions { BandedEnabled = true, OpenGold = gold, OpenSilver = silver, OpenBronze = bronze });
		Assert.False(work.SearchHoard);
		Assert.False(work.DiscoveryOnly);
		Assert.Equal(gold || silver || bronze, work.HarvestChests);
		Assert.False(work.AllowBandedOnHarvest);
		Assert.True(work.OpenGold == gold);
		Assert.True(work.OpenSilver == silver);
		Assert.True(work.OpenBronze == bronze);
	}

	[Fact]
	public void Speed_mode_disables_spin_everywhere_but_legacy_modes_keep_their_behavior()
	{
		for (uint dungeonId = 1; dungeonId <= 4; dungeonId++)
		{
			for (int floor = 1; floor <= 200; floor++)
			{
				Assert.False(DeepDungeonBossPolicy.UsesSpin(dungeonId, floor, FarmingMode.SpeedLeveling));
			}
		}
		Assert.True(DeepDungeonBossPolicy.UsesSpin(1u, 10));
		Assert.True(DeepDungeonBossPolicy.UsesSpin(1u, 60));
		Assert.True(DeepDungeonBossPolicy.UsesSpin(2u, 10));
		Assert.False(DeepDungeonBossPolicy.UsesSpin(2u, 30));
		Assert.True(DeepDungeonBossPolicy.UsesSpin(1u, 10, FarmingMode.DeepProgression));
		Assert.True(DeepDungeonBossPolicy.UsesSpin(1u, 60, FarmingMode.DeepProgression));
		Assert.True(DeepDungeonBossPolicy.UsesSpin(2u, 10, FarmingMode.DeepProgression));
		Assert.False(DeepDungeonBossPolicy.UsesSpin(3u, 10, FarmingMode.DeepProgression));
		Assert.False(DeepDungeonBossPolicy.UsesSpin(4u, 10, FarmingMode.DeepProgression));
	}

	[Theory]
	[InlineData(1u, 1)]
	[InlineData(1u, 51)]
	[InlineData(2u, 1)]
	[InlineData(2u, 21)]
	[InlineData(3u, 1)]
	[InlineData(3u, 21)]
	[InlineData(4u, 1)]
	[InlineData(4u, 21)]
	[InlineData(4u, 31)]
	[InlineData(4u, 51)]
	[InlineData(4u, 71)]
	public void Speed_clear_and_consecutive_failure_breaker_follow_single_segment_policy(uint dungeonId, int startFloor)
	{
		FarmingPlan plan = SpeedPlan(dungeonId, startFloor);
		FarmingAttemptResult cleared = new(startFloor, true, false, false, false);
		FarmingSessionDecision completion = FarmingSessionPolicy.Decide(plan, in cleared, consecutiveFailures: 0);
		Assert.True(completion.CountCycle);
		Assert.True(completion.DeleteOwnedSave);
		Assert.False(completion.RecoverFailure);
		Assert.Equal(plan.StartFloor, completion.NextFloor);
		Assert.Equal(string.Empty, completion.Error);
		FarmingAttemptResult failed = new(startFloor, false, true, false, false);
		for (int prior = 0; prior < 2; prior++)
		{
			FarmingSessionDecision recovery = FarmingSessionPolicy.Decide(plan, in failed, prior);
			Assert.False(recovery.CountCycle);
			Assert.True(recovery.RecoverFailure);
			Assert.True(recovery.DeleteOwnedSave);
			Assert.Equal(plan.StartFloor, recovery.NextFloor);
			Assert.Equal(string.Empty, recovery.Error);
		}
		FarmingSessionDecision breaker = FarmingSessionPolicy.Decide(plan, in failed, 2);
		Assert.False(breaker.CountCycle);
		Assert.False(breaker.RecoverFailure);
		Assert.False(breaker.DeleteOwnedSave);
		Assert.NotEmpty(breaker.Error);
		Assert.Contains("熔断", breaker.Error);
		FarmingSessionDecision held = FarmingSessionPolicy.Decide(plan with { HoldOnFailure = true }, in failed, 0);
		Assert.False(held.RecoverFailure);
		Assert.False(held.DeleteOwnedSave);
		Assert.NotEmpty(held.Error);
	}

	[Fact]
	public void Speed_streak_resets_after_success_and_does_not_trip_on_next_first_failure()
	{
		FarmingPlan plan = SpeedPlan(4u, 21);
		FarmingSession session = new FarmingSession(plan);
		FarmingAttemptResult failed = new(21, false, true, false, false);
		FarmingAttemptResult cleared = new(21, true, false, false, false);
		FarmingSessionDecision first = FarmingSessionPolicy.Decide(plan, in failed, session.ConsecutiveFailures);
		session.CompleteAttempt(in failed, in first, 0);
		Assert.Equal(1, session.ConsecutiveFailures);
		FarmingSessionDecision second = FarmingSessionPolicy.Decide(plan, in failed, session.ConsecutiveFailures);
		session.CompleteAttempt(in failed, in second, 0);
		Assert.Equal(2, session.ConsecutiveFailures);
		FarmingSessionDecision clearedDecision = FarmingSessionPolicy.Decide(plan, in cleared, session.ConsecutiveFailures);
		Assert.True(clearedDecision.CountCycle);
		session.CompleteAttempt(in cleared, in clearedDecision, 0);
		Assert.Equal(0, session.ConsecutiveFailures);
		Assert.Equal(2, session.Failures);
		Assert.Equal(plan.StartFloor, session.NextFloor);
		FarmingSessionDecision afterReset = FarmingSessionPolicy.Decide(plan, in failed, session.ConsecutiveFailures);
		Assert.True(afterReset.RecoverFailure);
		Assert.True(afterReset.DeleteOwnedSave);
		session.CompleteAttempt(in failed, in afterReset, 0);
		Assert.Equal(1, session.ConsecutiveFailures);
		Assert.Equal(plan.StartFloor, session.NextFloor);
		Assert.Equal(3, session.Failures);
	}

	[Fact]
	public void Speed_death_requires_the_native_result_window()
	{
		FarmingPlan plan = SpeedPlan(3u, 21);
		Assert.True(FarmingDeathPolicy.ShouldMarkFailure(plan, resultWindowOpen: true));
		Assert.False(FarmingDeathPolicy.ShouldMarkFailure(plan, resultWindowOpen: false));
		Assert.False(FarmingDeathPolicy.ShouldMarkFailure(plan with { Mode = FarmingMode.HoardDiscovery }, resultWindowOpen: true));
		Assert.True(FarmingDeathPolicy.ShouldMarkFailure(plan with { Mode = FarmingMode.Hoard }, resultWindowOpen: true));
		Assert.False(FarmingDeathPolicy.ShouldMarkFailure(null, resultWindowOpen: true));
		Assert.True(FarmingDeathPolicy.ShouldMarkFailure(SpeedPlan(1u, 51) with { Mode = FarmingMode.DeepProgression }, resultWindowOpen: true));
	}

	[Fact]
	public void Speed_item_policy_is_eager_and_other_modes_keep_their_item_policy()
	{
		FarmingItemPolicy speed = FarmingItemPolicy.For(FarmingMode.SpeedLeveling);
		Assert.Equal(CombatBuffUse.Eager, speed.CombatBuffs);
		Assert.True(speed.EntryPassageIncense);
		Assert.Equal(CombatBuffUse.ReserveForBoss, FarmingItemPolicy.For(FarmingMode.DeepProgression).CombatBuffs);
		Assert.True(FarmingItemPolicy.For(FarmingMode.DeepProgression).EntryPassageIncense);
		Assert.Equal(CombatBuffUse.None, FarmingItemPolicy.For(FarmingMode.Aetherpool).CombatBuffs);
		Assert.Equal(CombatBuffUse.None, FarmingItemPolicy.For(FarmingMode.HoardDiscovery).CombatBuffs);
		Assert.False(FarmingItemPolicy.For(FarmingMode.HoardDiscovery).EntryPassageIncense);
		Assert.Equal(CombatBuffUse.Eager, FarmingItemPolicy.For(FarmingMode.Hoard).CombatBuffs);
	}

	[Fact]
	public void Speed_safe_pomander_slots_are_allowed_and_blacklisted_slots_are_rejected()
	{
		uint[] commonSafe = { 0u, 1u, 2u, 3u, 4u, 5u, 7u, 8u, 10u, 14u };
		for (uint dungeonId = 1; dungeonId <= 4; dungeonId++)
		{
			foreach (uint slot in commonSafe)
			{
				Assert.True(EurekaOrthosPolicy.AllowsAutomaticPomanderSlot(dungeonId, slot, FarmingMode.SpeedLeveling));
			}
			foreach (uint blocked in new[] { 6u, 9u, 13u })
			{
				Assert.False(EurekaOrthosPolicy.AllowsAutomaticPomanderSlot(dungeonId, blocked, FarmingMode.SpeedLeveling));
			}
		}
		Assert.True(EurekaOrthosPolicy.AllowsAutomaticPomanderSlot(4u, 11u, FarmingMode.SpeedLeveling));
		foreach (uint dungeonId in new[] { 1u, 2u, 3u })
		{
			Assert.False(EurekaOrthosPolicy.AllowsAutomaticPomanderSlot(dungeonId, 11u, FarmingMode.SpeedLeveling));
			Assert.False(EurekaOrthosPolicy.AllowsAutomaticPomanderSlot(dungeonId, 15u, FarmingMode.SpeedLeveling));
		}
		Assert.False(EurekaOrthosPolicy.AllowsAutomaticPomanderSlot(1u, 12u, FarmingMode.SpeedLeveling));
		Assert.False(EurekaOrthosPolicy.AllowsAutomaticPomanderSlot(2u, 12u, FarmingMode.SpeedLeveling));
		Assert.False(EurekaOrthosPolicy.AllowsAutomaticPomanderSlot(3u, 12u, FarmingMode.SpeedLeveling));
		Assert.False(EurekaOrthosPolicy.AllowsAutomaticPomanderSlot(4u, 12u, FarmingMode.SpeedLeveling));
		Assert.False(EurekaOrthosPolicy.AllowsAutomaticPomanderSlot(4u, 15u, FarmingMode.SpeedLeveling));
		Assert.True(EurekaOrthosPolicy.AllowsAutomaticPomanderSlot(3u, 2u));
		Assert.False(EurekaOrthosPolicy.AllowsAutomaticPomanderSlot(3u, 0u));
		Assert.False(EurekaOrthosPolicy.AllowsAutomaticPomanderSlot(3u, 0u, FarmingMode.DeepProgression));
		Assert.True(EurekaOrthosPolicy.AllowsAutomaticPomanderSlot(3u, 1u, FarmingMode.DeepProgression));
	}

	[Fact]
	public void Speed_floor_init_uses_safety_sight_haste_flight_and_fortune_when_available()
	{
		FloorInitSnapshot baseline = new FloorInitSnapshot
		{
			CanAttemptPomanderUse = true,
			SpeedLeveling = true,
			NextFloorIsMob = true
		};
		Assert.Equal(0u, FloorInitPlanner.Decide(baseline with { SafetyUsable = true }).SlotIndex);
		Assert.Equal(1u, FloorInitPlanner.Decide(baseline with { SightUsable = true }).SlotIndex);
		Assert.Equal(11u, FloorInitPlanner.Decide(baseline with { HasteUsable = true }).SlotIndex);
		Assert.Equal(5u, FloorInitPlanner.Decide(baseline with { FlightUsable = true }).SlotIndex);
		Assert.Equal(8u, FloorInitPlanner.Decide(baseline with { FortuneUsable = true }).SlotIndex);
		Assert.Null(FloorInitPlanner.Decide(baseline with { SafetyActive = true, SafetyUsable = true, SightActive = true, SightUsable = true }).SlotIndex);
		Assert.Null(FloorInitPlanner.Decide(baseline with { FlightUsable = true, NextFloorIsMob = false }).SlotIndex);
		Assert.Null(FloorInitPlanner.Decide(new FloorInitSnapshot { CanAttemptPomanderUse = true, SafetyUsable = true }).SlotIndex);
	}

	[Fact]
	public void Speed_general_pomander_uses_sight_and_safety_without_affecting_legacy_mode()
	{
		GeneralAutoPomanderSnapshot baseline = new GeneralAutoPomanderSnapshot
		{
			CanAttemptPomanderUse = true,
			SpeedLeveling = true,
			NextFloorIsMob = true
		};
		Assert.Equal(0u, GeneralAutoPomanderPlanner.Decide(baseline with { SafetyUsable = true }).SlotIndex);
		Assert.Equal(1u, GeneralAutoPomanderPlanner.Decide(baseline with { SightUsable = true }).SlotIndex);
		Assert.False(GeneralAutoPomanderPlanner.Decide(baseline with { SpeedLeveling = false, SafetyUsable = true }).ShouldUse);
		Assert.False(GeneralAutoPomanderPlanner.ShouldUseSlot(baseline with { SightUseBlocked = true }, 1u));
		Assert.False(GeneralAutoPomanderPlanner.ShouldUseSlot(baseline with { SpeedLeveling = false }, 1u));
	}

	[Fact]
	public void Speed_allows_hoh_magicite_on_early_normal_floors_without_changing_legacy_floor_gate()
	{
		foreach (int floor in new[] { 1, 9, 11, 21, 29 })
		{
			Assert.True(HohMagicitePolicy.ShouldUse(floor, overflow: false, alreadyUsedThisFloor: false, FarmingMode.SpeedLeveling));
			Assert.False(HohMagicitePolicy.ShouldUse(floor, overflow: false, alreadyUsedThisFloor: true, FarmingMode.SpeedLeveling));
			Assert.False(HohMagicitePolicy.ShouldUse(floor, overflow: false, alreadyUsedThisFloor: false));
		}
		Assert.False(HohMagicitePolicy.ShouldUse(10, overflow: false, alreadyUsedThisFloor: false, FarmingMode.SpeedLeveling));
		Assert.False(HohMagicitePolicy.ShouldUse(30, overflow: false, alreadyUsedThisFloor: false, FarmingMode.SpeedLeveling));
		Assert.True(HohMagicitePolicy.ShouldUse(11, overflow: true, alreadyUsedThisFloor: false, FarmingMode.SpeedLeveling));
		Assert.True(HohMagicitePolicy.ShouldUse(11, overflow: true, alreadyUsedThisFloor: true, FarmingMode.SpeedLeveling));
		Assert.True(HohMagicitePolicy.ShouldUse(91, overflow: false, alreadyUsedThisFloor: false));
	}

	[Fact]
	public void Speed_diagnostic_start_validation_matches_all_eleven_entries_and_is_independent_of_hold_on_failure()
	{
		foreach ((uint dungeonId, int startFloor) in new[]
		{
			(1u, 1), (1u, 51), (2u, 1), (2u, 21), (3u, 1), (3u, 21),
			(4u, 1), (4u, 21), (4u, 31), (4u, 51), (4u, 71)
		})
		{
			Assert.True(SpeedLevelingPolicy.AllowsStartFloorValidation(dungeonId, startFloor, hasResumeSlot: false, stopAfterFloor: null));
			Assert.False(SpeedLevelingPolicy.AllowsStartFloorValidation(dungeonId, startFloor, hasResumeSlot: true, stopAfterFloor: null));
			Assert.False(SpeedLevelingPolicy.AllowsStartFloorValidation(dungeonId, startFloor, hasResumeSlot: false, stopAfterFloor: startFloor + 9));
		}
		Assert.False(SpeedLevelingPolicy.AllowsStartFloorValidation(1u, 21, hasResumeSlot: false, stopAfterFloor: null));
		Assert.False(SpeedLevelingPolicy.AllowsStartFloorValidation(2u, 51, hasResumeSlot: false, stopAfterFloor: null));
		Assert.False(SpeedLevelingPolicy.AllowsStartFloorValidation(3u, 31, hasResumeSlot: false, stopAfterFloor: null));
		Assert.False(SpeedLevelingPolicy.AllowsStartFloorValidation(4u, 41, hasResumeSlot: false, stopAfterFloor: null));
	}

	[Fact]
	public void Speed_hoh_magicite_and_demiclone_floor_clear_are_blocked_after_passage_opens_but_allowed_before()
	{
		Assert.True(SpeedLevelingPolicy.AllowsFloorClearOnOpenPassage(FarmingMode.SpeedLeveling, passageOpen: false));
		Assert.False(SpeedLevelingPolicy.AllowsFloorClearOnOpenPassage(FarmingMode.SpeedLeveling, passageOpen: true));
		Assert.True(SpeedLevelingPolicy.AllowsFloorClearOnOpenPassage(FarmingMode.DeepProgression, passageOpen: true));
		Assert.True(SpeedLevelingPolicy.AllowsFloorClearOnOpenPassage(null, passageOpen: true));
	}

	[Fact]
	public void Speed_demiclone_pending_holds_movement_only_for_its_own_stone_purpose()
	{
		PendingFloorItemUse demiclone = new PendingFloorItemUse
		{
			Key = new FloorItemUseKey(FloorItemUseKind.Stone, 2),
			Purpose = FloorItemUsePurpose.SpeedLevelingDemiclone,
			CountBeforeDispatch = 1,
			AttemptNumber = 1,
			DispatchedAtUtc = DateTime.MinValue,
			Reason = "test"
		};
		Assert.True(FloorExplorationController.IsSpeedLevelingDemiclonePending(demiclone));
		Assert.False(FloorExplorationController.IsSpeedLevelingDemiclonePending(null));
		Assert.False(FloorExplorationController.IsSpeedLevelingDemiclonePending(new PendingFloorItemUse
		{
			Key = new FloorItemUseKey(FloorItemUseKind.Stone, 2),
			Purpose = FloorItemUsePurpose.BossDemiclone,
			CountBeforeDispatch = 1,
			AttemptNumber = 1,
			DispatchedAtUtc = DateTime.MinValue,
			Reason = "test"
		}));
		Assert.False(FloorExplorationController.IsSpeedLevelingDemiclonePending(new PendingFloorItemUse
		{
			Key = new FloorItemUseKey(FloorItemUseKind.Pomander, 1),
			Purpose = FloorItemUsePurpose.SpeedLevelingDemiclone,
			CountBeforeDispatch = 1,
			AttemptNumber = 1,
			DispatchedAtUtc = DateTime.MinValue,
			Reason = "test"
		}));
	}

	[Fact]
	public void Speed_allows_normal_floor_eureka_demiclones_with_expected_priority_and_guards()
	{
		byte[] all = { EurekaOrthosPolicy.DemicloneUno, EurekaOrthosPolicy.DemicloneOnion, EurekaOrthosPolicy.DemicloneDoga };
		Assert.Equal(EurekaOrthosPolicy.DemicloneDoga, EurekaOrthosPolicy.SelectSpeedLevelingDemiclone(3u, all, 0, anyDemicloneConfirmed: false, hasPending: false, friendlyDemiclonePresent: false, _ => false));
		Assert.Equal(EurekaOrthosPolicy.DemicloneOnion, EurekaOrthosPolicy.SelectSpeedLevelingDemiclone(3u, all, 0, anyDemicloneConfirmed: false, hasPending: false, friendlyDemiclonePresent: false, id => id == EurekaOrthosPolicy.DemicloneDoga));
		Assert.Equal(EurekaOrthosPolicy.DemicloneUno, EurekaOrthosPolicy.SelectSpeedLevelingDemiclone(3u, all, 0, anyDemicloneConfirmed: false, hasPending: false, friendlyDemiclonePresent: false, id => id != EurekaOrthosPolicy.DemicloneUno));
		Assert.Equal(0, EurekaOrthosPolicy.SelectSpeedLevelingDemiclone(3u, all, 6, anyDemicloneConfirmed: false, hasPending: false, friendlyDemiclonePresent: false, _ => false));
		Assert.Equal(0, EurekaOrthosPolicy.SelectSpeedLevelingDemiclone(3u, all, 0, anyDemicloneConfirmed: true, hasPending: false, friendlyDemiclonePresent: false, _ => false));
		Assert.Equal(0, EurekaOrthosPolicy.SelectSpeedLevelingDemiclone(3u, all, 0, anyDemicloneConfirmed: false, hasPending: true, friendlyDemiclonePresent: false, _ => false));
		Assert.Equal(0, EurekaOrthosPolicy.SelectSpeedLevelingDemiclone(3u, all, 0, anyDemicloneConfirmed: false, hasPending: false, friendlyDemiclonePresent: true, _ => false));
		Assert.False(EurekaOrthosPolicy.AllowsAutomaticStone(3u, EurekaOrthosPolicy.DemicloneDoga, EurekaOrthosStonePurpose.SpeedLevelingDemiclone, FarmingMode.SpeedLeveling));
		Assert.False(EurekaOrthosPolicy.AllowsAutomaticStone(3u, EurekaOrthosPolicy.DemicloneDoga, EurekaOrthosStonePurpose.SpeedLevelingDemiclone, FarmingMode.DeepProgression));
		Assert.False(EurekaOrthosPolicy.AllowsAutomaticStone(3u, EurekaOrthosPolicy.DemicloneDoga, EurekaOrthosStonePurpose.SpeedLevelingDemiclone));
		Assert.True(EurekaOrthosPolicy.AllowsAutomaticStone(3u, EurekaOrthosPolicy.DemicloneDoga, EurekaOrthosStonePurpose.BossDemiclone));
		Assert.Equal(EurekaOrthosStonePurpose.SpeedLevelingDemiclone, FloorItemExecutor.ToOrthosStonePurpose(FloorItemUsePurpose.SpeedLevelingDemiclone));
	}

	[Fact]
	public void Speed_runtime_safety_policies_do_not_search_hoard_or_pull_high_risk_legacy_mobs()
	{
		FarmingPlan plan = new FarmingPlan(FarmingMode.SpeedLeveling, SaveUse.Create, 51, 1, false, true, true, true, false)
		{
			DungeonId = 1u
		};
		FloorWorkPolicy work = FloorWorkPolicyBuilder.Build(plan, new RunOptions { BandedEnabled = true, OpenGold = true, OpenSilver = true, OpenBronze = false });
		Assert.False(work.SearchHoard);
		Assert.False(work.DiscoveryOnly);
		Assert.True(work.HarvestChests);
		Assert.False(work.AllowBandedOnHarvest);
		Assert.True(work.OpenGold);
		Assert.True(work.OpenSilver);
		Assert.False(work.OpenBronze);
		Assert.False(MobPullPolicy.CanInitiate(FarmingMode.SpeedLeveling, 1u, 51, 5464u));
		Assert.False(MobPullPolicy.CanInitiate(FarmingMode.DeepProgression, 1u, 51, 5464u));
		Assert.True(MobPullPolicy.CanInitiate(FarmingMode.Hoard, 1u, 51, 5464u));
	}

	[Fact]
	public void Speed_settings_have_independent_defaults_entrance_storage_and_legacy_compatibility()
	{
		FsdSettings legacySettings = new FsdSettings();
		FarmingSettings farming = new FarmingSettings { Mode = FarmingMode.SpeedLeveling, DungeonId = 4u };
		FarmingPreferences speed = farming.GetPreferences(legacySettings);
		Assert.True(farming.Preferences.ContainsKey("SpeedLeveling:Create"));
		Assert.True(speed.OpenGold);
		Assert.True(speed.OpenSilver);
		Assert.False(speed.OpenBronze);
		Assert.False(speed.BandedEnabled == true);
		FarmingPreferences deep = farming.GetPreferences(legacySettings, FarmingMode.DeepProgression);
		Assert.True(farming.Preferences.ContainsKey("DeepProgression:Create"));
		Assert.True(deep.OpenGold);
		Assert.True(deep.OpenSilver);
		Assert.False(deep.OpenBronze);
		farming.SpeedLevelingStartFloor = 51;
		Assert.Equal(51, farming.NormalizeSpeedLevelingEntrance(1u));
		Assert.Equal(1, farming.NormalizeSpeedLevelingEntrance(2u));
		farming.SpeedLevelingStartFloor = 71;
		farming.ResetSpeedLevelingEntranceOnDungeonChange();
		Assert.Equal(1, farming.SpeedLevelingStartFloor);
		Assert.Equal(1, farming.NormalizeSpeedLevelingEntrance(3u));
		Assert.Equal(0, (int)FarmingMode.Hoard);
		Assert.Equal(1, (int)FarmingMode.Aetherpool);
		Assert.Equal(2, (int)FarmingMode.HoardDiscovery);
		Assert.Equal(3, (int)FarmingMode.DeepProgression);
		Assert.Equal(4, (int)FarmingMode.SpeedLeveling);
		legacySettings.Farming = farming;
		farming.SpeedLevelingStartFloor = 31;
		farming.DungeonId = 4u;
		string json = JsonSerializer.Serialize(legacySettings);
		FsdSettings loaded = JsonSerializer.Deserialize<FsdSettings>(json) ?? throw new InvalidOperationException("settings deserialize failed");
		Assert.Equal(FarmingMode.SpeedLeveling, loaded.Farming.Mode);
		Assert.Equal(31, loaded.Farming.SpeedLevelingStartFloor);
		Assert.True(loaded.Farming.Preferences.ContainsKey("SpeedLeveling:Create"));
		FsdSettings oldJson = JsonSerializer.Deserialize<FsdSettings>("{\"Farming\":{\"DungeonId\":4,\"Mode\":0,\"Preferences\":{\"Hoard:Create\":{\"OpenGold\":false,\"OpenSilver\":false,\"OpenBronze\":true,\"BandedEnabled\":true,\"Cycles\":2,\"Infinite\":false}}}}") ?? throw new InvalidOperationException("legacy deserialize failed");
		Assert.Equal(FarmingMode.Hoard, oldJson.Farming.Mode);
		Assert.Equal(1, oldJson.Farming.SpeedLevelingStartFloor);
		Assert.True(oldJson.Farming.Preferences["Hoard:Create"].BandedEnabled == true);
	}

	[Theory]
	[InlineData(true, false, false)]
	[InlineData(true, false, true)]
	[InlineData(false, false, false)]
	public void Speed_custom_chest_selection_survives_get_preferences_and_json_roundtrip(bool gold, bool silver, bool bronze)
	{
		FsdSettings settings = new FsdSettings();
		FarmingSettings farming = new FarmingSettings { Mode = FarmingMode.SpeedLeveling, DungeonId = 4u };
		FarmingPreferences preferences = farming.GetPreferences(settings);
		Assert.True(preferences.OpenGold);
		Assert.True(preferences.OpenSilver);
		Assert.False(preferences.OpenBronze);
		preferences.OpenGold = gold;
		preferences.OpenSilver = silver;
		preferences.OpenBronze = bronze;
		preferences.BandedEnabled = true;
		FarmingPreferences reread = farming.GetPreferences(settings);
		Assert.True(reread.OpenGold == gold);
		Assert.True(reread.OpenSilver == silver);
		Assert.True(reread.OpenBronze == bronze);
		Assert.False(reread.BandedEnabled == true);
		settings.Farming = farming;
		string json = JsonSerializer.Serialize(settings);
		FsdSettings loaded = JsonSerializer.Deserialize<FsdSettings>(json) ?? throw new InvalidOperationException("settings deserialize failed");
		Assert.Equal(FarmingMode.SpeedLeveling, loaded.Farming.Mode);
		FarmingPreferences persisted = loaded.Farming.GetPreferences(loaded);
		Assert.True(persisted.OpenGold == gold);
		Assert.True(persisted.OpenSilver == silver);
		Assert.True(persisted.OpenBronze == bronze);
		Assert.False(persisted.BandedEnabled == true);
	}

	private static FsdSettings SpeedValidationSettings(uint dungeonId, int startFloor, bool gold, bool silver, bool bronze)
	{
		return new FsdSettings
		{
			Farming = new FarmingSettings
			{
				DungeonId = dungeonId,
				Mode = FarmingMode.SpeedLeveling,
				SpeedLevelingStartFloor = startFloor,
				Preferences = new Dictionary<string, FarmingPreferences>
				{
					["SpeedLeveling:Create"] = new FarmingPreferences
					{
						OpenGold = gold,
						OpenSilver = silver,
						OpenBronze = bronze,
						BandedEnabled = false,
						Cycles = 1,
						Infinite = false
					}
				}
			}
		};
	}

	[Theory]
	[InlineData(1u, 1)]
	[InlineData(1u, 51)]
	[InlineData(2u, 1)]
	[InlineData(2u, 21)]
	[InlineData(3u, 1)]
	[InlineData(3u, 21)]
	[InlineData(4u, 1)]
	[InlineData(4u, 21)]
	[InlineData(4u, 31)]
	[InlineData(4u, 51)]
	[InlineData(4u, 71)]
	public void Validator_accepts_all_eleven_speed_entries_after_json_restart_reload(uint dungeonId, int startFloor)
	{
		FsdSettings settings = SpeedValidationSettings(dungeonId, startFloor, gold: true, silver: true, bronze: false);
		FsdSettingsValidator.ValidateOrThrow(settings);
		string json = JsonSerializer.Serialize(settings);
		FsdSettings loaded = JsonSerializer.Deserialize<FsdSettings>(json) ?? throw new InvalidOperationException("settings deserialize failed");
		FsdSettingsValidator.ValidateOrThrow(loaded);
		Assert.Equal(FarmingMode.SpeedLeveling, loaded.Farming.Mode);
		Assert.Equal(dungeonId, loaded.Farming.DungeonId);
		Assert.Equal(startFloor, loaded.Farming.SpeedLevelingStartFloor);
	}

	[Theory]
	[InlineData(false, false, false)]
	[InlineData(false, false, true)]
	[InlineData(false, true, false)]
	[InlineData(false, true, true)]
	[InlineData(true, false, false)]
	[InlineData(true, false, true)]
	[InlineData(true, true, false)]
	[InlineData(true, true, true)]
	public void Validator_accepts_all_eight_speed_chest_combinations_after_json_restart_reload(bool gold, bool silver, bool bronze)
	{
		FsdSettings settings = SpeedValidationSettings(4u, 51, gold, silver, bronze);
		FsdSettingsValidator.ValidateOrThrow(settings);
		string json = JsonSerializer.Serialize(settings);
		FsdSettings loaded = JsonSerializer.Deserialize<FsdSettings>(json) ?? throw new InvalidOperationException("settings deserialize failed");
		FsdSettingsValidator.ValidateOrThrow(loaded);
		FarmingPreferences preferences = loaded.Farming.GetPreferences(loaded);
		Assert.True(preferences.OpenGold == gold);
		Assert.True(preferences.OpenSilver == silver);
		Assert.True(preferences.OpenBronze == bronze);
		Assert.False(preferences.BandedEnabled == true);
	}

	[Fact]
	public void Validator_tolerates_legacy_or_foreign_speed_entries_and_runtime_normalizes_them()
	{
		foreach (uint dungeonId in new[] { 1u, 2u, 3u, 4u })
		{
			FsdSettings settings = SpeedValidationSettings(dungeonId, 41, gold: false, silver: false, bronze: false);
			FsdSettingsValidator.ValidateOrThrow(settings);
			string json = JsonSerializer.Serialize(settings);
			FsdSettings loaded = JsonSerializer.Deserialize<FsdSettings>(json) ?? throw new InvalidOperationException("settings deserialize failed");
			FsdSettingsValidator.ValidateOrThrow(loaded);
			Assert.Equal(41, loaded.Farming.SpeedLevelingStartFloor);
			Assert.Equal(1, loaded.Farming.NormalizeSpeedLevelingEntrance(dungeonId));
		}
		FsdSettings legacyMissingFloor = JsonSerializer.Deserialize<FsdSettings>("{\"Farming\":{\"DungeonId\":2,\"Mode\":4}}") ?? throw new InvalidOperationException("legacy deserialize failed");
		FsdSettingsValidator.ValidateOrThrow(legacyMissingFloor);
		Assert.Equal(FarmingMode.SpeedLeveling, legacyMissingFloor.Farming.Mode);
		Assert.Equal(1, legacyMissingFloor.Farming.SpeedLevelingStartFloor);
		Assert.Equal(1, legacyMissingFloor.Farming.NormalizeSpeedLevelingEntrance(2u));
		FsdSettings foreignEntry = SpeedValidationSettings(2u, 51, gold: false, silver: true, bronze: false);
		FsdSettingsValidator.ValidateOrThrow(foreignEntry);
		Assert.Equal(1, foreignEntry.Farming.NormalizeSpeedLevelingEntrance(2u));
	}

	[Fact]
	public void Validator_accepts_multiple_mode_preferences_and_old_json_upgrade()
	{
		string mixedJson = "{\"Farming\":{\"DungeonId\":4,\"Mode\":4,\"SpeedLevelingStartFloor\":51,\"Preferences\":{\"DeepProgression:Create\":{\"OpenGold\":true,\"OpenSilver\":true,\"OpenBronze\":false,\"BandedEnabled\":false,\"Cycles\":1,\"Infinite\":false},\"SpeedLeveling:Create\":{\"OpenGold\":false,\"OpenSilver\":false,\"OpenBronze\":false,\"BandedEnabled\":false,\"Cycles\":1,\"Infinite\":false}}}}";
		FsdSettings mixed = JsonSerializer.Deserialize<FsdSettings>(mixedJson) ?? throw new InvalidOperationException("mixed deserialize failed");
		FsdSettingsValidator.ValidateOrThrow(mixed);
		Assert.True(mixed.Farming.Preferences.ContainsKey("DeepProgression:Create"));
		Assert.True(mixed.Farming.Preferences.ContainsKey("SpeedLeveling:Create"));
		FarmingPreferences speedPreferences = mixed.Farming.GetPreferences(mixed);
		Assert.False(speedPreferences.OpenGold);
		Assert.False(speedPreferences.OpenSilver);
		Assert.False(speedPreferences.OpenBronze);
		Assert.False(speedPreferences.BandedEnabled == true);
		FsdSettings oldJson = JsonSerializer.Deserialize<FsdSettings>("{\"Farming\":{\"DungeonId\":1,\"Mode\":3,\"Preferences\":{\"DeepProgression:Create\":{\"OpenGold\":true,\"OpenSilver\":true,\"OpenBronze\":false,\"Cycles\":1,\"Infinite\":false}}}}") ?? throw new InvalidOperationException("legacy deserialize failed");
		FsdSettingsValidator.ValidateOrThrow(oldJson);
		Assert.Equal(FarmingMode.DeepProgression, oldJson.Farming.Mode);
		Assert.Equal(1, oldJson.Farming.SpeedLevelingStartFloor);
		Assert.True(oldJson.Farming.GetPreferences(oldJson, FarmingMode.SpeedLeveling).OpenGold);
		Assert.True(oldJson.Farming.GetPreferences(oldJson, FarmingMode.SpeedLeveling).OpenSilver);
		Assert.False(oldJson.Farming.GetPreferences(oldJson, FarmingMode.SpeedLeveling).OpenBronze);
	}
}
