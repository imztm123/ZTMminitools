#nullable enable
using System;
using Dalamud.Bindings.ImGui;
using DeepDungeon.Fsd.Dalamud.Runtime.Lobby;
using static DeepDungeon.Fsd.Dalamud.GuideTheme;

namespace DeepDungeon.Fsd.Dalamud;

internal partial class FsdEngine
{
    private string _loginDraft="";
    private bool _editLogin;
    private bool _saveLobbyError;
    private static string GuardTitle => L10n.Text("大厅错误保护","Lobby error protection");
    private static string LoginTitle => L10n.Traditional ? "自動登入" : L10n.Text("自动登录","Auto-login");
    private bool LoginConfigured => LoginCharacter.TryRead(_configuration.LobbyCharacterId,out _);

    private static LoginCharacter CurrentLoginCharacter()
    {
        if (Service.ClientState?.IsLoggedIn!=true || Service.LocalPlayer==null ||
            Service.PlayerState is not {IsLoaded:true} player) return default;
        return new(player.ContentId,(ushort)player.CurrentWorld.RowId);
    }

    private void ChangeLogin(bool protect,bool enabled,string? value)
    {
        var c=_configuration;
        var old=(c.KeepClientOnLobbyError,c.AutoLoginOnTitle,c.LobbyCharacterId);
        c.KeepClientOnLobbyError=protect;
        c.LobbyCharacterId=value??"";
        c.AutoLoginOnTitle=enabled && LoginCharacter.TryRead(value,out _);
        try
        {
            c.Save();
            _saveLobbyError=false;
            _editLogin=false;
            _loginDraft="";
        }
        catch
        {
            (c.KeepClientOnLobbyError,c.AutoLoginOnTitle,c.LobbyCharacterId)=old;
            _saveLobbyError=true;
        }
    }

    private string LobbyGuardState => !_configuration.KeepClientOnLobbyError ? L10n.Text("未开启","Off") :
        _lobbyAssistant?.GuardFailed==true ? L10n.Text("此客户端不可用","Unavailable") :
        _lobbyAssistant?.GuardReady==true ? L10n.Text("已开启","On") : L10n.Text("正在检查","Checking");
    private string LobbyLoginState => !LoginConfigured ? L10n.Text("未配置","Not set") :
        !_configuration.AutoLoginOnTitle ? L10n.Text("未开启","Off") :
        _lobbyAssistant?.LoginFault==true ? L10n.Text("需手动检查","Check manually") : L10n.Text("已开启","On");

    private void LobbyLinks()
    {
        ImGui.Spacing();
        ImGui.TextColored(MutedText,L10n.Text("掉线重连 · 可选","Reconnect · optional"));
        string guard=GuardTitle+" · "+LobbyGuardState, login=LoginTitle+" · "+LobbyLoginState;
        if (ImGui.SmallButton(guard+"###goLobbyGuard")) OpenLobbySetting(GuardTitle);
        if (NextItemFits(TextW(login)+Em*1.7f)) ImGui.SameLine();
        if (ImGui.SmallButton(login+"###goLobbyLogin")) OpenLobbySetting(LoginTitle);
        if (!_configuration.AutoLoginOnTitle || !LoginConfigured || !_configuration.KeepClientOnLobbyError)
            WrapColor(MutedText,L10n.Text("需要重连时，请开启保护并指定登录角色。可跳过。","To reconnect, enable protection and select a character. You can skip this."));
    }

    private void OpenLobbySetting(string section)
    {
        Show(Page.Assist,Pane.Activity);
        ScrollToSection=section;
    }

    private void DrawLobbySettings()
    {
        var c=_configuration;
        Section(GuardTitle);
        bool protect=c.KeepClientOnLobbyError;
        if(ImGui.Checkbox(L10n.Text("防止大厅连接错误关闭游戏","Keep the game open on lobby errors"),ref protect))
            ChangeLogin(protect,c.AutoLoginOnTitle,c.LobbyCharacterId);
        WrapColor(MutedText,L10n.Text("遇到支持的大厅连接错误时返回标题页。维护、账号验证和版本更新仍需手动处理。",
            "Return to the title screen on supported connection errors. Maintenance, sign-in and updates still need your attention."));
        if (c.KeepClientOnLobbyError && _lobbyAssistant?.GuardFailed==true)
            WrapColor(WarningText,L10n.Text("无法确认此客户端的大厅接口，已保留游戏原有行为。","The lobby handler is unavailable. The client will handle errors normally."));

        Section(LoginTitle);
        bool configured=LoginCharacter.TryRead(c.LobbyCharacterId,out var current);
        bool auto=c.AutoLoginOnTitle && configured;
        ImGui.BeginDisabled(!configured);
        if (ImGui.Checkbox(L10n.Traditional ? "啟動或斷線後登入指定角色" : L10n.Text("启动或掉线后登录指定角色","Log in on startup or after disconnect"),ref auto))
            ChangeLogin(c.KeepClientOnLobbyError,auto,c.LobbyCharacterId);
        ImGui.EndDisabled();
        if (configured)
            WrapColor(SuccessText,L10n.Text($"已绑定角色 · ID 尾号 {current.Id%10000:0000}",$"Linked character · ID ending in {current.Id%10000:0000}"));
        else WrapColor(MutedText,L10n.Traditional ? "先選擇角色，再開啟自動登入。" : L10n.Text("先选择角色，再开启自动登录。","Choose a character to enable auto-login."));
        var player=CurrentLoginCharacter();
        ImGui.BeginDisabled(!player.Valid);
        if (ImGui.Button(L10n.Text("使用当前角色","Use this character")))
            ChangeLogin(c.KeepClientOnLobbyError,c.AutoLoginOnTitle && current.Id==player.Id,player.Format());
        ImGui.EndDisabled();
        InlineIfFits(10*Em);
        if (ImGui.Button(L10n.Text("手填角色 ID","Enter ID")))
        {
            _editLogin=!_editLogin;
            _loginDraft="";
        }
        if (configured)
        {
            InlineIfFits(8*Em);
            if (ImGui.SmallButton(L10n.Text("解除绑定","Unlink")))
                ChangeLogin(c.KeepClientOnLobbyError,false,"");
        }
        if (_editLogin)
        {
            ImGui.Spacing();
            WrapColor(MutedText,L10n.Text("输入角色数字 ID（Content ID）。可在末尾加 @世界编号。请勿输入密码。",
                "Enter the numeric Content ID. Optionally append @worldID. Never enter a password."));
            ImGui.SetNextItemWidth(Math.Min(Em*20,ImGui.GetContentRegionAvail().X));
            ImGui.InputText("##ddhLoginCharacter",ref _loginDraft,26,ImGuiInputTextFlags.CharsNoBlank | ImGuiInputTextFlags.Password);
            bool valid=LoginCharacter.TryRead(_loginDraft,out var target);
            if (valid) WrapColor(MutedText,L10n.Text($"待绑定 · ID 尾号 {target.Id%10000:0000}",$"New ID ending in {target.Id%10000:0000}"));
            else if (_loginDraft.Length>0) WrapColor(WarningText,L10n.Text("请检查数字 ID 和世界编号。","Check the numeric ID and world number."));
            ImGui.BeginDisabled(!valid);
            if (ImGui.Button(L10n.Text("保存角色","Save character")))
                ChangeLogin(c.KeepClientOnLobbyError,c.AutoLoginOnTitle && current.Id==target.Id,target.Format());
            ImGui.EndDisabled();
            InlineIfFits(6*Em);
            if (ImGui.SmallButton(L10n.Text("取消","Cancel"))) { _loginDraft=""; _editLogin=false; }
        }
        if (_saveLobbyError) WrapColor(ErrorText,L10n.Text("保存失败，已保留原设置。","Save failed. Previous settings retained."));
        if (c.AutoLoginOnTitle && _lobbyAssistant?.LoginFault==true)
            WrapColor(WarningText,L10n.Text("登录界面读取失败。请手动登录，再检查版本。","The lobby is unavailable. Log in manually and check your version."));
        ImGui.Spacing();
        WrapColor(MutedText,L10n.Traditional ? "主動登出後不會自動登入。排隊時保留順位，斷線後重試。僅登入角色，不會新開探索。" : L10n.Text("主动退出角色后不自动登录。正常排队会继续等待，排队断线会重试。仅重登角色，不会新开探索。",
            "Logging out manually stops auto-login. Your queue is left intact. A lost connection triggers a retry. Logging in does not start a run."));
        WrapColor(MutedText,L10n.Text("仅使用当前游戏会话。请不要同时开启 DR 或其他插件的同类功能。",
            "Uses your existing game session. Avoid running the same features in DR or other plugins."));
    }
}
