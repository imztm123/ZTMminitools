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
			FsdActivityKind.Unknown => "未知状态",
			FsdActivityKind.Standby => "待命中",
			FsdActivityKind.Completed => "探索完成",
			FsdActivityKind.ErrorStopped => "异常停止",
			FsdActivityKind.Paused => "暂停",
			FsdActivityKind.LeavingDuty => "退出副本",
			FsdActivityKind.DeletingSave => "清理存档",
			FsdActivityKind.Transitioning => "过图中",
			FsdActivityKind.ObservingUnavailable => "确认副本状态",
			FsdActivityKind.ApproachingEntry => "前往入口",
			FsdActivityKind.ReadingSave => "读取存档",
			FsdActivityKind.CreatingSave => "创建存档",
			FsdActivityKind.EnteringDungeon => "正在进入深宫",
			FsdActivityKind.ConfirmingFloor => "确认楼层",
			FsdActivityKind.WaitingIntuition => "等待感知回报",
			FsdActivityKind.SearchingHoard => "寻找宝藏",
			FsdActivityKind.MovingToHoard => "前往宝藏",
			FsdActivityKind.AdjustingChestPosition => "调整开箱位置",
			FsdActivityKind.ConfirmingChestConditions => "确认开箱条件",
			FsdActivityKind.WaitingChestResult => "等待开箱结果",
			FsdActivityKind.OpeningNormalChest => "开启普通宝箱",
			FsdActivityKind.ClearingMonsters => "清理怪物",
			FsdActivityKind.InCombat => "战斗中",
			FsdActivityKind.BossCombat => "挑战首领",
			FsdActivityKind.WaitingForLamp => "等待传送点就绪",
			FsdActivityKind.WaitingForParty => "等待队友集合",
			FsdActivityKind.WaitingForUnlock => "等待队员激活传送点",
			FsdActivityKind.MovingToPassage => "前往传送门",
			FsdActivityKind.Replanning => "重新规划",
			_ => "未知状态"
		};
	}

	internal static FsdActivityTone Tone(in FsdActivitySnapshot snapshot)
	{
		return snapshot.Kind switch
		{
			FsdActivityKind.ErrorStopped => FsdActivityTone.Error,
			FsdActivityKind.Paused or FsdActivityKind.LeavingDuty or FsdActivityKind.DeletingSave or FsdActivityKind.Transitioning or FsdActivityKind.ObservingUnavailable or FsdActivityKind.WaitingIntuition or FsdActivityKind.ConfirmingChestConditions or FsdActivityKind.WaitingChestResult or FsdActivityKind.Replanning or FsdActivityKind.WaitingForParty or FsdActivityKind.WaitingForUnlock or FsdActivityKind.WaitingForLamp => FsdActivityTone.Waiting,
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
			lines.Add($"第 {snapshot.Floor.Value} 层");
		}
		lines.Add("状态：" + Label(in snapshot));
		string? target = Clean(snapshot.TargetKind);
		if (!string.IsNullOrWhiteSpace(target))
		{
			lines.Add("目标：" + target);
		}
		if (snapshot.Distance.HasValue)
		{
			lines.Add("距离：" + snapshot.Distance.Value.ToString("0.0", CultureInfo.InvariantCulture) + " 米");
		}
		if (snapshot.Attempts.HasValue)
		{
			lines.Add("尝试：" + snapshot.Attempts.Value + " 次");
		}
		if (snapshot.WaitSeconds.HasValue)
		{
			lines.Add("等待：" + snapshot.WaitSeconds.Value.ToString("0.0", CultureInfo.InvariantCulture) + " 秒");
		}
		string? reason = Clean(snapshot.Reason);
		if (!string.IsNullOrWhiteSpace(reason))
		{
			lines.Add("原因：" + reason);
		}
		return string.Join("\n", lines);
	}

	internal static string StatusLine(in FsdActivitySnapshot snapshot)
	{
		string label = Label(in snapshot);
		if (snapshot.Kind == FsdActivityKind.Standby && !snapshot.HasValidFloor)
		{
			return "[深宫引路人] 待命中 · 当前不在深宫内";
		}
		List<string> parts = new List<string>();
		string? dungeon = Clean(snapshot.DungeonName);
		if (!string.IsNullOrWhiteSpace(dungeon))
		{
			parts.Add(dungeon);
		}
		if (snapshot.HasValidFloor && snapshot.Floor.HasValue)
		{
			parts.Add($"第 {snapshot.Floor.Value} 层");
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
		return "[深宫引路人] " + string.Join(" · ", parts);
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
