using System;
using System.IO;
using System.Reflection;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime.Helpers;
using DeepDungeon.Fsd.Runtime;
using Xunit;

namespace FsdInteractionChecks;

public sealed class Batch1To3ReworkTests
{
	[Fact]
	public void Fortune_is_disabled_when_passage_is_open_and_enabled_otherwise()
	{
		GeneralAutoPomanderSnapshot blocked = new GeneralAutoPomanderSnapshot
		{
			CanAttemptPomanderUse = true,
			FortuneUsable = true,
			FortuneActive = false,
			NextFloorIsMob = true,
			PassageOpen = true
		};
		GeneralAutoPomanderDecision blockedDecision = GeneralAutoPomanderPlanner.Decide(in blocked);
		Assert.False(blockedDecision.ShouldUse);

		GeneralAutoPomanderSnapshot allowed = blocked with { PassageOpen = false };
		GeneralAutoPomanderDecision allowedDecision = GeneralAutoPomanderPlanner.Decide(in allowed);
		Assert.True(allowedDecision.ShouldUse);
		Assert.Equal(8u, allowedDecision.SlotIndex);
	}

	[Fact]
	public void Generic_potion_defer_attempt_is_monotonic()
	{
		GenericRecoveryPotionHelper helper = new GenericRecoveryPotionHelper(new FsdSettings());
		FieldInfo field = typeof(GenericRecoveryPotionHelper).GetField("_nextAttemptAtUtc", BindingFlags.Instance | BindingFlags.NonPublic);
		Assert.NotNull(field);
		DateTime first = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
		helper.DeferAttempt(first);
		Assert.Equal(first, (DateTime)field.GetValue(helper));
		helper.DeferAttempt(first.AddSeconds(-1.0));
		Assert.Equal(first, (DateTime)field.GetValue(helper));
		helper.DeferAttempt(first.AddSeconds(1.0));
		Assert.Equal(first.AddSeconds(1.0), (DateTime)field.GetValue(helper));
	}

	[Fact]
	public void Recovery_potion_update_returns_false_when_disabled()
	{
		RecoveryPotionHelper helper = new RecoveryPotionHelper(new FsdSettings());
		DeepDungeonStateSnapshot state = default;
		Assert.False(helper.Update(in state));
	}

	[Fact]
	public void Trading_plan_accepts_only_21_31_71_hoard_starts()
	{
		foreach (int floor in new[] { 21, 31, 71 })
		{
			bool accepted = FarmingPlan.TryCreate(FarmingMode.Hoard, SaveUse.Create, floor, 1, infinite: false, hoard: true, gold: false, silver: false, bronze: false, out FarmingPlan plan, out string error, dungeonId: 4u);
			Assert.True(accepted, error);
			Assert.NotNull(plan);
			Assert.Equal(floor, plan.StartFloor);
		}
		foreach (int floor in new[] { 1, 11, 41, 81 })
		{
			bool accepted = FarmingPlan.TryCreate(FarmingMode.Hoard, SaveUse.Create, floor, 1, infinite: false, hoard: true, gold: false, silver: false, bronze: false, out FarmingPlan plan, out string error, dungeonId: 4u);
			Assert.False(accepted);
			Assert.Null(plan);
			Assert.NotEqual(string.Empty, error);
		}
	}

	[Fact]
	public void Scenario_index_2_uses_palantir_only()
	{
		string tempDirectory = Path.Combine(Path.GetTempPath(), "FsdInteractionChecks-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(tempDirectory);
		using DetailedMapCatalogManager manager = new DetailedMapCatalogManager(tempDirectory, new DetailedMapHostOptions(null, contributesAnonymousEvidence: false, deleteCatalogsWhenDisabled: false));
		try
		{
			string scenarioKey = DetailedMapCatalogManager.GetScenarioKey(2);
			Assert.Null(scenarioKey);
			bool acquired = manager.TryAcquireRunSnapshot(useDetailedMap: true, scenarioKey, out DetailedMapRunSnapshot snapshot, out string error);
			Assert.True(acquired, error);
			Assert.Equal(DetailedMapRuntimePolicy.PalantirOnly, snapshot.Policy);
			Assert.Null(snapshot.Catalog);
			Assert.Equal("Palantir only", snapshot.Status);
		}
		finally
		{
			if (Directory.Exists(tempDirectory))
			{
				Directory.Delete(tempDirectory, recursive: true);
			}
		}
	}

	[Fact]
	public void Immediate_intuition_ready_targets_slot_13_not_sight()
	{
		HoardIntuitionImmediateDecision decision = HoardIntuitionImmediatePolicy.Decide(ReadySnapshot());
		Assert.True(decision.ShouldUse);
		Assert.Equal(13u, HoardIntuitionImmediatePolicy.SlotIndex);
		Assert.Equal(13u, decision.TargetSlot);
		Assert.NotEqual(1u, HoardIntuitionImmediatePolicy.SlotIndex);
	}

	[Fact]
	public void Immediate_intuition_can_be_disabled_by_ui_switch()
	{
		HoardIntuitionImmediateDecision decision = HoardIntuitionImmediatePolicy.Decide(ReadySnapshot() with { ImmediateIntuitionEnabled = false });
		Assert.False(decision.ShouldUse);
		Assert.Equal("immediate-intuition-disabled", decision.SkipReason);
	}

	[Fact]
	public void Immediate_intuition_blocks_native_and_native_active_flags()
	{
		Assert.False(HoardIntuitionImmediatePolicy.Decide(ReadySnapshot() with { NativeIntuitionActive = true }).ShouldUse);
		Assert.False(HoardIntuitionImmediatePolicy.Decide(ReadySnapshot() with { IntuitionActive = true }).ShouldUse);
	}

	[Fact]
	public void Active_gates_are_reported_before_intuition_unavailable()
	{
		HoardIntuitionImmediateDecision nativeDecision = HoardIntuitionImmediatePolicy.Decide(ReadySnapshot() with { NativeIntuitionActive = true, IntuitionUsable = false });
		Assert.Equal("native-intuition-active", nativeDecision.SkipReason);
		HoardIntuitionImmediateDecision activeDecision = HoardIntuitionImmediatePolicy.Decide(ReadySnapshot() with { IntuitionActive = true, IntuitionUsable = false });
		Assert.Equal("intuition-active", activeDecision.SkipReason);
	}

	[Fact]
	public void Immediate_intuition_blocks_inherited_awaiting_and_current_floor_use()
	{
		Assert.False(HoardIntuitionImmediatePolicy.Decide(ReadySnapshot() with { AwaitingInheritedIntuition = true }).ShouldUse);
		Assert.False(HoardIntuitionImmediatePolicy.Decide(ReadySnapshot() with { HasCurrentFloorIntuitionUse = true }).ShouldUse);
	}

	[Fact]
	public void Immediate_intuition_blocks_floorset_maxed_and_excluded()
	{
		foreach (FloorsetHoardOpportunity opportunity in new[] { FloorsetHoardOpportunity.Maxed, FloorsetHoardOpportunity.ExcludedByDistribution })
		{
			HoardIntuitionImmediateDecision decision = HoardIntuitionImmediatePolicy.Decide(ReadySnapshot() with { HoardOpportunity = opportunity });
			Assert.False(decision.ShouldUse);
			Assert.Contains(opportunity.ToString().ToLowerInvariant(), decision.SkipReason);
		}
	}

	[Fact]
	public void Immediate_intuition_blocks_chat_no_hoard_and_hoard_acquired()
	{
		Assert.False(HoardIntuitionImmediatePolicy.Decide(ReadySnapshot() with { ChatSaysNoHoard = true }).ShouldUse);
		Assert.False(HoardIntuitionImmediatePolicy.Decide(ReadySnapshot() with { ChatSaysHoard = true }).ShouldUse);
		Assert.False(HoardIntuitionImmediatePolicy.Decide(ReadySnapshot() with { HoardAcquired = true }).ShouldUse);
		Assert.False(HoardIntuitionImmediatePolicy.Decide(ReadySnapshot() with { InheritedNoHoardInferred = true }).ShouldUse);
		Assert.False(HoardIntuitionImmediatePolicy.Decide(ReadySnapshot() with { ExactHoardPositionKnown = true }).ShouldUse);
		Assert.False(HoardIntuitionImmediatePolicy.Decide(ReadySnapshot() with { BandedEnabled = false }).ShouldUse);
	}

	[Fact]
	public void Immediate_intuition_blocks_batch4_pending_and_banded_observation()
	{
		Assert.False(HoardIntuitionImmediatePolicy.Decide(ReadySnapshot() with { HasPendingHoardChest = true }).ShouldUse);
		Assert.False(HoardIntuitionImmediatePolicy.Decide(ReadySnapshot() with { HoardRetryResolvedOrExhausted = true }).ShouldUse);
		Assert.False(HoardIntuitionImmediatePolicy.Decide(ReadySnapshot() with { ObservedBandedCount = 1 }).ShouldUse);
	}

	[Fact]
	public void Immediate_intuition_blocks_all_evidence_states_that_mean_already_known()
	{
		foreach (HoardEvidenceState state in new[]
		{
			HoardEvidenceState.IntuitionNoHoard,
			HoardEvidenceState.IntuitionDirect,
			HoardEvidenceState.IntuitionPending,
			HoardEvidenceState.IntuitionWaitingForIndicator,
			HoardEvidenceState.IntuitionActiveUnconfirmed,
			HoardEvidenceState.AlreadyOpened
		})
		{
			HoardIntuitionImmediateDecision decision = HoardIntuitionImmediatePolicy.Decide(ReadySnapshot() with { EvidenceState = state });
			Assert.False(decision.ShouldUse);
			Assert.Contains("evidence-state-", decision.SkipReason);
		}
	}

	[Fact]
	public void Immediate_intuition_blocks_hoard_discovery_mode_and_missing_preconditions()
	{
		Assert.False(HoardIntuitionImmediatePolicy.Decide(ReadySnapshot() with { Mode = FarmingMode.HoardDiscovery }).ShouldUse);
		Assert.False(HoardIntuitionImmediatePolicy.Decide(ReadySnapshot() with { CanAttemptPomanderUse = false }).ShouldUse);
		Assert.False(HoardIntuitionImmediatePolicy.Decide(ReadySnapshot() with { IntuitionUsable = false }).ShouldUse);
		Assert.False(HoardIntuitionImmediatePolicy.Decide(ReadySnapshot() with { IsBossFloor = true }).ShouldUse);
		Assert.False(HoardIntuitionImmediatePolicy.Decide(ReadySnapshot() with { IsInDuty = false }).ShouldUse);
		Assert.False(HoardIntuitionImmediatePolicy.Decide(ReadySnapshot() with { HasChatWatchers = false }).ShouldUse);
		Assert.False(HoardIntuitionImmediatePolicy.Decide(ReadySnapshot() with { HasFloor = false }).ShouldUse);
	}

	[Fact]
	public void Hoard_discovery_remains_banded_for_existing_floor_init_and_room_finish_paths()
	{
		FarmingTargets constrained = FarmingTargetPolicy.Constrain(FarmingMode.HoardDiscovery, new FarmingTargets(Hoard: false, Gold: true, Silver: true, Bronze: true));
		Assert.True(constrained.Hoard);
		Assert.False(constrained.Gold);
		Assert.False(constrained.Silver);
		Assert.False(constrained.Bronze);
		FsdSettings settings = new FsdSettings();
		FarmingPreferences preferences = settings.Farming.GetPreferences(settings, FarmingMode.HoardDiscovery);
		Assert.True(preferences.BandedEnabled);
	}

	private static HoardIntuitionImmediateSnapshot ReadySnapshot()
	{
		return new HoardIntuitionImmediateSnapshot(
			Mode: FarmingMode.Hoard,
			BandedEnabled: true,
			IsBossFloor: false,
			IsInDuty: true,
			HasChatWatchers: true,
			HasFloor: true,
			CanAttemptPomanderUse: true,
			IntuitionUsable: true,
			NativeIntuitionActive: false,
			IntuitionActive: false,
			AwaitingInheritedIntuition: false,
			HasCurrentFloorIntuitionUse: false,
			HoardOpportunity: FloorsetHoardOpportunity.Possible,
			HoardAcquired: false,
			HasPendingHoardChest: false,
			HoardRetryResolvedOrExhausted: false,
			ChatSaysHoard: false,
			ChatSaysNoHoard: false,
			InheritedNoHoardInferred: false,
			ExactHoardPositionKnown: false,
			ObservedBandedCount: 0,
			EvidenceState: HoardEvidenceState.BlindSearch,
			ImmediateIntuitionEnabled: true);
	}
}
