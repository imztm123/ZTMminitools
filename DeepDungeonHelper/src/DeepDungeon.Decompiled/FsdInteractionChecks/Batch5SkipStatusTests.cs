using System;
using System.Collections.Generic;
using System.Text.Json;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Runtime;
using Xunit;

namespace FsdInteractionChecks;

public sealed class Batch5SkipStatusTests
{
	[Fact]
	public void Seven_default_skip_statuses_are_preserved_and_each_blocks_auto_sprint()
	{
		uint[] expected = { 50u, 4709u, 4385u, 3125u, 2997u, 2996u, 1548u };
		Assert.Equal(expected, AutoSprintSkipStatuses.DefaultStatusIds);
		HashSet<uint> merged = AutoSprintSkipStatuses.Merge(null);
		foreach (uint statusId in expected)
		{
			Assert.True(merged.Contains(statusId));
			AutoSprintSnapshot snapshot = ReadySnapshot() with { HasSprintBlockingStatus = merged.Contains(statusId) };
			Assert.False(AutoSprintPolicy.ShouldSprint(in snapshot));
		}
	}

	[Fact]
	public void Multiple_skip_statuses_remain_blocking_until_all_disappear()
	{
		AutoSprintSkipStatusTracker tracker = new AutoSprintSkipStatusTracker();
		AutoSprintSkipStatusChanges first = tracker.Update(new[] { 4709u, 4385u });
		Assert.Equal(new[] { 4385u, 4709u }, first.Added);
		Assert.False(first.Cleared);
		AutoSprintSkipStatusChanges second = tracker.Update(new[] { 4385u });
		Assert.Empty(second.Added);
		Assert.False(second.Cleared);
		AutoSprintSkipStatusChanges third = tracker.Update(Array.Empty<uint>());
		Assert.True(third.Cleared);
	}

	[Fact]
	public void Custom_skip_statuses_add_remove_normalize_and_round_trip_settings()
	{
		FsdSettings settings = new FsdSettings
		{
			AutoSprint = true,
			AutoSprintCustomSkipStatusIds = new List<uint> { 9999u, 9999u, 4709u, 0u }
		};
		Assert.Equal(new[] { 9999u }, settings.AutoSprintCustomSkipStatusIds);
		string json = JsonSerializer.Serialize(settings);
		FsdSettings loaded = JsonSerializer.Deserialize<FsdSettings>(json) ?? throw new InvalidOperationException("settings deserialize failed");
		Assert.True(loaded.AutoSprint);
		Assert.Equal(new[] { 9999u }, loaded.AutoSprintCustomSkipStatusIds);
		loaded.AutoSprintCustomSkipStatusIds.Remove(9999u);
		Assert.Empty(loaded.AutoSprintCustomSkipStatusIds);

		Assert.True(AutoSprintSkipStatuses.TryParse("4709", out uint parsed));
		Assert.Equal(4709u, parsed);
		Assert.False(AutoSprintSkipStatuses.TryParse("-1", out _));
		Assert.False(AutoSprintSkipStatuses.TryParse("0", out _));
		Assert.False(AutoSprintSkipStatuses.TryParse("abc", out _));
		Assert.False(AutoSprintSkipStatuses.TryParse("", out _));
		Assert.Equal(new[] { 9999u }, AutoSprintSkipStatuses.NormalizeCustom(new uint[] { 0u, 4709u, 9999u, 9999u }));
	}

	[Fact]
	public void Skip_status_log_changes_are_silent_for_six_hundred_same_frames()
	{
		AutoSprintSkipStatusTracker tracker = new AutoSprintSkipStatusTracker();
		AutoSprintSkipStatusChanges initial = tracker.Update(new[] { 4709u, 4385u });
		Assert.Equal(2, initial.Added.Count);
		for (int frame = 0; frame < 600; frame++)
		{
			AutoSprintSkipStatusChanges changes = tracker.Update(new[] { 4709u, 4385u });
			Assert.Empty(changes.Added);
			Assert.False(changes.Cleared);
		}
		AutoSprintSkipStatusChanges released = tracker.Update(new[] { 4709u });
		Assert.Empty(released.Added);
		Assert.False(released.Cleared);
	}

	[Fact]
	public void Skip_status_clearing_uses_the_existing_unblocked_buffer()
	{
		Assert.False(AutoSprintPolicy.ShouldSprint(ReadySnapshot() with { SecondsSinceActionUnblocked = 0.4 }));
		Assert.True(AutoSprintPolicy.ShouldSprint(ReadySnapshot() with { SecondsSinceActionUnblocked = 0.5 }));
	}

	[Fact]
	public void Custom_skip_statuses_do_not_allow_outside_deep_dungeon_intervention()
	{
		HashSet<uint> merged = AutoSprintSkipStatuses.Merge(new[] { 9999u });
		AutoSprintSnapshot snapshot = ReadySnapshot() with
		{
			InDeepDungeon = false,
			HasSprintBlockingStatus = merged.Contains(9999u)
		};
		Assert.True(merged.Contains(9999u));
		Assert.False(AutoSprintPolicy.ShouldSprint(in snapshot));
	}

	[Fact]
	public void Missing_or_legacy_skip_status_configuration_defaults_to_empty_custom_list()
	{
		FsdSettings missing = JsonSerializer.Deserialize<FsdSettings>("{}") ?? throw new InvalidOperationException("settings deserialize failed");
		Assert.Empty(missing.AutoSprintCustomSkipStatusIds);
		FsdSettings legacy = JsonSerializer.Deserialize<FsdSettings>("{\"AutoSprint\":true}") ?? throw new InvalidOperationException("settings deserialize failed");
		Assert.True(legacy.AutoSprint);
		Assert.Empty(legacy.AutoSprintCustomSkipStatusIds);
		FsdSettingsValidator.ValidateOrThrow(missing);
		FsdSettingsValidator.ValidateOrThrow(legacy);
		Assert.Equal(7, AutoSprintSkipStatuses.DefaultStatusIds.Length);
	}

	private static AutoSprintSnapshot ReadySnapshot()
	{
		return new AutoSprintSnapshot(
			Enabled: true,
			InDeepDungeon: true,
			PlayerAvailable: true,
			PlayerDead: false,
			ZoneBlocked: false,
			ActionBlocked: false,
			HasSprintBlockingStatus: false,
			PriorityOperationActive: false,
			SecondsSinceZoneUnblocked: 1.0,
			SecondsSinceActionUnblocked: 1.0);
	}
}
