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
	private static string[] RemoteChannels => L10n.Labels(RemoteChannelsZh, RemoteChannelsEn);
	private static readonly string[] RemoteChannelsZh = { "PushPlus（微信）", "Server酱 Turbo（微信）", "Discord Webhook" };
	private static readonly string[] RemoteChannelsEn = { "PushPlus (WeChat)", "ServerChan Turbo (WeChat)", "Discord Webhook" };

	private void ResetRemoteSender()
	{
		_remoteSender?.Dispose();
		_remoteSender = null;
		_remoteStored = null;
		_remoteDraft = _remoteNotice = "";
		_remoteReveal = _remoteConfirmDelete = false;
	}

	private int _sentRaises;
    private void UpdateRemoteReports()
	{
		if (_ddHost?.FsdActive != true) return;
		if (_ddHost.Context?.Metrics is { } m)
        {
            if (m.Raises > _sentRaises && Remote.Enabled && Remote.RaiseTriggered) QueueRemote(RemoteEvent.Raised);
            _sentRaises = m.Raises;
            if (Remote.Enabled && Remote.ApproachingFloor && m.AboutToEnter(Remote.AlertFloor))
                QueueRemote(RemoteEvent.FloorSoon, Remote.AlertFloor.ToString());
        }
        var time = _ddHost.FloorController.SessionStats.CurrentRun?.EffectiveTime ?? TimeSpan.Zero;
		if (_remoteRun.Tick(Remote, _ddHost.CompletedLoops, time) is { } kind) QueueRemote(kind);
	}

    private void OnSummitReached(uint dungeon, int floor)
    {
        try
        {
            if (RemoteMessage.Summit(Remote, dungeon, floor) is not { } message || !_remoteCredentials.Exists(Remote.Channel)) return;
            _remoteSender ??= new RemoteNotificationService(Remote.Channel, _remoteCredentials.Read);
            _remoteSender.Enqueue(message);
        }
        catch { _remoteNotice = L10n.Text("无法提交推送，请检查远程通知配置。", "Check notification settings and retry."); }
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
					snapshot, _configuration.Farming.DungeonId, reason, status, _remoteRun.LastDeath);
			}
			_remoteSender ??= new RemoteNotificationService(Remote.Channel, _remoteCredentials.Read);
			bool accepted = _remoteSender.Enqueue(message, test: kind == null);
			if (kind == null) _remoteNotice = accepted ? "" : L10n.Text("测试消息每 10 秒限一次，队列繁忙时请稍后再试。", "Wait 10 seconds between tests. Retry later if busy.");
		}
		catch { _remoteNotice = L10n.Text("无法提交推送，请检查远程通知配置。", "Check notification settings and retry."); }
	}

	private void DrawRemoteSettings()
	{
		Section(L10n.Text("远程消息提醒", "Remote notifications"));
		var s = Remote;
		void Toggle(string label, bool value, Action<bool> set)
		{
			if (!ImGui.Checkbox(label, ref value)) return;
			set(value);
			SaveNotificationSettings();
		}
		Toggle(L10n.Text("启用远程通知", "Enable remote notifications"), s.Enabled, v => { ResetRemoteSender(); s.Enabled = v; });
		if (!s.Enabled) return;
		_remoteDrawFrame = ImGui.GetFrameCount();
		int index = (int)s.Channel;
		ImGui.SetNextItemWidth(Math.Min(ImGui.GetContentRegionAvail().X-6*Em,Em*17));
		if (ImGui.Combo(L10n.Text("推送渠道", "Service"), ref index, RemoteChannels, RemoteChannels.Length))
		{
			ResetRemoteSender();
			s.Channel = (RemoteChannel)index;
			SaveNotificationSettings();
		}
		bool discord = s.Channel == RemoteChannel.Discord;
		bool push = s.Channel == RemoteChannel.PushPlus;
		InlineIfFits(Em*6);
		if (ImGui.SmallButton(L10n.Text("获取密钥", "Get key")))
		{
			try
			{
				Process.Start(new ProcessStartInfo(discord ? "https://support.discord.com/hc/en-us/articles/228383668" : push ? "https://www.pushplus.plus/push1.html" :
					"https://sct.ftqq.com/sendkey") { UseShellExecute = true });
			}
			catch { _remoteNotice = L10n.Text("浏览器打开失败，请手动访问平台官方网站。", "Could not open browser. Visit the service website."); }
		}
		_remoteStored ??= _remoteCredentials.Exists(s.Channel);
		InlineIfFits(Em*8);
		ImGui.TextColored(_remoteStored==true?SuccessText:WarningText,_remoteStored == true ? L10n.Text("已保存密钥", "Key saved") : L10n.Text("未配置密钥", "No key"));
		ImGui.SetNextItemWidth(Math.Max(Em*6,ImGui.GetContentRegionAvail().X-(ImGui.GetContentRegionAvail().X>Em*34 ? 17 : 8)*Em));
		ImGui.InputText(discord ? "Webhook URL##remote" : push ? "Token##remote" : "SendKey##remote", ref _remoteDraft, 300,
			ImGuiInputTextFlags.NoUndoRedo | (_remoteReveal ? ImGuiInputTextFlags.None : ImGuiInputTextFlags.Password));
		InlineIfFits(Em*9);
		ImGui.Checkbox(L10n.Text("显示输入", "Show input"), ref _remoteReveal);
		if (ImGui.Button(L10n.Text("保存密钥", "Save key")))
		{
			string key = _remoteDraft.Trim();
			if (!RemoteCredentials.Valid(s.Channel, key))
				_remoteNotice = discord ? L10n.Text("请填写 discord.com 的完整 Webhook 地址。", "Enter a full discord.com webhook URL.") : push ? L10n.Text("请填写 PushPlus Token。", "Enter a PushPlus token.") : L10n.Text("请填写 SCT 开头的 Server酱 Turbo SendKey。", "Enter a ServerChan Turbo SendKey starting with SCT.");
			else if (!_remoteCredentials.Save(s.Channel, key))
				_remoteNotice = L10n.Text("无法写入 Windows 凭据管理器，未更改密钥。", "Windows Credential Manager write failed. Key unchanged.");
			else
			{
				ResetRemoteSender();
				_remoteNotice = L10n.Text("已保存到 Windows 凭据管理器。可在下方「提醒测试」发送测试消息。", "Saved in Windows Credential Manager. Send a test message below.");
			}
		}
		InlineIfFits(Em*16);
		if (!_remoteConfirmDelete)
		{
			if (Danger(L10n.Text("删除本机密钥", "Delete key"))) _remoteConfirmDelete = true;
		}
		else
		{
			if (Danger(L10n.Text("确认删除当前渠道密钥", "Confirm deletion for this service")))
			{
				ResetRemoteSender();
				_remoteNotice = _remoteCredentials.Delete(s.Channel) ? L10n.Text("已清除当前渠道密钥。", "Key removed.") : L10n.Text("删除失败，请检查 Windows 凭据管理器。", "Delete failed. Check Windows Credential Manager.");
			}
			InlineIfFits(Em*6);
			if (ImGui.SmallButton(L10n.Text("取消##remoteDelete", "Cancel##remoteDelete"))) _remoteConfirmDelete = false;
		}
		if (discord) ImGui.TextWrapped(L10n.Text("在自己的 Discord 私密频道中创建 Webhook 并粘贴完整地址。该频道所有成员均能看到通知。", "Create a webhook in a private Discord channel and paste its full URL. All members of that channel can read notifications."));
		ImGui.TextWrapped(L10n.Text("密钥按渠道保存在本机，保存后输入框会清空。推送由第三方提供，使用个人额度。请妥善保管密钥。", "Keys are stored locally per service. The input clears after saving. Third-party quotas apply. Keep keys private."));
		ImGui.Spacing();
		ImGui.Separator();
		ImGui.TextColored(Gold,L10n.Text("通知事件","Notification events"));
		int columns=ImGui.GetContentRegionAvail().X>=Em*24 ? 2 : 1;
		if (ImGui.BeginTable("##notifyEvents",columns,ImGuiTableFlags.SizingStretchSame))
		{
			try
			{
				ImGui.TableNextColumn(); Toggle(L10n.Text("探索异常停止时通知", "Unexpected stop"), s.ErrorStop, v => s.ErrorStop = v);
				ImGui.TableNextColumn(); Toggle(L10n.Text("全部循环完成时通知", "All loops complete"), s.Completed, v => s.Completed = v);
				ImGui.TableNextColumn(); Toggle(L10n.Text("角色死亡时通知", "Death"), s.Death, v => s.Death = v);
				ImGui.TableNextColumn(); Toggle(L10n.Text("触发重生时通知", "Raising activated"), s.RaiseTriggered, v => s.RaiseTriggered = v);
				ImGui.TableNextColumn(); Toggle(L10n.Text("每完成一轮探索时通知", "Each loop"), s.EachLoop, v => s.EachLoop = v);
				ImGui.TableNextColumn(); Toggle(L10n.Text("抵达顶层时通知验收", "Summit reached"), s.SummitReached, v => s.SummitReached = v);
			}
			finally { ImGui.EndTable(); }
		}
		ImGui.Separator();
        Toggle(L10n.Text("即将进入指定楼层", "Approaching floor"), s.ApproachingFloor, v => s.ApproachingFloor = v);
        if (s.ApproachingFloor)
        {
            InlineIfFits(Em*15);
            int target = s.AlertFloor;
            ImGui.SetNextItemWidth(Em * 8);
            if (ImGui.InputInt(L10n.Text("目标层", "Target floor"), ref target))
            {
                s.AlertFloor = Math.Clamp(target, 1, 200);
                SaveNotificationSettings();
            }
            WrapColor(MutedText,L10n.Text("上一层传送点开启或准备进入对应层段时通知。", "When the passage opens or entry to the selected set begins."));
        }
        Toggle(L10n.Text("定时发送探索报告", "Periodic reports"), s.Periodic, v => s.Periodic = v);
		if (s.Periodic)
		{
			InlineIfFits(Em*21);
			int minutes = Math.Clamp(s.Minutes, 1, 1440);
			ImGui.SetNextItemWidth(Em * 8);
			if (ImGui.InputInt(L10n.Text("分钟（有效探索时间）", "minutes of active time"), ref minutes, 1, 10))
			{
				s.Minutes = Math.Clamp(minutes, 1, 1440);
				SaveNotificationSettings();
			}
		}
		if (_remoteNotice.Length != 0) ImGui.TextWrapped(_remoteNotice);
		WrapColor(MutedText,L10n.Text("推送状态  ", "Delivery  ") + (_remoteSender?.Status ?? L10n.Text("尚未发送", "Not sent yet")));
	}

	internal void ClearHiddenRemoteDraft()
	{
		if (!Remote.Enabled || _remoteDrawFrame == ImGui.GetFrameCount()) return;
		_remoteDraft = "";
		_remoteReveal = _remoteConfirmDelete = false;
	}
}
