#nullable enable
using System;
using System.IO;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Runtime;
using Xunit;

namespace FsdInteractionChecks;

public sealed class MultiDungeonHoardTests
{
	[Theory]
	[InlineData(1u, 1)]
	[InlineData(1u, 51)]
	[InlineData(2u, 1)]
	[InlineData(2u, 21)]
	[InlineData(3u, 1)]
	[InlineData(3u, 21)]
	[InlineData(4u, 21)]
	[InlineData(4u, 31)]
	[InlineData(4u, 71)]
	public void Hoard_mode_accepts_every_supported_direct_entrance_across_all_four_dungeons(uint dungeonId, int startFloor)
	{
		Assert.True(HoardEntryPolicy.IsValidEntry(dungeonId, startFloor));
		Assert.True(
			FarmingPlan.TryCreate(
				FarmingMode.Hoard, SaveUse.Create, startFloor, 1, infinite: false,
				hoard: true, gold: true, silver: true, bronze: false,
				out FarmingPlan? plan, out string error, dungeonId),
			error);
		FarmingPlan created = Assert.IsType<FarmingPlan>(plan);
		Assert.Equal(dungeonId, created.DungeonId);
		Assert.Equal(startFloor, created.StartFloor);
		Assert.True(created.BandedEnabled);
		Assert.Equal(dungeonId == 4u, created.ShowsDetailedMap);
	}

	[Theory]
	[InlineData(1u, 11)]
	[InlineData(1u, 21)]
	[InlineData(2u, 31)]
	[InlineData(2u, 51)]
	[InlineData(3u, 31)]
	[InlineData(3u, 51)]
	[InlineData(4u, 1)]
	[InlineData(4u, 51)]
	public void Hoard_mode_rejects_unsupported_entrances_per_dungeon(uint dungeonId, int invalidStartFloor)
	{
		Assert.False(HoardEntryPolicy.IsValidEntry(dungeonId, invalidStartFloor));
		Assert.False(
			FarmingPlan.TryCreate(
				FarmingMode.Hoard, SaveUse.Create, invalidStartFloor, 1, infinite: false,
				hoard: true, gold: true, silver: false, bronze: false,
				out FarmingPlan? plan, out string error, dungeonId));
		Assert.Null(plan);
		Assert.NotEmpty(error);
	}

	[Fact]
	public void Floorset_hoard_distribution_applies_only_to_pilgrims_traverse()
	{
		FloorsetHoardDistributionState maxed = new FloorsetHoardDistributionState(TotalHoardCount: 5, SatisfiedSegmentMask: 7);
		FloorsetHoardDistributionState seg1Done = new FloorsetHoardDistributionState(TotalHoardCount: 3, SatisfiedSegmentMask: 1);

		// PotD (1), HoH (2), EO (3): independent rolls on every floor -> always Possible.
		foreach (uint dungeonId in new[] { 1u, 2u, 3u })
		{
			Assert.Equal(FloorsetHoardOpportunity.Possible, FloorsetHoardDistributionPolicy.DecideForDungeon(dungeonId, in maxed, 22));
			Assert.Equal(FloorsetHoardOpportunity.Possible, FloorsetHoardDistributionPolicy.DecideForDungeon(dungeonId, in seg1Done, 22));
			Assert.Equal(FloorsetHoardOpportunity.Possible, FloorsetHoardDistributionPolicy.DecideForDungeon(dungeonId, in maxed, 58));
		}

		// PT (4): preserves existing 3-segment / max-5 rule.
		Assert.Equal(FloorsetHoardOpportunity.Maxed, FloorsetHoardDistributionPolicy.DecideForDungeon(4u, in maxed, 22));
		Assert.Equal(FloorsetHoardOpportunity.ExcludedByDistribution, FloorsetHoardDistributionPolicy.DecideForDungeon(4u, in seg1Done, 22));
	}

	[Fact]
	public void Potd_hoh_eo_hoard_uses_palantir_only_and_disables_boss_spin_for_all_jobs()
	{
		foreach (uint dungeonId in new[] { 1u, 2u, 3u })
		{
			for (int floor = 10; floor <= 60; floor += 10)
			{
				Assert.False(DeepDungeonBossPolicy.UsesSpin(dungeonId, floor, FarmingMode.Hoard));
			}
		}

		// DetailedMapCatalogManager always returns PalantirOnly when scenarioKey is null (PotD/HoH/EO Hoard).
		string tempDir = Path.Combine(Path.GetTempPath(), "FsdHoardTest-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(tempDir);
		try
		{
			using DetailedMapCatalogManager manager = new DetailedMapCatalogManager(tempDir, new DetailedMapHostOptions(null, contributesAnonymousEvidence: false, deleteCatalogsWhenDisabled: false));
			Assert.True(manager.TryAcquireRunSnapshot(useDetailedMap: true, scenarioKey: null, out DetailedMapRunSnapshot snapshot, out string error), error);
			Assert.Equal(DetailedMapRuntimePolicy.PalantirOnly, snapshot.Policy);
			manager.ReleaseRunSnapshot();
		}
		finally
		{
			if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
		}
	}

	[Fact]
	public void Eureka_hoard_allows_intuition_and_records_hoard_events_and_loops_on_clear()
	{
		Assert.True(EurekaOrthosPolicy.AllowsAutomaticPomanderSlot(3u, FloorInitPlanner.IntuitionPomanderSlotIndex, FarmingMode.Hoard));
		Assert.True(EurekaOrthosPolicy.AllowsAutomaticPomanderSlot(3u, FloorInitPlanner.SightPomanderSlotIndex, FarmingMode.Hoard));
		Assert.False(EurekaOrthosPolicy.SuppressesLegacyHoardEvent(3u, "hoard-acquired", FarmingMode.Hoard));
		Assert.False(EurekaOrthosPolicy.SuppressesLegacyHoardEvent(3u, "hoard-abandoned", FarmingMode.Hoard));
		Assert.True(EurekaOrthosPolicy.SuppressesLegacyHoardEvent(3u, "hoard-acquired", FarmingMode.DeepProgression));

		Assert.True(FarmingPlan.TryCreate(FarmingMode.Hoard, SaveUse.Create, 21, 3, infinite: false, hoard: true, gold: true, silver: true, bronze: false, out FarmingPlan? plan, out string error, 3u), error);
		FarmingAttemptResult clear = new FarmingAttemptResult(21, DutyCompleted: true, DutyFailed: false, HarvestCompleted: false, Aborted: false);
		FarmingSessionDecision decision = FarmingSessionPolicy.Decide(plan!, in clear);
		Assert.True(decision.CountCycle);
		Assert.True(decision.DeleteOwnedSave);
		Assert.Equal(21, decision.NextFloor);

		// Hoard mode death auto-recovers (leave, delete dead save, re-enter) and trips breaker on 3rd consecutive wipe.
		Assert.True(FarmingDeathPolicy.ShouldMarkFailure(plan!, resultWindowOpen: true));
		FarmingAttemptResult wipe = new FarmingAttemptResult(21, DutyCompleted: false, DutyFailed: true, HarvestCompleted: false, Aborted: false);
		FarmingSessionDecision wipe1 = FarmingSessionPolicy.Decide(plan!, in wipe, consecutiveFailures: 0);
		Assert.True(wipe1.RecoverFailure);
		Assert.True(wipe1.DeleteOwnedSave);
		Assert.Equal(21, wipe1.NextFloor);
		FarmingSessionDecision wipe3 = FarmingSessionPolicy.Decide(plan!, in wipe, consecutiveFailures: 2);
		Assert.False(wipe3.RecoverFailure);
		Assert.False(wipe3.DeleteOwnedSave);
	}

	[Fact]
	public void Hoard_start_floor_normalizes_and_resets_across_dungeons()
	{
		FarmingSettings settings = new FarmingSettings();
		Assert.Equal(21, settings.NormalizeHoardEntrance(4u));

		settings.ResetHoardEntranceOnDungeonChange(1u);
		Assert.Equal(1, settings.HoardStartFloor);
		settings.HoardStartFloor = 51;
		Assert.Equal(51, settings.NormalizeHoardEntrance(1u));

		// Switching from PotD 51 to HoH normalizes cleanly to HoH default (1).
		Assert.Equal(1, settings.NormalizeHoardEntrance(2u));
		settings.HoardStartFloor = 21;
		Assert.Equal(21, settings.NormalizeHoardEntrance(2u));
		Assert.Equal(21, settings.NormalizeHoardEntrance(3u));

		settings.ResetHoardEntranceOnDungeonChange(4u);
		Assert.Equal(21, settings.HoardStartFloor);
	}
}
