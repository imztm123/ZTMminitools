// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-23.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
#nullable enable
using System;
using Dalamud.Bindings.ImGui;
using Dalamud.Game.ClientState.Conditions;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Runtime;
using static DeepDungeon.Fsd.Dalamud.GuideTheme;

namespace DeepDungeon.Fsd.Dalamud;

internal partial class FsdEngine
{
	private FsdNotificationSettings _notificationSettings = new FsdNotificationSettings();
	private Action? _saveNotificationSettings;
	private RunNotificationController? _notificationController;
	private DateTime _notificationFlashTestDueUtc;
	private bool _notificationFlashTestPending;
	private string _notificationFlashTestStatus = string.Empty;
	private readonly FsdPlayerDeathEdge _notificationDeathEdge = new FsdPlayerDeathEdge();
	private long _notificationDeathSequence;

	private void InitializeNotifications(FsdNotificationSettings? notificationSettings, Action? saveNotificationSettings)
	{
		_notificationSettings = notificationSettings ?? new FsdNotificationSettings();
		_notificationSettings.Remote ??= new();
		if (!Enum.IsDefined(_notificationSettings.Remote.Channel))
		{
			_notificationSettings.Remote.Channel = RemoteChannel.PushPlus;
			_notificationSettings.Remote.Enabled = false;
		}
		_saveNotificationSettings = saveNotificationSettings;
		_notificationController = new RunNotificationController(
			_notificationSettings,
			new FFXIVSoundPlayer(),
			new Win32WindowFlasher(),
			message => Service.Log.Warning(message));
	}

	private void DisposeNotifications()
	{
		_notificationFlashTestPending = false;
		_notificationFlashTestStatus = string.Empty;
		ResetRemoteSender();
		_notificationController?.Dispose();
		_notificationController = null;
	}

	private void OnRunStopEvent(FsdRunStopEvent stopEvent)
	{
		if (stopEvent.Kind == RunNotificationKind.None)
		{
			return;
		}
		// The inactivity notice has the last validated floor and is already queued.
        if (_remoteRun.Stop(Remote, stopEvent.Kind) is { } kind && stopEvent.Reason != "inactivity-expelled")
			QueueRemote(kind, stopEvent.Reason);
		_notificationController?.NotifyStop(stopEvent.Kind, _activitySessionGeneration);
	}

	private DeathEvidence? DamageEvidence => (_encounters as Encounter.EncounterMechanicHost)?.DamageEvidence;

    private static DeathCause? ResolveDeath(DamageHit? hit)
    {
        if (hit == null) return null;
        // Resolve on the framework thread. Some clients only ship one language.
        string? Name(uint id, bool monster, Lumina.Data.Language? language)
        {
            var game = Service.DataManager.GameData;
            return monster
                ? game.GetExcelSheet<Lumina.Excel.Sheets.BNpcName>(language)?.GetRowOrDefault(id)?.Singular.ToString()
                : game.GetExcelSheet<Lumina.Excel.Sheets.Action>(language)?.GetRowOrDefault(id)?.Name.ToString();
        }
        DeathCause? Lookup(Lumina.Data.Language? lang) => DeathEvidence.Resolve(hit,
            id => Name(id,true,lang), id => Name(id,false,lang));
        return (L10n.Traditional ? Lookup(null) : Lookup(L10n.English
            ? Lumina.Data.Language.English : Lumina.Data.Language.ChineseSimplified)) ?? Lookup(null);
    }

    private void UpdateNotificationDeathEdge()
    {
		if (!IsRunActive)
		{
			_notificationDeathEdge.Reset();
            DamageEvidence?.Reset();
			return;
		}
		if (_dutyState?.IsTransitioning == true || Service.Condition[ConditionFlag.BetweenAreas] || Service.Condition[ConditionFlag.BetweenAreas51])
        {
            DamageEvidence?.Reset();
            return;
		}
		var player = Service.LocalPlayer;
		if (player == null)
		{
			return;
		}
		bool track = Remote.Enabled && (Remote.Death || Remote.RaiseTriggered);
        if (!track) DamageEvidence?.Reset();
        var hit = track ? DamageEvidence?.Observe(player.EntityId,player.CurrentHp,player.IsDead,Environment.TickCount64) : null;
		if (!player.IsDead)
		{
			_notificationDeathEdge.Observe(isDead: false);
			_notificationController?.NotifyPlayerAlive();
			return;
		}
		if (_notificationDeathEdge.Observe(isDead: true))
		{
			_notificationDeathSequence++;
			_remoteRun.Death(Remote, _notificationDeathSequence, ResolveDeath(hit));
			_notificationController?.NotifyPlayerDeath(_activitySessionGeneration, _notificationDeathSequence);
		}
	}

	private void UpdateNotificationCountdown()
	{
		if (!_notificationFlashTestPending || DateTime.UtcNow < _notificationFlashTestDueUtc)
		{
			return;
		}
		_notificationFlashTestPending = false;
		_notificationFlashTestStatus = _notificationController?.TestFlash() ?? L10n.Text("通知已卸载。", "Notifications unloaded.");
	}

	private readonly LocalNoticeClock _notice = new();
    private void UpdateLocalNotice()
    {
        long now = Environment.TickCount64;
        if (!_notice.Due(_notificationSettings.LocalCommunityNotice, now)) return;
        var c = Service.Condition;
        bool blocked = !Service.ClientState.IsLoggedIn || Service.LocalPlayer is not { IsDead:false } || c[ConditionFlag.InCombat] ||
            c[ConditionFlag.BetweenAreas] || c[ConditionFlag.BetweenAreas51] || c[ConditionFlag.WatchingCutscene] ||
            c[ConditionFlag.WatchingCutscene78] || c[ConditionFlag.OccupiedInCutSceneEvent] ||
            c[ConditionFlag.OccupiedInQuestEvent] || c[ConditionFlag.OccupiedInEvent];
        if (!_notice.Take(now, blocked)) return;
        try { Service.Chat.Print(LocalNoticeClock.Message); }
        catch (Exception ex) { Service.Log.Warning("[DDH] Local notice failed: " + ex.GetType().Name); }
    }

    private void DrawNotificationSettings(bool includeRemote=true)
	{
		Section(L10n.Text("消息提醒", "Notifications"));
		bool notice = _notificationSettings.LocalCommunityNotice;
        if (ImGui.Checkbox(L10n.Text("本地聊天框社区公告（每 2 小时）##ddhLocalNotice", "Local community notice every 2 hours##ddhLocalNotice"), ref notice))
        {
            _notificationSettings.LocalCommunityNotice = notice;
            _notice.Due(notice, Environment.TickCount64);
            SaveNotificationSettings();
        }
		bool playSound = _notificationSettings.PlaySound;
		if (ImGui.Checkbox(L10n.Text("播放提示音##fsdNotifyPlaySound", "Play sound##fsdNotifyPlaySound"), ref playSound))
		{
			_notificationSettings.PlaySound = playSound;
			SaveNotificationSettings();
		}
		bool flashTaskbar = _notificationSettings.FlashTaskbarInBackground;
		if (ImGui.Checkbox(L10n.Text("后台运行时闪烁任务栏##fsdNotifyFlashTaskbar", "Flash taskbar in background##fsdNotifyFlashTaskbar"), ref flashTaskbar))
		{
			_notificationSettings.FlashTaskbarInBackground = flashTaskbar;
			SaveNotificationSettings();
		}
		bool notifyError = _notificationSettings.NotifyOnErrorStop;
		if (ImGui.Checkbox(L10n.Text("探索异常停止##fsdNotifyErrorStop", "Unexpected stop##fsdNotifyErrorStop"), ref notifyError))
		{
			_notificationSettings.NotifyOnErrorStop = notifyError;
			SaveNotificationSettings();
		}
		bool notifyCompleted = _notificationSettings.NotifyOnAllLoopsCompleted;
		if (ImGui.Checkbox(L10n.Text("全部循环完成##fsdNotifyAllLoops", "All loops done##fsdNotifyAllLoops"), ref notifyCompleted))
		{
			_notificationSettings.NotifyOnAllLoopsCompleted = notifyCompleted;
			SaveNotificationSettings();
		}
		bool notifyDeath = _notificationSettings.NotifyOnPlayerDeath;
		if (ImGui.Checkbox(L10n.Text("角色死亡##fsdNotifyPlayerDeath", "Death##fsdNotifyPlayerDeath"), ref notifyDeath))
		{
			_notificationSettings.NotifyOnPlayerDeath = notifyDeath;
			SaveNotificationSettings();
		}
		if (includeRemote) DrawRemoteSettings();
		if (ImGui.CollapsingHeader(L10n.Text("提醒测试##fsdNotifyTest", "Test notifications##fsdNotifyTest")))
		{
			if (ImGui.Button(L10n.Text("试听提示音##fsdNotifyTestSound", "Play sound##fsdNotifyTestSound")))
			{
				string message = L10n.Text("通知已卸载。", "Notifications unloaded.");
				if (_notificationController != null)
				{
					_notificationController.TestSound(out message);
				}
				_notificationFlashTestStatus = message;
			}
			if (ImGui.Button(L10n.Text("3 秒后测试后台闪烁##fsdNotifyTestFlash", "Flash after 3 s##fsdNotifyTestFlash")))
			{
				_notificationFlashTestPending = true;
				_notificationFlashTestDueUtc = DateTime.UtcNow.AddSeconds(3.0);
				_notificationFlashTestStatus = L10n.Text("请在 3 秒内切到其他窗口…", "Switch windows within 3 seconds…");
			}
			if (Remote.Enabled && ImGui.Button(L10n.Text("发送测试消息", "Send test message")))
			{
				if (_remoteDraft.Length > 0) _remoteNotice = L10n.Text("请先保存输入的密钥。", "Save the new key first.");
				else QueueRemote();
			}
			if (!string.IsNullOrEmpty(_notificationFlashTestStatus))
			{
				ImGui.TextUnformatted(_notificationFlashTestStatus);
			}
		}
	}

	private void SaveNotificationSettings()
	{
		try
		{
			_saveNotificationSettings?.Invoke();
		}
		catch (Exception ex)
		{
			Service.Log.Warning("[Notification] Failed to save notification settings: " + ex.Message);
		}
	}
}
