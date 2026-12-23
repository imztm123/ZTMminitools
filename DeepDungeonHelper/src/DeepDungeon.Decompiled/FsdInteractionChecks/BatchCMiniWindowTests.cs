// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-23.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
#nullable enable
using System;
using System.Collections.Generic;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Dalamud.Runtime;
using NewFolder3;
using Xunit;

namespace FsdInteractionChecks;

public sealed class BatchCMiniWindowTests
{
	[Fact]
	public void Coordinator_covers_all_three_states_and_all_five_entries()
	{
		int stopCalls = 0;
		Action stop = () => stopCalls++;

		FakeWindowState main = new FakeWindowState { IsOpen = true };
		FakeWindowState mini = new FakeWindowState();
		FsdWindowModeCoordinator coordinator = new FsdWindowModeCoordinator(main, mini);
		coordinator.ToggleFromMain();
		Assert.False(main.IsOpen);
		Assert.True(mini.IsOpen);
		coordinator.ToggleFromMini();
		Assert.True(main.IsOpen);
		Assert.False(mini.IsOpen);
		coordinator.ToggleMini();
		Assert.False(main.IsOpen);
		Assert.True(mini.IsOpen);
		coordinator.ToggleMain();
		Assert.True(main.IsOpen);
		Assert.False(mini.IsOpen);
		coordinator.OpenMain();
		Assert.True(main.IsOpen);
		Assert.False(mini.IsOpen);

		main.IsOpen = false;
		mini.IsOpen = true;
		coordinator.ToggleMini();
		Assert.True(main.IsOpen);
		Assert.False(mini.IsOpen);
		main.IsOpen = false;
		mini.IsOpen = false;
		coordinator.ToggleMini();
		Assert.False(main.IsOpen);
		Assert.True(mini.IsOpen);
		coordinator.ToggleMain();
		Assert.True(main.IsOpen);
		Assert.False(mini.IsOpen);
		Assert.Equal(0, stopCalls);
	}

	[Fact]
	public void Coordinator_reads_real_window_flags_after_manual_close_and_keeps_stop_unaffected()
	{
		int stopCalls = 0;
		Action stop = () => stopCalls++;
		FakeWindowState main = new FakeWindowState { IsOpen = true };
		FakeWindowState mini = new FakeWindowState();
		FsdWindowModeCoordinator coordinator = new FsdWindowModeCoordinator(main, mini);

		main.IsOpen = false;
		coordinator.ToggleMini();
		Assert.False(main.IsOpen);
		Assert.True(mini.IsOpen);
		mini.IsOpen = false;
		coordinator.ToggleMain();
		Assert.True(main.IsOpen);
		Assert.False(mini.IsOpen);
		main.IsOpen = false;
		coordinator.ToggleFromMini();
		Assert.True(main.IsOpen);
		Assert.False(mini.IsOpen);
		coordinator.ToggleFromMain();
		Assert.False(main.IsOpen);
		Assert.True(mini.IsOpen);
		Assert.Equal(0, stopCalls);
	}

	[Fact]
	public void Mini_stats_format_zero_nonzero_and_missing_differently()
	{
		Assert.Equal("宝藏 0  跳过 0", FsdMiniPresenter.FormatStats(0, 0));
		Assert.Equal("宝藏 18  跳过 1", FsdMiniPresenter.FormatStats(18, 1));
		Assert.Equal("宝藏 —  跳过 —", FsdMiniPresenter.FormatStats(null, null));
		Assert.Equal("宝藏 —  跳过 1", FsdMiniPresenter.FormatStats(null, 1));
		Assert.Equal("宝藏 2  跳过 —", FsdMiniPresenter.FormatStats(2, null));
	}

	[Fact]
	public void Mini_floor_and_action_text_match_snapshot_and_status_format()
	{
		FsdActivitySnapshot floor = new FsdActivitySnapshot(1L, true, true, "朝圣交错路", 23, true, FsdActivityKind.SearchingHoard, "宝藏", null, null, null, null);
		Assert.Equal("第 23 层", FsdMiniPresenter.FormatFloor(in floor));
		string label = FsdActivityPresenter.Label(in floor);
		string line = FsdMiniPresenter.FormatLine(in floor, 18, 1);
		Assert.Contains("第 23 层", line);
		Assert.Contains(label, line);
		Assert.Contains(label, FsdActivityPresenter.StatusLine(in floor));
		Assert.Contains("宝藏 18  跳过 1", line);

		FsdActivitySnapshot transition = new FsdActivitySnapshot(2L, true, true, "朝圣交错路", null, false, FsdActivityKind.Transitioning, null, null, null, null, null);
		Assert.Equal("过图中", FsdMiniPresenter.FormatFloor(in transition));
		FsdActivitySnapshot outside = new FsdActivitySnapshot(3L, false, false, null, null, false, FsdActivityKind.Standby, null, null, null, null, null);
		Assert.Equal("城外", FsdMiniPresenter.FormatFloor(in outside));
		Assert.Contains("宝藏 —  跳过 —", FsdMiniPresenter.FormatLine(in outside, null, null));
	}

	[Fact]
	public void Mini_stop_gate_calls_at_most_once_and_does_not_block_expand()
	{
		int stops = 0;
		int expands = 0;
		Action stop = () => stops++;
		Action expand = () => expands++;
		Assert.False(FsdMiniPresenter.TryStop(canStop: false, stop));
		Assert.Equal(0, stops);
		Assert.True(FsdMiniPresenter.TryStop(canStop: true, stop));
		Assert.Equal(1, stops);
		Assert.False(FsdMiniPresenter.TryStop(canStop: false, stop));
		Assert.Equal(1, stops);
		expand();
		Assert.Equal(1, expands);
	}

	[Fact]
	public void Mini_uses_latest_snapshot_after_main_window_is_hidden()
	{
		FsdActivitySnapshot first = new FsdActivitySnapshot(1L, true, true, "朝圣交错路", 23, true, FsdActivityKind.SearchingHoard, null, null, null, null, null);
		FsdActivitySnapshot second = first with { SessionGeneration = 2L, Kind = FsdActivityKind.MovingToPassage, TargetKind = "传送门" };
		string before = FsdMiniPresenter.FormatLine(in first, 18, 1);
		string after = FsdMiniPresenter.FormatLine(in second, 18, 1);
		Assert.Contains("寻找宝藏", before);
		Assert.Contains("前往传送门", after);
		Assert.DoesNotContain("寻找宝藏", after);
	}

	[Fact]
	public void Mini_command_parses_case_and_whitespace_and_rejects_extra_arguments()
	{
		int toggles = 0;
		int minis = 0;
		List<string[]> executed = new List<string[]>();
		List<string> chats = new List<string>();
		FsdCommandDispatcher dispatcher = new FsdCommandDispatcher(
			() => toggles++,
			args => executed.Add(args),
			message => chats.Add(message),
			() => minis++);

		Assert.True(dispatcher.Dispatch("mini"));
		Assert.True(dispatcher.Dispatch("  MINI  "));
		Assert.Equal(2, minis);
		Assert.Equal(0, toggles);
		Assert.Empty(executed);

		Assert.False(dispatcher.Dispatch("mini foo"));
		Assert.False(dispatcher.Dispatch("mini extra=1"));
		Assert.Equal(2, minis);
		Assert.Equal(0, toggles);
		Assert.Empty(executed);
		Assert.Equal(2, chats.Count);
		Assert.Contains("参数", chats[0]);
		Assert.Contains("参数", chats[1]);

		Assert.True(FsdCommandParser.TryParse(" MINI ", out FsdCommandInvocation invocation, out string error));
		Assert.True(invocation.ToggleMini);
		Assert.False(invocation.ToggleWindow);
		Assert.Equal("mini", invocation.Operation);
		Assert.Equal(string.Empty, error);
	}

	[Fact]
	public void Mini_command_is_in_catalog_and_help()
	{
		Assert.Contains(FsdCommandCatalog.Common, entry => entry.Syntax == "/ddh mini");
		Assert.Contains(FsdCommandCatalog.KnownOperations, operation => operation == "mini");
		Assert.Contains("/ddh mini", FsdCommandCatalog.BuildHelpText());
		Assert.Contains(FsdCommandCatalog.KnownOperations, operation => operation == "mini");
	}

	private sealed class FakeWindowState : IFsdWindowOpenState
	{
		public bool IsOpen { get; set; }
	}
}
