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
		if (_remoteRun.Stop(Remote, stopEvent.Kind) is { } kind)
			QueueRemote(kind, stopEvent.Reason);
		_notificationController?.NotifyStop(stopEvent.Kind, _activitySessionGeneration);
	}

	private void UpdateNotificationDeathEdge()
	{
		if (!IsRunActive)
		{
			_notificationDeathEdge.Reset();
			return;
		}
		if (_dutyState?.IsTransitioning == true || Service.Condition[ConditionFlag.BetweenAreas] || Service.Condition[ConditionFlag.BetweenAreas51])
		{
			return;
		}
		var player = Service.LocalPlayer;
		if (player == null)
		{
			return;
		}
		if (!player.IsDead)
		{
			_notificationDeathEdge.Observe(isDead: false);
			_notificationController?.NotifyPlayerAlive();
			return;
		}
		if (_notificationDeathEdge.Observe(isDead: true))
		{
			_notificationDeathSequence++;
			_remoteRun.Death(Remote, _notificationDeathSequence);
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
		_notificationFlashTestStatus = _notificationController?.TestFlash() ?? "通知已卸载。";
	}

	private void DrawNotificationSettings()
	{
		Section("消息提醒");
		bool playSound = _notificationSettings.PlaySound;
		if (ImGui.Checkbox("播放提示音##fsdNotifyPlaySound", ref playSound))
		{
			_notificationSettings.PlaySound = playSound;
			SaveNotificationSettings();
		}
		bool flashTaskbar = _notificationSettings.FlashTaskbarInBackground;
		if (ImGui.Checkbox("后台运行时闪烁任务栏##fsdNotifyFlashTaskbar", ref flashTaskbar))
		{
			_notificationSettings.FlashTaskbarInBackground = flashTaskbar;
			SaveNotificationSettings();
		}
		bool notifyError = _notificationSettings.NotifyOnErrorStop;
		if (ImGui.Checkbox("探索异常停止##fsdNotifyErrorStop", ref notifyError))
		{
			_notificationSettings.NotifyOnErrorStop = notifyError;
			SaveNotificationSettings();
		}
		bool notifyCompleted = _notificationSettings.NotifyOnAllLoopsCompleted;
		if (ImGui.Checkbox("全部循环完成##fsdNotifyAllLoops", ref notifyCompleted))
		{
			_notificationSettings.NotifyOnAllLoopsCompleted = notifyCompleted;
			SaveNotificationSettings();
		}
		bool notifyDeath = _notificationSettings.NotifyOnPlayerDeath;
		if (ImGui.Checkbox("角色死亡##fsdNotifyPlayerDeath", ref notifyDeath))
		{
			_notificationSettings.NotifyOnPlayerDeath = notifyDeath;
			SaveNotificationSettings();
		}
		DrawRemoteSettings();
		if (ImGui.CollapsingHeader("提醒测试##fsdNotifyTest"))
		{
			if (ImGui.Button("试听提示音##fsdNotifyTestSound"))
			{
				string message = "通知已卸载。";
				if (_notificationController != null)
				{
					_notificationController.TestSound(out message);
				}
				_notificationFlashTestStatus = message;
			}
			if (ImGui.Button("3 秒后测试后台闪烁##fsdNotifyTestFlash"))
			{
				_notificationFlashTestPending = true;
				_notificationFlashTestDueUtc = DateTime.UtcNow.AddSeconds(3.0);
				_notificationFlashTestStatus = "请在 3 秒内切到其他窗口…";
			}
			if (Remote.Enabled && ImGui.Button("发送测试消息"))
			{
				if (_remoteDraft.Length > 0) _remoteNotice = "请先保存输入的密钥。";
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
