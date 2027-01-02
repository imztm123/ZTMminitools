#nullable enable
using System;
using System.IO;
using System.Numerics;
using System.Text.Json;
using Dalamud.Bindings.ImGui;
using DeepDungeon.Fsd.Runtime;
using DeepDungeon.Fsd.Core;
using static DeepDungeon.Fsd.Dalamud.GuideTheme;

namespace DeepDungeon.Fsd.Dalamud;

internal partial class FsdEngine
{
    private readonly string _reportConfigDirectory;
    private bool _reportRequested = true;
    private long _reportUntil, _reportReadAt;
    private FsdRotationProvider _reportProvider;
    private bool? _proactiveSaved;

    private void RequestStartupReport() => _reportRequested = true;

    // Only read the observed schema we can identify. Rotation running and
    // enabling out-of-combat pulls are separate settings.
    internal static bool? ReadSavedProactive(FsdRotationProvider provider, string configDirectory)
    {
        if (provider != FsdRotationProvider.AEAssist4) return null;
        try
        {
            var parent = Directory.GetParent(Path.TrimEndingDirectorySeparator(configDirectory));
            if (parent == null) return null;
            using var stream = new FileStream(Path.Combine(parent.FullName, "AEAssist4.json"),
                FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length is <= 0 or > 1048576) return null;
            using var doc = JsonDocument.Parse(stream);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("CombatRoutine", out var routine) && routine.ValueKind == JsonValueKind.Object &&
                routine.TryGetProperty("ProactiveAttackEnabled", out var value) &&
                value.ValueKind is JsonValueKind.True or JsonValueKind.False) return value.GetBoolean();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException) { }
        return null;
    }

    internal void DrawStartupReport(bool automatic, bool partyDisabled, bool grounded, float offset)
    {
        var now = Environment.TickCount64;
        if (!_reportRequested && now >= _reportUntil) return;
        if (Service.LocalPlayer == null) return;
        bool opening = _reportRequested;
        if (opening)
        {
            _reportRequested = false;
            _reportUntil = now + 25000;
        }
        RefreshCompanions(opening);
        var provider = _configuration.Rotation.Provider;
        bool? loaded = _companionCheckFailed || provider == FsdRotationProvider.Custom
            ? null : IsRotationProviderLoaded(provider);
        if (opening || _reportProvider != provider || now >= _reportReadAt)
        {
            _reportReadAt = now + 2500;
            _reportProvider = provider;
            _proactiveSaved = loaded == true ? ReadSavedProactive(provider, _reportConfigDirectory) : null;
        }
        using var colours = new GuideTheme.ColorScope();
        using var theme = new GuideTheme.Scope();
        var viewport = ImGui.GetMainViewport();
        ImGui.SetNextWindowPos(viewport.WorkPos + new Vector2(viewport.WorkSize.X - Em, 3*Em),
            ImGuiCond.Appearing, new Vector2(1,0));
        ImGui.SetNextWindowSize(new Vector2(Math.Min(27*Em,viewport.WorkSize.X-2*Em),0),ImGuiCond.Always);
        ImGui.SetNextWindowSizeConstraints(new Vector2(0, 5*Em), new Vector2(viewport.WorkSize.X,Math.Max(5*Em,viewport.WorkSize.Y-5*Em)));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding,new Vector2(1.1f,.8f)*Em);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding,Light ? 0 : Em*.5f);
        bool open = true;
        bool visible = ImGui.Begin(L10n.Text("DDH · 审查报告###DDHSetupCheck","DDH · Setup review###DDHSetupCheck"),
            ref open,ImGuiWindowFlags.NoResize | ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoSavedSettings |
            ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.AlwaysAutoResize);
        try
        {
            if (!visible || !open) return;
            if (ImGui.IsWindowHovered()) _reportUntil = Math.Max(_reportUntil,now+5000);
            string yes = L10n.Text("已开启","On"), no = L10n.Text("未开启","Off");
            string unknown = L10n.Text("需手动确认","Check manually");
            string plugin = L10n.Text("已加载","Loaded"), missing = L10n.Text("未加载","Not loaded");
            bool? proactive = loaded == true ? _proactiveSaved : null;
            bool active = automatic && !partyDisabled && !grounded;
            bool dynamicOffset = _configuration.FlexibleDynamicOffsetEnabled;
            Section(L10n.Text("出发前检查","Before exploring"));
            if (ImGui.BeginTable("##setupChecks",2,ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.BordersInnerH | ImGuiTableFlags.RowBg))
            {
                ImGui.TableSetupColumn("##key",ImGuiTableColumnFlags.WidthStretch,1.2f);
                ImGui.TableSetupColumn("##value",ImGuiTableColumnFlags.WidthStretch,1f);
                void Row(string label,string value,bool? ok)
                {
                    ImGui.TableNextRow();
                    ImGui.TableSetColumnIndex(0);
                    ImGui.TextWrapped(label);
                    ImGui.TableSetColumnIndex(1);
                    var tone=ok==true ? SuccessText : ok==false ? ErrorText : MutedText;
                var p=ImGui.GetCursorScreenPos()+new Vector2(.32f,.5f)*Em;
                if (Block) ImGui.GetWindowDrawList().AddRectFilled(p-new Vector2(.19f*Em),p+new Vector2(.19f*Em),Tone(tone));
                else ImGui.GetWindowDrawList().AddCircleFilled(p,.19f*Em,Tone(tone),8);
                ImGui.SetCursorPosX(ImGui.GetCursorPosX()+Em);
                ImGui.PushStyleColor(ImGuiCol.Text,tone);
                    ImGui.TextWrapped(value);
                    ImGui.PopStyleColor();
                }
                bool? palantir = _companionCheckFailed ? null : _palantirLoaded;
                Row("Palantir",palantir == null ? unknown : palantir.Value ? plugin : missing,palantir);
                bool invalid = !string.IsNullOrEmpty(_rotationPreflightError) && !_companionCheckFailed;
                Row(ProviderName(provider),loaded == false ? missing : invalid ? L10n.Text("检查配置或接口","Check setup / IPC") :
                    loaded == true ? plugin : unknown,invalid ? false : loaded);
                Row(L10n.Text("非战斗时主动攻击","Out-of-combat pulls"),proactive.HasValue ?
                    (proactive.Value ? yes : no)+L10n.Text("（配置）"," (saved)") : unknown,proactive);
                Row(L10n.Text("自动偏移","Auto offset"), grounded ? L10n.Text("当前职责留地面","Grounded by role") :
                    !automatic ? no : partyDisabled ? L10n.Text("组队时关闭","Off in party") : yes,grounded ? null : active);
                Row(L10n.Text("灵活动态偏移","Dynamic offset"),!dynamicOffset ? no : active ? yes :
                    L10n.Text("暂不生效","Inactive"),active && dynamicOffset ? true : null);
                Row(GuardTitle,LobbyGuardState,_configuration.KeepClientOnLobbyError && _lobbyAssistant?.GuardReady==true ? true : null);
                Row(LoginTitle,LobbyLoginState,_configuration.AutoLoginOnTitle && LoginConfigured && _lobbyAssistant?.LoginFault!=true ? true : null);
                Row(L10n.Text("当前实际偏移","Current offset"),$"{offset:0.0} m",null);
                ImGui.EndTable();
            }
            if (!_configuration.KeepClientOnLobbyError || !_configuration.AutoLoginOnTitle || !LoginConfigured)
                ImGui.TextWrapped(L10n.Text("掉线重连可选。前往「辅助 > 防挂机」开启保护并绑定登录角色。","Optional reconnect. Set up protection and auto-login in Assist > Idle prevention."));
            if (!active || !dynamicOffset || (offset == 0 && _currentDeepDungeonState.FloorKind == DeepDungeonFloorKind.Mob))
                ImGui.TextWrapped(L10n.Text("未使用偏移时可能踩到陷阱。请在「辅助 > 高度偏移」检查，U 宫建议同时开启两项。","Without an offset you may trigger traps. Check Assist > Height offset. Enable both options for Orthos."));
            if (proactive != true)
                ImGui.TextWrapped(L10n.Text("请在 ACR 中确认已开启非战斗时主动攻击，否则可能选中怪物却不出手。","Enable out-of-combat pulls in your rotation plugin or you may target enemies without attacking."));
            ImGui.TextWrapped(FsdStartupPolicy.CastMovementCheck);
            Section(L10n.Text("移动建议","Movement tips"));
            ImGui.TextWrapped(L10n.Text("可按需开启强制移动和防击退。担心超时可适当提高移速，建议单开一个存档，逐步测试当前环境能稳定使用的最高移速。","Use forced movement and knockback prevention as needed. If time is tight, test speed increases gradually on a separate save to find your highest stable speed."));
            Section(L10n.Text("推荐搭配","Recommended plugins"));
        ImGui.TextWrapped(L10n.Text("推荐导航：Navex，轻量高效。","Navigation: Navex for lightweight routing."));
        ImGui.TextWrapped(L10n.Text("推荐自动输出：AE4，特化防溅射。","Rotation: AE4 for splash damage avoidance."));
        if (Bevel("##reviewDone",L10n.Text("知道了","Dismiss"),ImGui.GetContentRegionAvail().X,true)) open = false;
        }
        finally
        {
            ImGui.End();
            ImGui.PopStyleVar(2);
            if (!open) _reportUntil = 0;
        }
    }
}
