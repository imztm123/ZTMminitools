#nullable enable
using System;
using DeepDungeon.Fsd.Runtime;

namespace DeepDungeon.Fsd.Dalamud.Runtime;

internal enum RemoteEvent { Error, Complete, Death, Loop, Report }

internal sealed record RemoteMessage(string Subject, string Text)
{
	internal static readonly RemoteMessage Test = new("测试消息", "远程通知测试成功。此消息由你在插件内手动触发。");

	// Never send raw status lines, arbitrary exception text, targets, names or log fragments.
	private static string StopReason(string reason, string status)
	{
		if (status.Contains("连续 60 秒无目标") || status.Contains("floor-no-progress"))
			return "连续 60 秒未取得有效进展";
		if (status.Contains("灯笼") || status.Contains("传送点等待超时")) return "传送点未就绪或未找到可用出口";
		if (status.Contains("恢复药")) return "恢复药库存不足";
		if (status.Contains("背包")) return "背包状态异常";
		if (status.Contains("死亡") || status.Contains("全灭") || status.Contains("player died") || status.Contains("player was dead")) return "角色死亡或队伍全灭";
		if (status.Contains("超时")) return "等待操作超时";
		return reason switch
		{
			"rotation-control-failure" => "自动输出控制失败",
			"duty-observation-incompatible" => "副本状态读取异常",
			"start-exception" => "启动探索时发生异常",
			"update-exception" => "探索运行时发生异常",
			_ => "探索流程异常，请查看游戏内提示"
		};
	}

	internal static RemoteMessage Create(RemoteEvent kind, HarvestRecord? record, FsdActivitySnapshot activity,
		uint dungeon, string reason = "", string status = "")
	{
		string area = record?.Area ?? FsdEngine.ResolveActivityDungeonName(dungeon) ?? "深层迷宫";
		string place = $"探索区域：{area}\n";
		if (kind is RemoteEvent.Complete or RemoteEvent.Loop && record != null)
			place += $"探索层段：{record.Segment}\n";
		else if (activity.HasValidFloor && activity.Floor is > 0)
			place += $"当前楼层：第 {activity.Floor} 层\n";
		string stats = record == null ? "" :
			$"完成循环：{record.Loops} 轮\n有效时长：{record.Clock}\n获得宝藏：{record.Found} 个\n跳过宝藏：{record.Skipped} 个\n" +
			(record.Rate == "--" ? "" : $"平均效率：{record.Rate} 个/小时\n");
		return kind switch
		{
			RemoteEvent.Error => new("需要你的帮助", place + $"停止原因：{StopReason(reason, status)}\n" + stats + "探索已停止，请及时检查。"),
			RemoteEvent.Complete => new("探索完成", place + stats + "愿你此行满载而归。"),
			RemoteEvent.Death => new("角色死亡", place + stats + "请检查角色状态。"),
			RemoteEvent.Loop => new("本轮探索完成", (place + stats).TrimEnd()),
			_ => new("探索简报", (place + $"当前动作：{FsdActivityPresenter.Label(activity)}\n" + stats).TrimEnd())
		};
	}
}

// One instance per run. Local sound and remote delivery have independent preferences and deduplication.
internal sealed class RemoteRun(int completed)
{
	private int _loops = completed;
	private long _death;
	private bool _stopped, _pendingDeath;
	private TimeSpan? _next;
	private int _minutes;

	internal RemoteEvent? Stop(RemoteNotificationSettings s, RunNotificationKind kind)
	{
		if (_stopped || kind is not (RunNotificationKind.ErrorStopped or RunNotificationKind.AllLoopsCompleted)) return null;
		_stopped = true;
		if (!s.Enabled) return null;
		if (kind == RunNotificationKind.ErrorStopped)
			return s.ErrorStop ? RemoteEvent.Error : _pendingDeath ? RemoteEvent.Death : null;
		if (s.Completed) return RemoteEvent.Complete;
		return s.EachLoop ? RemoteEvent.Loop : null;
	}

	internal void Death(RemoteNotificationSettings s, long sequence)
	{
		if (_stopped || sequence <= _death) return;
		_death = sequence;
		_pendingDeath = s.Enabled && s.Death;
	}

	internal RemoteEvent? Tick(RemoteNotificationSettings s, int loops, TimeSpan elapsed)
	{
		if (_stopped) return null;
		bool loop = loops > _loops && s.Enabled && s.EachLoop;
		_loops = Math.Max(_loops, loops);
		bool report = false;
		int minutes = Math.Clamp(s.Minutes, 1, 1440);
		if (!s.Enabled || !s.Periodic) _next = null;
		else
		{
			if (_next == null || minutes != _minutes)
			{
				_minutes = minutes;
				_next = elapsed + TimeSpan.FromMinutes(minutes);
			}
			if (elapsed >= _next)
			{
				report = true;
				_next = elapsed + TimeSpan.FromMinutes(minutes);
			}
		}
		// Let a fatal stop on the same frame take precedence over a separate death alert.
		if (_pendingDeath)
		{
			_pendingDeath = false;
			if (s.Enabled && s.Death) return RemoteEvent.Death;
		}
		return loop ? RemoteEvent.Loop : report ? RemoteEvent.Report : null;
	}
}
