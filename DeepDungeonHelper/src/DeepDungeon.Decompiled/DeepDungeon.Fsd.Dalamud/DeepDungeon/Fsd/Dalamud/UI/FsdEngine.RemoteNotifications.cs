#nullable enable
using System;
using System.Diagnostics;
using Dalamud.Bindings.ImGui;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Runtime;
using static DeepDungeon.Fsd.Dalamud.GuideTheme;

namespace DeepDungeon.Fsd.Dalamud;

internal partial class FsdEngine
{
	private readonly RemoteCredentials _remoteCredentials = new();
	private RemoteNotificationSettings Remote => _notificationSettings.Remote;
	private RemoteNotificationService? _remoteSender;
	private RemoteRun _remoteRun = new(0);
	private string _remoteDraft = "", _remoteNotice = "";
	private int _remoteDrawFrame = -10;
	private bool? _remoteStored;
	private bool _remoteReveal;
	private bool _remoteConfirmDelete;
	private static readonly string[] RemoteChannels = { "PushPlus（微信）", "Server酱 Turbo（微信）" };

	private void ResetRemoteSender()
	{
		_remoteSender?.Dispose();
		_remoteSender = null;
		_remoteStored = null;
		_remoteDraft = _remoteNotice = "";
		_remoteReveal = _remoteConfirmDelete = false;
	}

	private void UpdateRemoteReports()
	{
		if (_ddHost?.FsdActive != true) return;
		var time = _ddHost.FloorController.SessionStats.CurrentRun?.EffectiveTime ?? TimeSpan.Zero;
		if (_remoteRun.Tick(Remote, _ddHost.CompletedLoops, time) is { } kind) QueueRemote(kind);
	}

	// Called only on the framework/UI thread. Pass a sanitized immutable message to the worker.
	private void QueueRemote(RemoteEvent? kind = null, string reason = "")
	{
		if (!Remote.Enabled) return;
		try
		{
			var message = RemoteMessage.Test;
			if (kind.HasValue)
			{
				var host = _ddHost;
				var snapshot = CurrentActivitySnapshot;
				if (snapshot.SessionGeneration != _activitySessionGeneration) snapshot = default;
				string status = host?.CurrentStatusIsError == true ? host.CurrentStatus : host?.LastStatus ?? "";
				message = RemoteMessage.Create(kind.Value, host?.HarvestSnapshot("", reason),
					snapshot, _configuration.Farming.DungeonId, reason, status);
			}
			_remoteSender ??= new RemoteNotificationService(Remote.Channel, _remoteCredentials.Read);
			bool accepted = _remoteSender.Enqueue(message, test: kind == null);
			if (kind == null) _remoteNotice = accepted ? "" : "测试消息每 10 秒限一次，队列繁忙时请稍后再试。";
		}
		catch { _remoteNotice = "无法提交推送，请检查远程通知配置。"; }
	}

	private void DrawRemoteSettings()
	{
		Section("远程消息提醒");
		var s = Remote;
		void Toggle(string label, bool value, Action<bool> set)
		{
			if (!ImGui.Checkbox(label, ref value)) return;
			set(value);
			SaveNotificationSettings();
		}
		Toggle("启用远程通知", s.Enabled, v => { ResetRemoteSender(); s.Enabled = v; });
		if (!s.Enabled) return;
		_remoteDrawFrame = ImGui.GetFrameCount();
		int index = (int)s.Channel;
		ImGui.SetNextItemWidth(Em * 18);
		if (ImGui.Combo("推送渠道", ref index, RemoteChannels, RemoteChannels.Length))
		{
			ResetRemoteSender();
			s.Channel = (RemoteChannel)index;
			SaveNotificationSettings();
		}
		bool push = s.Channel == RemoteChannel.PushPlus;
		ImGui.SameLine();
		if (ImGui.SmallButton("获取密钥"))
		{
			try
			{
				Process.Start(new ProcessStartInfo(push ? "https://www.pushplus.plus/push1.html" :
					"https://sct.ftqq.com/sendkey") { UseShellExecute = true });
			}
			catch { _remoteNotice = "浏览器打开失败，请手动访问平台官方网站。"; }
		}
		_remoteStored ??= _remoteCredentials.Exists(s.Channel);
		ImGui.SameLine();
		ImGui.TextUnformatted(_remoteStored == true ? "已保存密钥" : "未配置密钥");
		ImGui.SetNextItemWidth(Em * 22);
		ImGui.InputText(push ? "Token##remote" : "SendKey##remote", ref _remoteDraft, 300,
			ImGuiInputTextFlags.NoUndoRedo | (_remoteReveal ? ImGuiInputTextFlags.None : ImGuiInputTextFlags.Password));
		ImGui.SameLine();
		ImGui.Checkbox("显示输入", ref _remoteReveal);
		if (ImGui.Button("保存密钥"))
		{
			string key = _remoteDraft.Trim();
			if (!RemoteCredentials.Valid(s.Channel, key))
				_remoteNotice = push ? "请填写 PushPlus Token。" : "请填写 SCT 开头的 Server酱 Turbo SendKey。";
			else if (!_remoteCredentials.Save(s.Channel, key))
				_remoteNotice = "无法写入 Windows 凭据管理器，未更改密钥。";
			else
			{
				ResetRemoteSender();
				_remoteNotice = "已保存到 Windows 凭据管理器。可在下方「提醒测试」发送测试消息。";
			}
		}
		ImGui.SameLine();
		if (!_remoteConfirmDelete)
		{
			if (ImGui.Button("删除本机密钥")) _remoteConfirmDelete = true;
		}
		else
		{
			if (ImGui.Button("确认删除当前渠道密钥"))
			{
				ResetRemoteSender();
				_remoteNotice = _remoteCredentials.Delete(s.Channel) ? "已清除当前渠道密钥。" : "删除失败，请检查 Windows 凭据管理器。";
			}
			ImGui.SameLine();
			if (ImGui.SmallButton("取消##remoteDelete")) _remoteConfirmDelete = false;
		}
		ImGui.TextWrapped("密钥按渠道保存在本机，保存后输入框会清空。推送由第三方提供，使用个人额度。请妥善保管密钥。");
		Toggle("探索异常停止时通知", s.ErrorStop, v => s.ErrorStop = v);
		ImGui.SameLine();
		Toggle("全部循环完成时通知", s.Completed, v => s.Completed = v);
		Toggle("角色死亡时通知", s.Death, v => s.Death = v);
		ImGui.SameLine();
		Toggle("每完成一轮探索时通知", s.EachLoop, v => s.EachLoop = v);
		Toggle("定时发送探索报告", s.Periodic, v => s.Periodic = v);
		if (s.Periodic)
		{
			ImGui.SameLine();
			int minutes = Math.Clamp(s.Minutes, 1, 1440);
			ImGui.SetNextItemWidth(Em * 8);
			if (ImGui.InputInt("分钟（有效探索时间）", ref minutes, 1, 10))
			{
				s.Minutes = Math.Clamp(minutes, 1, 1440);
				SaveNotificationSettings();
			}
		}
		if (_remoteNotice.Length != 0) ImGui.TextWrapped(_remoteNotice);
		ImGui.TextUnformatted("推送状态  " + (_remoteSender?.Status ?? "尚未发送"));
	}

	internal void ClearHiddenRemoteDraft()
	{
		if (!Remote.Enabled || _remoteDrawFrame == ImGui.GetFrameCount()) return;
		_remoteDraft = "";
		_remoteReveal = _remoteConfirmDelete = false;
	}
}
