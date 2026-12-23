// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-23.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;
using DeepDungeon.Fsd.Dalamud.Runtime;
using Xunit;

namespace FsdInteractionChecks;

public sealed class Batch11SessionStatsTests
{
	private static readonly DateTime T0 = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

	[Fact]
	public void Active_time_only_accumulates_during_active_intervals()
	{
		SessionStatsTracker tracker = new SessionStatsTracker();
		tracker.Observe(T0, active: true);
		tracker.Observe(T0.AddSeconds(10), active: true);
		tracker.Observe(T0.AddSeconds(25), active: false);
		tracker.Observe(T0.AddSeconds(100), active: false);
		tracker.Observe(T0.AddSeconds(110), active: true);
		tracker.Observe(T0.AddSeconds(140), active: true);
		tracker.Advance(TimeSpan.FromSeconds(20), active: false);
		tracker.Advance(TimeSpan.FromSeconds(5), active: true);

		Assert.Equal(60.0, tracker.EffectiveTime.TotalSeconds, 6);
	}

	[Fact]
	public void Same_floor_is_not_counted_more_than_once()
	{
		SessionStatsTracker tracker = new SessionStatsTracker();
		tracker.ObserveFloor(1);
		Assert.Equal(0, tracker.FloorsCleared);
		tracker.ObserveFloor(2);
		Assert.Equal(1, tracker.FloorsCleared);
		tracker.ObserveFloor(2);
		Assert.Equal(1, tracker.FloorsCleared);
		tracker.ObserveFloor(3);
		Assert.Equal(2, tracker.FloorsCleared);
		tracker.RecordFloorCleared(2);
		Assert.Equal(2, tracker.FloorsCleared);
	}

	[Fact]
	public void Hoard_acquisition_and_abandonment_are_counted_separately()
	{
		SessionStatsTracker tracker = new SessionStatsTracker();
		tracker.RecordHoardAcquired();
		tracker.RecordHoardAbandoned();
		tracker.RecordHoardAcquired();

		Assert.Equal(2, tracker.HoardsAcquired);
		Assert.Equal(1, tracker.HoardsSkipped);
	}

	[Fact]
	public void Efficiency_metrics_wait_for_threshold_and_floor_sample()
	{
		SessionStatsTracker tracker = new SessionStatsTracker();
		tracker.Advance(TimeSpan.FromSeconds(119), active: true);
		tracker.RecordFloorCleared(1);
		tracker.RecordHoardAcquired();
		Assert.Equal("--", tracker.AverageFloorTimeText);
		Assert.Equal("--", tracker.HoardsPerHourText);

		tracker.Advance(TimeSpan.FromSeconds(1), active: true);
		Assert.Equal("00:02:00", tracker.AverageFloorTimeText);
		Assert.Equal("30.0", tracker.HoardsPerHourText);

		SessionStatsTracker noFloor = new SessionStatsTracker();
		noFloor.Advance(TimeSpan.FromSeconds(120), active: true);
		Assert.Equal("--", noFloor.AverageFloorTimeText);
		Assert.Equal("--", noFloor.HoardsPerHourText);
	}

	[Fact]
	public void Reset_clears_all_fields_and_format_summary_contains_values()
	{
		SessionStatsTracker tracker = new SessionStatsTracker();
		tracker.Advance(TimeSpan.FromSeconds(120), active: true);
		tracker.RecordFloorCleared(1);
		tracker.RecordHoardAcquired();
		tracker.RecordHoardAbandoned();
		tracker.RecordIncident();

		string summary = tracker.FormatSummaryText();
		Assert.Contains("有效时长 00:02:00", summary);
		Assert.Contains("通过层数 1", summary);
		Assert.Contains("已挖宝藏 1", summary);
		Assert.Contains("跳过宝藏 1", summary);
		Assert.Contains("异常记录 1", summary);
		Assert.Contains("均层耗时 00:02:00", summary);
		Assert.Contains("每小时宝藏 30.0", summary);

		tracker.Reset();
		Assert.Equal(TimeSpan.Zero, tracker.EffectiveTime);
		Assert.Equal(0, tracker.FloorsCleared);
		Assert.Equal(0, tracker.HoardsAcquired);
		Assert.Equal(0, tracker.HoardsSkipped);
		Assert.Equal(0, tracker.Incidents);
		Assert.Equal("--", tracker.AverageFloorTimeText);
		Assert.Equal("--", tracker.HoardsPerHourText);
		Assert.Contains("有效时长 00:00:00", tracker.FormatSummaryText());
	}
}
