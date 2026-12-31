// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-23.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;
using System.Numerics;
using DeepDungeon.Fsd.Dalamud.Coord;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using Xunit;

namespace FsdInteractionChecks;

public sealed class Batch8HoardAbandonAndWatchdogTests
{
	private static readonly DateTime T0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

	[Fact]
	public void Hoard_abandon_requires_three_stable_seconds_and_never_marks_hoard_acquired()
	{
		HoardAbandonConditions conditions = EligibleHoardConditions();
		HoardAbandonPolicy policy = new HoardAbandonPolicy();

		Assert.Equal(HoardAbandonDecision.Stabilizing, policy.Observe(in conditions, T0));
		Assert.Equal(HoardAbandonDecision.Stabilizing, policy.Observe(in conditions, T0.AddSeconds(2.9)));
		Assert.Equal(HoardAbandonDecision.Abandoned, policy.Observe(in conditions, T0.AddSeconds(3.0)));

		FloorKnowledge floor = new FloorKnowledge(1L, 4u, 23, 0, 0);
		Assert.True(floor.MarkHoardAbandonedUnreachable());
		Assert.False(floor.HoardAcquired);
		Assert.Equal(HoardWorkDisposition.AbandonedUnreachable, floor.HoardDisposition);
		Assert.False(floor.MarkHoardAbandonedUnreachable());
	}

	[Fact]
	public void Hoard_abandon_never_applies_to_intuition_pending_pending_chest_or_short_idle()
	{
		HoardAbandonConditions baseline = EligibleHoardConditions();
		HoardAbandonConditions[] blocked =
		{
			baseline with { WaitingForIntuition = true },
			baseline with { HoardDiscoveryConfirmed = false },
			baseline with { TargetExhaustedWithoutOtherChests = false },
			baseline with { NoOtherTreasureWork = false },
			baseline with { NoActiveChestOperation = false },
			baseline with { InCombat = true },
			baseline with { PlayerAlive = false },
			baseline with { Transitioning = true },
			baseline with { EvidenceValid = false },
			baseline with { HoardMode = false },
			baseline with { NormalMonsterFloor = false },
			baseline with { TargetKey = string.Empty }
		};
		foreach (HoardAbandonConditions conditions in blocked)
		{
			HoardAbandonPolicy policy = new HoardAbandonPolicy();
			Assert.Equal(HoardAbandonDecision.NotEligible, policy.Observe(in conditions, T0));
			Assert.Equal(HoardAbandonDecision.NotEligible, policy.Observe(in conditions, T0.AddSeconds(4.0)));
		}

		HoardAbandonPolicy stable = new HoardAbandonPolicy();
		Assert.Equal(HoardAbandonDecision.Stabilizing, stable.Observe(in baseline, T0));
		Assert.Equal(HoardAbandonDecision.Stabilizing, stable.Observe(in baseline, T0.AddSeconds(2.99)));
	}

	[Fact]
	public void Abandoned_hoard_allows_passage_when_open_and_quota_when_passage_is_closed()
	{
		Assert.True(ObjectiveSiteDriver.HasNoScheduledTreasureWork(0));
		Assert.False(ObjectiveSiteDriver.HasNoScheduledTreasureWork(1));
		Vector3 blindUnearthed = new Vector3(313.1f, 0.01f, -351.8f);
		Assert.Equal(blindUnearthed, ObjectiveSiteDriver.ResolveEffectiveHoardTarget(null, new[] { blindUnearthed }));
		Assert.Null(ObjectiveSiteDriver.ResolveEffectiveHoardTarget(null, Array.Empty<Vector3>()));
		Assert.True(ObjectiveSiteDriver.PassageSearchAllowedAfterHoardAbandon(passageOpen: true, inCombat: false, searchObligationsResolved: true, noOtherTreasureWork: true));
		Assert.False(ObjectiveSiteDriver.PassageSearchAllowedAfterHoardAbandon(passageOpen: false, inCombat: false, searchObligationsResolved: true, noOtherTreasureWork: true));
		Assert.True(ObjectiveSiteDriver.QuotaFallbackAllowedAfterHoardAbandon(passageOpen: false, inCombat: false, noOtherTreasureWork: true, huntMobs: true, quotaFailed: false));
		Assert.False(ObjectiveSiteDriver.QuotaFallbackAllowedAfterHoardAbandon(passageOpen: true, inCombat: false, noOtherTreasureWork: true, huntMobs: true, quotaFailed: false));
	}

	[Fact]
	public void Exhausted_target_query_requires_target_exhaustion_and_no_other_tryable_chests()
	{
		HoardChestRetryTracker tracker = new HoardChestRetryTracker(23);
		Vector3 targetPosition = new Vector3(427.4f, 0f, -365.5f);
		HoardChestRetryEntry target = tracker.GetOrCreate(targetPosition);
		for (int i = 0; i < 4; i++)
		{
			target.RecordFailure(navigationFailure: true, interrupted: false, "Unreachable", T0.AddSeconds(i));
		}
		Assert.Equal(HoardChestLifecycleState.ExhaustedUnconfirmed, target.State);

		HoardChestRetryEntry second = tracker.GetOrCreate(new Vector3(436.8f, 0f, -372.8f));
		HoardChestRetryEntry third = tracker.GetOrCreate(new Vector3(435.5f, 0f, -351.2f));
		second.MarkCompleted("test-open", T0.AddSeconds(5));
		third.MarkCompleted("test-open", T0.AddSeconds(6));

		Assert.True(tracker.IsExhaustedTargetWithNoOtherTryableChests(targetPosition, out HoardChestRetryEntry? found));
		Assert.Same(target, found);

		HoardChestRetryEntry pending = tracker.GetOrCreate(new Vector3(427.4f, 0f, -350.0f));
		Assert.False(tracker.IsExhaustedTargetWithNoOtherTryableChests(targetPosition, out HoardChestRetryEntry? _));
		pending.MarkCompleted("test-open", T0.AddSeconds(7));
		Assert.True(tracker.IsExhaustedTargetWithNoOtherTryableChests(targetPosition, out HoardChestRetryEntry? _));
	}

	[Fact]
	public void Exhausted_target_query_uses_cluster_tolerance_for_cm_offset()
	{
		HoardChestRetryTracker tracker = new HoardChestRetryTracker(23);
		Vector3 targetPosition = new Vector3(427.4f, 0f, -365.5f);
		HoardChestRetryEntry target = tracker.GetOrCreate(targetPosition);
		for (int i = 0; i < 4; i++)
		{
			target.RecordFailure(navigationFailure: true, interrupted: false, "Unreachable", T0.AddSeconds(i));
		}
		Vector3 indicatorPosition = targetPosition + new Vector3(0.03f, 0.02f, -0.04f);
		Assert.True(tracker.IsExhaustedTargetWithNoOtherTryableChests(indicatorPosition, out HoardChestRetryEntry? found));
		Assert.Same(target, found);
	}

	[Fact]
	public void Watchdog_only_accumulates_pure_idle_and_triggers_once_at_15_and_60_seconds()
	{
		FloorNoProgressConditions conditions = EligibleWatchdogConditions();
		FloorNoProgressWatchdog watchdog = new FloorNoProgressWatchdog();

		Assert.Equal(FloorNoProgressAction.None, watchdog.Observe(in conditions, T0));
		Assert.Equal(FloorNoProgressAction.None, watchdog.Observe(in conditions, T0.AddSeconds(14.9)));
		Assert.Equal(FloorNoProgressAction.Recalculate, watchdog.Observe(in conditions, T0.AddSeconds(15.0)));
		Assert.Equal(FloorNoProgressAction.None, watchdog.Observe(in conditions, T0.AddSeconds(15.1)));
		Assert.Equal(FloorNoProgressAction.None, watchdog.Observe(in conditions, T0.AddSeconds(59.9)));
		Assert.Equal(FloorNoProgressAction.Stop, watchdog.Observe(in conditions, T0.AddSeconds(60.0)));
		Assert.Equal(FloorNoProgressAction.None, watchdog.Observe(in conditions, T0.AddSeconds(61.0)));
	}

	[Fact]
	public void Watchdog_resets_on_combat_navigation_chest_intuition_and_room_change()
	{
		FloorNoProgressConditions baseline = EligibleWatchdogConditions();
		FloorNoProgressConditions[] blocked =
		{
			baseline with { InCombat = true },
			baseline with { Navigating = true },
			baseline with { ActiveChestOperation = true },
			baseline with { WaitingForIntuition = true },
			baseline with { ObjectiveNone = false },
			baseline with { OperationAbsent = false },
			baseline with { PlayerAlive = false },
			baseline with { Transitioning = true },
			baseline with { EvidenceValid = false },
			baseline with { FloorActive = false }
		};
		foreach (FloorNoProgressConditions conditions in blocked)
		{
			FloorNoProgressWatchdog watchdog = new FloorNoProgressWatchdog();
			Assert.Equal(FloorNoProgressAction.None, watchdog.Observe(in baseline, T0));
			Assert.Equal(FloorNoProgressAction.None, watchdog.Observe(in conditions, T0.AddSeconds(5.0)));
			Assert.Equal(FloorNoProgressAction.None, watchdog.Observe(in baseline, T0.AddSeconds(10.0)));
			Assert.Equal(FloorNoProgressAction.None, watchdog.Observe(in baseline, T0.AddSeconds(24.9)));
		}

		FloorNoProgressWatchdog roomWatchdog = new FloorNoProgressWatchdog();
		Assert.Equal(FloorNoProgressAction.None, roomWatchdog.Observe(in baseline, T0));
		FloorNoProgressConditions changedRoom = baseline with { RoomIndex = baseline.RoomIndex + 1 };
		Assert.Equal(FloorNoProgressAction.None, roomWatchdog.Observe(in changedRoom, T0.AddSeconds(10.0)));
		Assert.Equal(FloorNoProgressAction.None, roomWatchdog.Observe(in changedRoom, T0.AddSeconds(24.9)));
	}

	[Theory]
    [InlineData(1u)]
    [InlineData(2u)]
    [InlineData(3u)]
    [InlineData(4u)]
    public void Late_hoard_replaces_the_inherited_negative_and_can_finish_the_floor(uint dungeon)
    {
        // EO23: negative at 1.5s, marker at 9.4s, a revealed chest and exhausted retries.
        var floor = new FloorKnowledge(3, dungeon, 23, 12, 0);
        floor.MarkInheritedNoHoard();
        Assert.Equal(HoardWorkDisposition.NoHoard, floor.HoardDisposition);
        Assert.False(floor.MarkHoardAbandonedUnreachable());
        Vector3 pos = new(428.157f, .01f, -300.523f);
        floor.SetExactHoard(pos,14);
        Assert.False(floor.InheritedNoHoardInferred);
        Assert.Equal(HoardWorkDisposition.Unknown,floor.HoardDisposition);
        floor.ObserveBanded(pos);

        var policy = new HoardAbandonPolicy();
        var conditions = EligibleHoardConditions() with { TargetKey="hoard:428.157:0.01:-300.523" };
        Assert.Equal(HoardAbandonDecision.Stabilizing, policy.Observe(conditions,T0));
        Assert.Equal(HoardAbandonDecision.Abandoned, policy.Observe(conditions,T0.AddMilliseconds(3352)));
        Assert.True(floor.MarkHoardAbandonedUnreachable());
        Assert.True(ObjectiveSiteDriver.PassageSearchAllowedAfterHoardAbandon(true,false,
            floor.HoardDisposition==HoardWorkDisposition.AbandonedUnreachable,true));
        Assert.False(floor.HoardAcquired);
        floor.SetExactHoard(pos + Vector3.UnitZ,14);
        floor.ObserveBanded(pos + Vector3.UnitZ);
        Assert.Equal(HoardWorkDisposition.AbandonedUnreachable,floor.HoardDisposition);
        floor.ObserveHoardCount(1);
        Assert.True(floor.HoardAcquired);
        Assert.False(floor.MarkHoardAbandonedUnreachable());
        Assert.Equal(HoardWorkDisposition.Acquired,floor.HoardDisposition);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_visible_banded_chest_outweighs_both_early_and_late_negative_messages(bool early)
    {
        var floor = new FloorKnowledge(1,3,23,12,0);
        if (early) Assert.True(floor.ObserveIntuitionResult(false));
        floor.ObserveBanded(Vector3.One);
        if (!early) Assert.True(floor.ObserveIntuitionResult(false));
        floor.MarkInheritedNoHoard();
        Assert.False(floor.InheritedNoHoardInferred);
        Assert.Equal(HoardWorkDisposition.Unknown, floor.HoardDisposition);
        Assert.True(floor.MarkHoardAbandonedUnreachable());
    }

    private static HoardAbandonConditions EligibleHoardConditions()
	{
		return new HoardAbandonConditions(
			TargetKey: "hoard:427.4:0.1:-365.5",
			HoardMode: true,
			NormalMonsterFloor: true,
			HoardDiscoveryConfirmed: true,
			WaitingForIntuition: false,
			TargetExhaustedWithoutOtherChests: true,
			NoOtherTreasureWork: true,
			NoActiveChestOperation: true,
			PlayerAlive: true,
			InCombat: false,
			Transitioning: false,
			EvidenceValid: true);
	}

	private static FloorNoProgressConditions EligibleWatchdogConditions()
	{
		return new FloorNoProgressConditions(
			FloorActive: true,
			ObjectiveNone: true,
			OperationAbsent: true,
			InCombat: false,
			PlayerAlive: true,
			Transitioning: false,
			WaitingForIntuition: false,
			Navigating: false,
			ActiveChestOperation: false,
			EvidenceValid: true,
			RoomIndex: 9);
	}
}
