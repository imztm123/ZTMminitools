#nullable enable
using System;
using Dalamud.Bindings.ImGui;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Runtime;
using static DeepDungeon.Fsd.Dalamud.GuideTheme;

namespace DeepDungeon.Fsd.Dalamud;

internal partial class FsdEngine
{
    private void DrawDutyActivity()
    {
        Section(L10n.Text("自动探索防挂机","Inactivity prevention"));
        bool enabled=_configuration.PreventDutyInactivity;
        if (ImGui.Checkbox(L10n.Text("自动探索时防挂机","Prevent inactivity during automatic runs"),ref enabled))
        {
            _configuration.PreventDutyInactivity=enabled;
            _configuration.Save();
        }
        WrapColor(MutedText,L10n.Text(
            "自动探索入本后生效，无需绑定快捷键。收到无操作预警请手动接管。确认因无操作被强退时始终停机保档。",
            "Only during automatic runs in a duty. No key binding required. Take over if warned. Removal for inactivity always stops the run and preserves the save."));
        DrawLobbySettings();
    }

    private string NotifyDutyActivity(string message) =>
        SendDutyAlert(L10n.Text("深宫无操作提醒","Duty inactivity"),message);

    private string SendDutyAlert(string title,string message)
    {
        if (!Remote.Enabled || !Remote.ErrorStop) return "disabled";
        try
        {
            if (!_remoteCredentials.Exists(Remote.Channel)) return "no-credentials";
            _remoteSender ??= new RemoteNotificationService(Remote.Channel, _remoteCredentials.Read);
            return _remoteSender.Enqueue(new RemoteMessage(title,message))
                ? "queued" : "queue-full";
        }
        catch { return "unavailable"; }
    }
}
