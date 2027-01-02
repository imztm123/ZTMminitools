// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-23.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;

namespace DeepDungeon.Fsd.Dalamud.Runtime;

internal static class FsdActivityPresenter
{
	internal static string Label(in FsdActivitySnapshot snapshot)
	{
		return snapshot.Kind switch
		{
			FsdActivityKind.Unknown => L10n.Text("未知状态", "Unknown"),
			FsdActivityKind.Standby => L10n.Text("待命中", "Idle"),
			FsdActivityKind.Completed => L10n.Text("探索完成", "Run complete"),
			FsdActivityKind.ErrorStopped => L10n.Text("异常停止", "Unexpected stop"),
			FsdActivityKind.Paused => L10n.Text("暂停", "Paused"),
			FsdActivityKind.LeavingDuty => L10n.Text("退出副本", "Leaving duty"),
			FsdActivityKind.DeletingSave => L10n.Text("清理存档", "Clearing save"),
			FsdActivityKind.Transitioning => L10n.Text("过图中", "Loading"),
			FsdActivityKind.ObservingUnavailable => L10n.Text("确认副本状态", "Checking duty"),
			FsdActivityKind.ApproachingEntry => L10n.Text("前往入口", "Going to entrance"),
			FsdActivityKind.ReadingSave => L10n.Text("读取存档", "Reading save"),
			FsdActivityKind.CreatingSave => L10n.Text("创建存档", "Creating save"),
			FsdActivityKind.EnteringDungeon => L10n.Text("正在进入深宫", "Entering dungeon"),
			FsdActivityKind.ConfirmingFloor => L10n.Text("确认楼层", "Checking floor"),
			FsdActivityKind.WaitingIntuition => L10n.Text("等待感知回报", "Awaiting Intuition"),
			FsdActivityKind.SearchingHoard => L10n.Text("寻找宝藏", "Finding hoard"),
			FsdActivityKind.MovingToHoard => L10n.Text("前往宝藏", "Moving to hoard"),
			FsdActivityKind.AdjustingChestPosition => L10n.Text("调整开箱位置", "Adjusting position"),
			FsdActivityKind.ConfirmingChestConditions => L10n.Text("确认开箱条件", "Checking coffer"),
			FsdActivityKind.WaitingChestResult => L10n.Text("等待开箱结果", "Opening coffer"),
			FsdActivityKind.OpeningNormalChest => L10n.Text("开启普通宝箱", "Opening regular coffer"),
			FsdActivityKind.ClearingMonsters => L10n.Text("清理怪物", "Clearing enemies"),
			FsdActivityKind.InCombat => L10n.Text("战斗中", "In combat"),
			FsdActivityKind.BossCombat => L10n.Text("挑战首领", "Fighting boss"),
            FsdActivityKind.WaitingForRecovery => L10n.Text("等待衰弱消失","Waiting for Weakness"),
			FsdActivityKind.WaitingForLamp => L10n.Text("等待传送点就绪", "Waiting for passage"),
			FsdActivityKind.WaitingForParty => L10n.Text("等待队友集合", "Gathering party"),
			FsdActivityKind.WaitingForUnlock => L10n.Text("等待队员激活传送点", "Waiting for activation"),
			FsdActivityKind.MovingToPassage => L10n.Text("前往传送门", "Moving to passage"),
			FsdActivityKind.Replanning => L10n.Text("重新规划", "Replanning"),
			_ => L10n.Text("未知状态", "Unknown")
		};
	}

	internal static FsdActivityTone Tone(in FsdActivitySnapshot snapshot)
	{
		return snapshot.Kind switch
		{
			FsdActivityKind.ErrorStopped => FsdActivityTone.Error,
			FsdActivityKind.Paused or FsdActivityKind.LeavingDuty or FsdActivityKind.DeletingSave or FsdActivityKind.Transitioning or FsdActivityKind.ObservingUnavailable or FsdActivityKind.WaitingIntuition or FsdActivityKind.ConfirmingChestConditions or FsdActivityKind.WaitingChestResult or FsdActivityKind.Replanning or FsdActivityKind.WaitingForParty or FsdActivityKind.WaitingForUnlock or FsdActivityKind.WaitingForLamp or FsdActivityKind.WaitingForRecovery => FsdActivityTone.Waiting,
			FsdActivityKind.InCombat or FsdActivityKind.BossCombat or FsdActivityKind.ClearingMonsters => FsdActivityTone.Combat,
			FsdActivityKind.Completed => FsdActivityTone.Complete,
			FsdActivityKind.Standby or FsdActivityKind.Unknown => FsdActivityTone.Muted,
			_ => FsdActivityTone.Normal
		};
	}

	internal static string Tooltip(in FsdActivitySnapshot snapshot)
	{
		List<string> lines = new List<string>();
		string? dungeon = Clean(snapshot.DungeonName);
		if (!string.IsNullOrWhiteSpace(dungeon))
		{
			lines.Add(dungeon);
		}
		if (snapshot.HasValidFloor && snapshot.Floor.HasValue)
		{
			lines.Add((L10n.English ? $"Floor {snapshot.Floor.Value}" : L10n.Chinese($"第 {snapshot.Floor.Value} 层")));
		}
		lines.Add(L10n.Text("状态：", "Status: ") + Label(in snapshot));
		string? target = Clean(snapshot.TargetKind);
		if (!string.IsNullOrWhiteSpace(target))
		{
			lines.Add(L10n.Text("目标：", "Target: ") + target);
		}
		if (snapshot.Distance.HasValue)
		{
			lines.Add(L10n.Text("距离：", "Distance: ") + snapshot.Distance.Value.ToString("0.0", CultureInfo.InvariantCulture) + L10n.Text(" 米", " m"));
		}
		if (snapshot.Attempts.HasValue)
		{
			lines.Add(L10n.Text("尝试：", "Attempts: ") + snapshot.Attempts.Value + L10n.Text(" 次", " attempts"));
		}
		if (snapshot.WaitSeconds.HasValue)
		{
			lines.Add(L10n.Text("等待：", "Waiting: ") + snapshot.WaitSeconds.Value.ToString("0.0", CultureInfo.InvariantCulture) + L10n.Text(" 秒", " s"));
		}
		string? reason = Clean(snapshot.Reason);
		if (!string.IsNullOrWhiteSpace(reason))
		{
			lines.Add(L10n.Text("原因：", "Reason: ") + reason);
		}
		return string.Join("\n", lines);
	}

	internal static string StatusLine(in FsdActivitySnapshot snapshot)
	{
		string label = Label(in snapshot);
		if (snapshot.Kind == FsdActivityKind.Standby && !snapshot.HasValidFloor)
		{
			return L10n.Text("[深宫引路人] 待命中 · 当前不在深宫内", "[DDH] Idle · Outside dungeon");
		}
		List<string> parts = new List<string>();
		string? dungeon = Clean(snapshot.DungeonName);
		if (!string.IsNullOrWhiteSpace(dungeon))
		{
			parts.Add(dungeon);
		}
		if (snapshot.HasValidFloor && snapshot.Floor.HasValue)
		{
			parts.Add((L10n.English ? $"Floor {snapshot.Floor.Value}" : L10n.Chinese($"第 {snapshot.Floor.Value} 层")));
		}
		string? reason = Clean(snapshot.Reason);
		if (snapshot.Kind == FsdActivityKind.ErrorStopped && !string.IsNullOrWhiteSpace(reason))
		{
			parts.Add(label + "：" + reason);
		}
		else
		{
			parts.Add(label);
		}
		return L10n.Text("[深宫引路人] ", "[DDH] ") + string.Join(" · ", parts);
	}

	private static string? Clean(string? text)
	{
		if (string.IsNullOrWhiteSpace(text))
		{
			return null;
		}
		string value = text.Replace("\r", " ", StringComparison.Ordinal).Replace("\n", " ", StringComparison.Ordinal).Trim();
		if (value.Length == 0 || value.Contains(":\\", StringComparison.Ordinal) || value.Contains(":/", StringComparison.Ordinal) || value.Contains("\\\\", StringComparison.Ordinal))
		{
			return null;
		}
		return value.Length > 180 ? value.Substring(0, 180) + "…" : value;
	}
}
