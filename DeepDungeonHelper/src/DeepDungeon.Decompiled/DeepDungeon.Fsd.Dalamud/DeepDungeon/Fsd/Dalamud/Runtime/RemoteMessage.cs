#nullable enable
using System;
using DeepDungeon.Fsd.Runtime;

namespace DeepDungeon.Fsd.Dalamud.Runtime;

internal enum RemoteEvent { Error, Complete, Death, Loop, Report, FloorSoon, Raised }

internal sealed record RemoteMessage(string Subject, string Text)
{
    internal static RemoteMessage? Summit(RemoteNotificationSettings settings, uint dungeon, int floor)
    {
        if (!settings.Enabled || !settings.SummitReached ||
            DeepDungeonFloorClassifier.Classify(dungeon, floor) != DeepDungeonFloorKind.Result) return null;
        var area = FsdEngine.ResolveActivityDungeonName(dungeon);
        return new(L10n.Text("恭喜登顶！", "Summit reached!"),
            L10n.Text($"恭喜抵达{area}第 {floor} 层！请回到游戏确认终局交互和奖励。如角色停在途中，请手动接管。",
                $"Congratulations! You've reached floor {floor} of {area}. Check the final interaction and rewards in game. Take over if movement stalls."));
    }

	internal static RemoteMessage Test => new(L10n.Text("测试消息", "Test message"), L10n.Text("远程通知测试成功。此消息由你在插件内手动触发。", "Notification test successful. Sent manually from your plugin."));

	// Never send raw status lines, arbitrary exception text, targets, names or log fragments.
	private static string StopReason(string reason, string status)
	{
		if (status.Contains("连续 60 秒无目标") || status.Contains("floor-no-progress"))
			return L10n.Text("连续 60 秒未取得有效进展", "No progress in 60 seconds");
		if (status.Contains("灯笼") || status.Contains("传送点等待超时")) return L10n.Text("传送点未就绪或未找到可用出口", "Passage unavailable or no exit found");
		if (status.Contains("恢复药")) return L10n.Text("恢复药库存不足", "Low potion supply");
		if (status.Contains("背包")) return L10n.Text("背包状态异常", "Inventory error");
		if (status.Contains("死亡") || status.Contains("全灭") || status.Contains("player died") || status.Contains("player was dead")) return L10n.Text("角色死亡或队伍全灭", "KO or party wipe");
		if (status.Contains("超时")) return L10n.Text("等待操作超时", "Operation timed out");
		return reason switch
		{
			"rotation-control-failure" => L10n.Text("自动输出控制失败", "Rotation control failed"),
			"duty-observation-incompatible" => L10n.Text("副本状态读取异常", "Duty data unavailable"),
			"start-exception" => L10n.Text("启动探索时发生异常", "Run could not start"),
			"update-exception" => L10n.Text("探索运行时发生异常", "Run failed"),
			_ => L10n.Text("探索流程异常，请查看游戏内提示", "Check the game for details")
		};
	}

	internal static RemoteMessage Create(RemoteEvent kind, HarvestRecord? record, FsdActivitySnapshot activity,
		uint dungeon, string reason = "", string status = "", DeathCause? cause = null)
	{
		int.TryParse(reason, out int targetFloor);
		string area = record?.Area ?? FsdEngine.ResolveActivityDungeonName(dungeon) ?? L10n.Text("深层迷宫", "Deep dungeon");
		string place = (L10n.English ? $"Dungeon: {area}\n" : L10n.Chinese($"探索区域：{area}\n"));
		if (kind is RemoteEvent.Complete or RemoteEvent.Loop && record != null)
			place += (L10n.English ? $"Floors: {record.Segment}\n" : L10n.Chinese($"探索层段：{record.Segment}\n"));
		else if (activity.HasValidFloor && activity.Floor is > 0)
			place += (L10n.English ? $"Floor: {activity.Floor}\n" : L10n.Chinese($"当前楼层：第 {activity.Floor} 层\n"));
		string stats = record == null ? "" :
			(L10n.English ? $"Loops: {record.Loops}\nActive time: {record.Clock}\nHoards: {record.Found}\nSkipped: {record.Skipped}\n" : L10n.Chinese($"完成循环：{record.Loops} 轮\n有效时长：{record.Clock}\n获得宝藏：{record.Found} 个\n跳过宝藏：{record.Skipped} 个\n")) +
			(record.Rate == "--" ? "" : (L10n.English ? $"Rate: {record.Rate}/h\n" : L10n.Chinese($"平均效率：{record.Rate} 个/小时\n")));
		return kind switch
		{
			RemoteEvent.Error => new(L10n.Text("需要你的帮助", "Help needed"), place + (L10n.English ? $"Reason: {StopReason(reason, status)}\n" : L10n.Chinese($"停止原因：{StopReason(reason, status)}\n")) + stats + L10n.Text("探索已停止，请及时检查。", "Run stopped. Check the game.")),
			RemoteEvent.Complete => new(L10n.Text("探索完成", "Run complete"), place + stats + L10n.Text("愿你此行满载而归。", "May you return laden with treasure.")),
			RemoteEvent.FloorSoon => new(L10n.Text("即将进入指定楼层", "Approaching floor"), place + stats + (targetFloor is >= 1 and <= 200 ? (L10n.English ? $"Next floor: {targetFloor}" : L10n.Chinese($"即将进入第 {targetFloor} 层")) : "")),
            RemoteEvent.Raised => new(L10n.Text("触发重生", "Raising activated"), place + stats + DeathCause.Line(cause) + L10n.Text("角色已重生，请留意后续探索。", "Your character has revived. Keep an eye on the run.")),
            RemoteEvent.Death => new(L10n.Text("角色死亡", "KO"), place + stats + DeathCause.Line(cause) + L10n.Text("请检查角色状态。", "Check your character.")),
			RemoteEvent.Loop => new(L10n.Text("本轮探索完成", "Loop complete"), (place + stats).TrimEnd()),
			_ => new(L10n.Text("探索简报", "Run report"), (place + (L10n.English ? $"Action: {FsdActivityPresenter.Label(activity)}\n" : L10n.Chinese($"当前动作：{FsdActivityPresenter.Label(activity)}\n")) + stats).TrimEnd())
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
			return s.ErrorStop ? RemoteEvent.Error : _pendingDeath && s.Death ? RemoteEvent.Death : null;
		if (s.Completed) return RemoteEvent.Complete;
		return s.EachLoop ? RemoteEvent.Loop : null;
	}

	internal DeathCause? LastDeath { get; private set; }

	internal void Death(RemoteNotificationSettings s, long sequence, DeathCause? cause = null)
	{
		if (_stopped || sequence <= _death) return;
		_death = sequence;
		LastDeath = cause;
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
