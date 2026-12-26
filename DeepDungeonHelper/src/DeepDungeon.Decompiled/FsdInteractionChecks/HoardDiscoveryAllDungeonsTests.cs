#nullable enable
using DeepDungeon.Fsd.Core;
using Xunit;

namespace FsdInteractionChecks;

public sealed class HoardDiscoveryAllDungeonsTests
{
	[Theory]
	[InlineData(1u)]
	[InlineData(2u)]
	[InlineData(3u)]
	[InlineData(4u)]
	public void Hoard_discovery_is_supported_across_all_four_dungeons_with_prepared_save(uint dungeonId)
	{
		Assert.True(
			FarmingPlan.TryCreate(
				FarmingMode.HoardDiscovery, SaveUse.Prepared, 0, 1, infinite: true,
				hoard: true, gold: false, silver: false, bronze: false,
				out FarmingPlan? plan, out string error, dungeonId),
			error);
		FarmingPlan created = Assert.IsType<FarmingPlan>(plan);
		Assert.Equal(dungeonId, created.DungeonId);
		Assert.True(created.ReusesSave);
		Assert.True(created.BandedEnabled);
		Assert.False(created.OpenGold);
		Assert.False(created.OpenSilver);
		Assert.False(created.OpenBronze);

		// Create save is always rejected for HoardDiscovery.
		Assert.False(FarmingPlan.TryCreate(
			FarmingMode.HoardDiscovery, SaveUse.Create, 1, 1, infinite: false,
			hoard: true, gold: false, silver: false, bronze: false,
			out _, out _, dungeonId));
	}

	[Fact]
	public void Hoard_discovery_pomander_policy_uses_only_intuition_serenity_and_sight_never_affluence_or_fortune()
	{
		// Only slots 13 (Intuition), 1 (Sight), 10 (Serenity) are allowed in HoardDiscovery.
		foreach (uint dungeonId in new[] { 1u, 2u, 3u, 4u })
		{
			Assert.True(EurekaOrthosPolicy.AllowsAutomaticPomanderSlot(dungeonId, FloorInitPlanner.IntuitionPomanderSlotIndex, FarmingMode.HoardDiscovery));
			Assert.True(EurekaOrthosPolicy.AllowsAutomaticPomanderSlot(dungeonId, FloorInitPlanner.SightPomanderSlotIndex, FarmingMode.HoardDiscovery));
			Assert.True(EurekaOrthosPolicy.AllowsAutomaticPomanderSlot(dungeonId, FloorInitPlanner.SerenityPomanderSlotIndex, FarmingMode.HoardDiscovery));
			Assert.False(EurekaOrthosPolicy.AllowsAutomaticPomanderSlot(dungeonId, FloorInitPlanner.AffluencePomanderSlotIndex, FarmingMode.HoardDiscovery));
			Assert.False(EurekaOrthosPolicy.AllowsAutomaticPomanderSlot(dungeonId, FloorInitPlanner.FortunePomanderSlotIndex, FarmingMode.HoardDiscovery));
			Assert.False(EurekaOrthosPolicy.AllowsAutomaticPomanderSlot(dungeonId, FloorInitPlanner.StrengthPomanderSlotIndex, FarmingMode.HoardDiscovery));
			Assert.False(EurekaOrthosPolicy.AllowsAutomaticPomanderSlot(dungeonId, FloorInitPlanner.SteelPomanderSlotIndex, FarmingMode.HoardDiscovery));
		}

		// On clean entry: immediately uses Intuition (13), not Sight.
		HoardDiscoveryPomanderSnapshot entry = new HoardDiscoveryPomanderSnapshot(
			CanAttemptPomanderUse: true, CanUsePomandersOnFloor: true, HasHarmfulFloorEffect: false,
			HasFoundHoardThisFloor: false, IntuitionActive: false, UsedIntuitionThisFloor: false,
			ChatSaysHoard: false, ChatSaysNoHoard: false, ExactHoardPositionKnown: false,
			IntuitionUsable: true, SerenityUsable: true, SightUsable: true, SightActive: false, SightUseBlocked: false);
		FloorInitDecision d1 = HoardDiscoveryPomanderPolicy.Decide(in entry);
		Assert.True(d1.ShouldUse);
		Assert.Equal(FloorInitPlanner.IntuitionPomanderSlotIndex, d1.SlotIndex);

		// On item-ban floor: uses Serenity (10) first.
		FloorInitDecision dBan = HoardDiscoveryPomanderPolicy.Decide(entry with { CanUsePomandersOnFloor = false });
		Assert.True(dBan.ShouldUse);
		Assert.Equal(FloorInitPlanner.SerenityPomanderSlotIndex, dBan.SlotIndex);

		// Once ChatSaysHoard arrives and exact spot is not yet known: uses Sight (1) right away.
		FloorInitDecision dHoard = HoardDiscoveryPomanderPolicy.Decide(entry with
		{
			IntuitionActive = true,
			UsedIntuitionThisFloor = true,
			ChatSaysHoard = true
		});
		Assert.True(dHoard.ShouldUse);
		Assert.Equal(FloorInitPlanner.SightPomanderSlotIndex, dHoard.SlotIndex);

		// Once ChatSaysNoHoard or Hoard already found: uses nothing.
		Assert.False(HoardDiscoveryPomanderPolicy.Decide(entry with { ChatSaysNoHoard = true }).ShouldUse);
		Assert.False(HoardDiscoveryPomanderPolicy.Decide(entry with { HasFoundHoardThisFloor = true }).ShouldUse);
	}

	[Fact]
	public void Hoard_discovery_confirms_on_log7274_or_observed_banded_even_when_live_evidence_was_just_invalidated()
	{
		// Exact repro of 20261226-001734: LogMessage7274 invalidated ObjectEvidence.Current right before TryFinishHarvest.
		Assert.True(HoardDiscoveryPomanderPolicy.IsHoardDiscoveryConfirmed(
			liveBandedChestVisible: false, hoardAcquired: false, observedBandedCount: 0, sawHoardDiscoveredLog: true));
		Assert.True(HoardDiscoveryPomanderPolicy.IsHoardDiscoveryConfirmed(
			liveBandedChestVisible: false, hoardAcquired: false, observedBandedCount: 1, sawHoardDiscoveredLog: false));
		Assert.True(HoardDiscoveryPomanderPolicy.IsHoardDiscoveryConfirmed(
			liveBandedChestVisible: false, hoardAcquired: true, observedBandedCount: 0, sawHoardDiscoveredLog: false));
		Assert.False(HoardDiscoveryPomanderPolicy.IsHoardDiscoveryConfirmed(
			liveBandedChestVisible: false, hoardAcquired: false, observedBandedCount: 0, sawHoardDiscoveredLog: false));

		// Never prematurely abort while evidence is invalidated or Intuition is still usable/pending.
		Assert.True(HoardDiscoveryPomanderPolicy.ShouldDeferUnreliableAbort(false, false, false, false, false, evidenceUnavailable: true));
		Assert.True(HoardDiscoveryPomanderPolicy.ShouldDeferUnreliableAbort(false, false, false, canStillUseIntuition: true, false));
		Assert.False(HoardDiscoveryPomanderPolicy.ShouldDeferUnreliableAbort(false, false, false, false, false, evidenceUnavailable: false));
	}

	[Fact]
	public void Prepared_save_floor_protection_allows_high_floor_hoard_discovery_saves_like_51_or_151()
	{
		// PotD 51F / 151F prepared save must NOT falsely trip the legacy >= 30 Aetherpool cap.
		Assert.False(HoardDiscoveryPomanderPolicy.ShouldProtectPreparedSaveFloor(FarmingMode.HoardDiscovery, currentFloor: 51, entryFloor: 51, isBossFloor: false, harvestComplete: false));
		Assert.False(HoardDiscoveryPomanderPolicy.ShouldProtectPreparedSaveFloor(FarmingMode.HoardDiscovery, currentFloor: 151, entryFloor: 151, isBossFloor: false, harvestComplete: false));
		// Still protects against advancing a floor or entering a boss floor.
		Assert.True(HoardDiscoveryPomanderPolicy.ShouldProtectPreparedSaveFloor(FarmingMode.HoardDiscovery, currentFloor: 52, entryFloor: 51, isBossFloor: false, harvestComplete: false));
		Assert.True(HoardDiscoveryPomanderPolicy.ShouldProtectPreparedSaveFloor(FarmingMode.HoardDiscovery, currentFloor: 60, entryFloor: 60, isBossFloor: true, harvestComplete: false));
		// Aetherpool retains its existing >= 30 protection boundary.
		Assert.True(HoardDiscoveryPomanderPolicy.ShouldProtectPreparedSaveFloor(FarmingMode.Aetherpool, currentFloor: 30, entryFloor: 21, isBossFloor: false, harvestComplete: false));
	}
}
