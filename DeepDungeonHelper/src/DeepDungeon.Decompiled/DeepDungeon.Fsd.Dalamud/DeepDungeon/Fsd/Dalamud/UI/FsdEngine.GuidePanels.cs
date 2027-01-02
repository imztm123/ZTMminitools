#nullable enable
using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Runtime;
using static DeepDungeon.Fsd.Dalamud.GuideTheme;

namespace DeepDungeon.Fsd.Dalamud;

internal partial class FsdEngine
{
    internal enum Pane
    {
        None, Hoard, Chests, Grip, Team, Summary, Strategy, Presets, Rules, Monsters, Potions, Boss, Movement,
        Height, Activity, Entrance, Appearance, Desktop, Privacy, Notices, Remote, Commands,
        FirstSteps, Audit, Issues, Logs, About
    }

    private readonly record struct Destination(Pane Id, string Zh, string En)
    {
        internal string Caption => L10n.Text(Zh,En);
    }
    private static readonly Destination[] LootPages = [
        new(Pane.Hoard,"埋藏宝藏","Hoard"), new(Pane.Chests,"宝箱与传送","Coffers & passage"),
        new(Pane.Grip,"聚魔柄兑换","Grips"), new(Pane.Team,"固定队协作","Party"), new(Pane.Summary,"探索结算","Summary")];
    private static readonly Destination[] AssistPages = [
        new(Pane.Strategy,"策略总览","Strategy"),new(Pane.Presets,"预设管理","Presets"),new(Pane.Rules,"道具规则","Item rules"),
        new(Pane.Monsters,"怪物名单","Enemy lists"),new(Pane.Potions,"恢复药与食物","Potions & food"),
        new(Pane.Boss,"手打首领走位","Boss movement"),new(Pane.Movement,"移动辅助","Movement"),
        new(Pane.Height,"高度偏移","Height offset"),new(Pane.Activity,"防挂机","Idle prevention")];
    private static readonly Destination[] SettingsPages = [
        new(Pane.Entrance,"前往入口","Entrance"),new(Pane.Appearance,"主题与语言","Appearance"),new(Pane.Desktop,"悬浮窗","Overlays"),
        new(Pane.Privacy,"截图显示","Capture & display"),
        new(Pane.Notices,"消息提醒","Notices"),new(Pane.Remote,"远程通知","Remote alerts"),new(Pane.Commands,"快捷指令","Commands")];
    private static readonly Destination[] HelpPages = [
        new(Pane.FirstSteps,"从这里开始","Start here"),new(Pane.Audit,"出发检查","Preflight"),new(Pane.Issues,"常见问题","Help"),
        new(Pane.Logs,"反馈与日志","Logs"),new(Pane.About,"开源与协议","About")];

    private static Destination[] Panels(Page p) => p switch {
        Page.Treasure => LootPages, Page.Assist => AssistPages, Page.Settings => SettingsPages, Page.Help => HelpPages, _ => [] };
    private readonly int[] _panelIndices = new int[6];
    private bool _resetScroll;
    // Only the user's real strategy switch controls availability. Hiding an
    // editor must not change the user's rules, selected page or drafts.
    internal static Pane AvailablePane(Pane requested, bool smart) =>
        smart && requested is Pane.Presets or Pane.Rules ? Pane.Strategy : requested;

    private bool CanShow(Pane requested) => requested == AvailablePane(requested,_configuration.Strategies.Smart);

    private Pane CurrentPane
    {
        get
        {
            var spans = Panels(_guidePage);
            return spans.Length == 0 ? Pane.None : spans[_panelIndices[(int)_guidePage]].Id;
        }
    }

    private void Show(Page page, Pane pane=Pane.None)
    {
        _resetScroll=true;
        _guidePage=page;
        pane=AvailablePane(pane,_configuration.Strategies.Smart);
        if (pane!=Pane.None)
        {
            var list=Panels(page);
            for(int i=0;i<list.Length;i++)
                if(list[i].Id==pane) { _panelIndices[(int)page]=i; break; }
        }
    }

    private void Jump(Page p, Pane pane, string text)
    {
        if(ImGui.Button(text)) Show(p,pane);
    }

    private void GuideBody(Action<Action<uint>> drawHeight, Action? drawPrivacy, ref bool apply)
    {
        var page=_guidePage;
        var pane=CurrentPane;
        if (!CanShow(pane))
        {
            pane=Pane.Strategy;
            Show(Page.Assist,pane);
        }
        if (page==Page.Explore || page==Page.Map)
        {
            DrawGuidePanel(page);
            if(page==Page.Map)
            {
                // A live map or a compatible detailed catalog can provide extra controls.
                // Keep them with the map; do not create an empty settings destination.
                DrawMapOptions(Map.FloorMapSource.Live,_ddHost?.AssistModeActive??false);
                Jump(Page.Assist,Pane.Strategy,L10n.Text("道具使用策略","Item strategy"));
                InlineIfFits(9*Em);
                Jump(Page.Explore,Pane.None,L10n.Text("回到计划","Back to plan"));
            }
            return;
        }
        var list=Panels(page);
        if(list.Length==0)return;
        if (ImGui.SmallButton(L10n.Text("‹ 回到探索计划","< Back to plan"))) Show(Page.Explore);
        InlineIfFits(11*Em);
        ImGui.TextColored(MutedText,GuidePlanCaption());
        ImGui.Spacing();
        if (pane==Pane.Presets)
        {
            if(ImGui.SmallButton(L10n.Text("‹ 策略总览","< Strategy"))) Show(Page.Assist,Pane.Strategy);
            InlineIfFits(12*Em);
            ImGui.TextColored(Gold,L10n.Text("预设管理与分享","Manage and share presets"));
            ImGui.BeginDisabled(ProgressionPauseLocked);
            try
            {
                DrawPresets(_configuration.Strategies);
                if(!string.IsNullOrEmpty(_strategyNotice))ImGui.TextWrapped(_strategyNotice);
            }
            finally { ImGui.EndDisabled(); }
            return;
        }
        float width=ImGui.GetContentRegionAvail().X;
        float menuW=Em*(L10n.English?10.1f:8.65f);
        bool side=width>menuW+Em*(L10n.English?32:30);
        if (side && ImGui.BeginTable("##guideColumns",2,ImGuiTableFlags.SizingStretchProp|ImGuiTableFlags.BordersInnerV))
        {
            try
            {
                ImGui.TableSetupColumn("##index",ImGuiTableColumnFlags.WidthFixed,menuW);
                ImGui.TableSetupColumn("##content",ImGuiTableColumnFlags.WidthStretch);
                ImGui.TableNextRow();
                ImGui.TableSetColumnIndex(0);
                foreach(var entry in list)
                    if(CanShow(entry.Id) && Bevel("##section"+entry.Id,entry.Caption,menuW-3,pane==entry.Id,true))Show(page,entry.Id);
                ImGui.TableSetColumnIndex(1);
                ImGui.PushTextWrapPos(ImGui.GetCursorPosX()+Math.Max(1,ImGui.GetContentRegionAvail().X));
                try { DrawPane(pane,drawHeight,drawPrivacy,ref apply); }
                finally { ImGui.PopTextWrapPos(); }
            }
            finally { ImGui.EndTable(); }
        }
        else
        {
            ImGui.SetNextItemWidth(-1);
            if(ImGui.BeginCombo("##narrowSection",list[_panelIndices[(int)page]].Caption))
            {
                try { foreach(var entry in list)if(CanShow(entry.Id) && ImGui.Selectable(entry.Caption,pane==entry.Id))Show(page,entry.Id); }
                finally { ImGui.EndCombo(); }
            }
            DrawPane(pane,drawHeight,drawPrivacy,ref apply);
        }
    }

    private void DrawPane(Pane pane, Action<Action<uint>> drawHeight, Action? drawPrivacy, ref bool apply)
    {
        bool guarded=pane is Pane.Strategy or Pane.Rules or Pane.Monsters or Pane.Potions or Pane.Movement;
        ImGui.BeginDisabled(guarded && ProgressionPauseLocked);
        try
        {
            switch(pane)
            {
                case Pane.Hoard:
                case Pane.Chests:
                    DrawFarmingOptions(pane);
                    if(pane==Pane.Hoard)
                        Jump(Page.Explore,Pane.None,L10n.Text("在探索计划选择目标宝藏","Choose a target sack in Run"));
                    break;
                case Pane.Grip: DrawGripExchange(); break;
                case Pane.Team: DrawTeamSetup(); break;
                case Pane.Summary: DrawSummarySettings(); break;
                case Pane.Strategy:
                    DrawStrategySettings(true);
                    if (CanShow(Pane.Presets))
                    {
                        Jump(Page.Assist,Pane.Presets,L10n.Text("浏览、应用与分享预设","Browse, apply and share presets"));
                        Jump(Page.Assist,Pane.Rules,L10n.Text("查看魔陶器规则","Item rules"));
                    }
                    else WrapColor(MutedText,L10n.Text("要使用自定义预设，请先关闭智能魔陶器管理。已有预设和规则会保留。",
                        "Turn off smart pomanders to use custom presets. Saved presets and rules are kept."));
                    if(!string.IsNullOrEmpty(_strategyNotice))ImGui.TextWrapped(_strategyNotice);
                    break;
                case Pane.Rules:
                    Section(L10n.Text("魔陶器与专属道具规则","Pomander and special item rules"));
                    if(_configuration.Strategies.Smart)
                    {
                        WrapColor(WarningText,L10n.Text("关闭智能管理后可编辑自定义规则，原有规则保留。","Turn off smart management to edit existing rules."));
                        Jump(Page.Assist,Pane.Strategy,L10n.Text("前往策略总览","Show strategy"));
                    }
                    else DrawRules(_configuration.Strategies);
                    break;
                case Pane.Monsters:
                    Section(L10n.Text("怪物名单","Enemy lists"));
                    DrawMonsterLists(_configuration.Strategies);
                    break;
                case Pane.Potions:
                    DrawRefreshCompanions();
                    DrawSupplySettings();
                    DrawFoodOptions();
                    break;
                case Pane.Boss: DrawBossMovementAssist(); break;
                case Pane.Movement:
                    DrawMovementOptions();
                    Jump(Page.Assist,Pane.Height,L10n.Text("检查高度偏移","Check height offset"));
                    break;
                case Pane.Height: drawHeight(DrawIcon); break;
                case Pane.Activity: DrawDutyActivity(); break;
                case Pane.Entrance:
                    DrawEntranceOptions();
                    Jump(Page.Assist,Pane.Height,L10n.Text("高度偏移","Height offset"));
                    break;
                case Pane.Appearance: apply=ThemePicker(_configuration); break;
                case Pane.Desktop: DrawDesktopOptions(); break;
                case Pane.Privacy:
                    if(drawPrivacy!=null)drawPrivacy(); else drawHeight(DrawIcon);
                DrawBackgroundRendering();
                    break;
                case Pane.Notices: DrawNotificationSettings(false); break;
                case Pane.Remote: DrawRemoteSettings(); break;
                case Pane.Commands: DrawQuickCommands(); break;
                case Pane.FirstSteps:
                    Section(L10n.Text("从这里开始","Start here"));
                    ImGui.TextWrapped(L10n.Text("先选地宫和目标，再核对存档与停止条件。快速配置可随时切回引导。","Choose a dungeon and goal, then check the save and stop conditions. Switch views at any time."));
                    if (ImGui.Button(L10n.Text("打开新手引导","Open guided setup"))) { ChooseSetup(false); _guideStep=0; Show(Page.Explore); }
                    Jump(Page.Help,Pane.Audit,L10n.Text("检查自动输出和导航","Check rotation and navigation"));
                    if(CanShow(Pane.Presets)) Jump(Page.Assist,Pane.Presets,L10n.Text("导入并应用预设","Import and apply a preset"));
                    else Jump(Page.Assist,Pane.Strategy,L10n.Text("切换道具策略","Choose item strategy"));
                    LobbyLinks();
                    Jump(Page.Assist,Pane.Boss,L10n.Text("普通层手打，仅首领自动走位","Manual floors, assisted bosses"));
                    break;
                case Pane.Audit: DrawGuideChecks(); break;
                case Pane.Issues:
                    Section(L10n.Text("常见问题","Troubleshooting"));
                    HelpTopic("选中怪物却不攻击","Target selected but not attacking","检查输出插件和非战斗主动攻击。部分插件需要手动确认。","Check your rotation and auto-pull. Some providers require manual verification.",Page.Help,Pane.Audit);
                    HelpTopic("入口 NPC 没反应","Entrance NPC not responding","先关闭其他对话，检查排队状态并移至入口 NPC 正面。仍失败请导出日志。","Close other dialogs, check queue state and move in front of the entrance NPC. Export logs if it persists.",Page.Settings,Pane.Entrance);
                    HelpTopic("还在等待队友","Waiting for party","核对队长、模式、地宫、层段和分区。需要全员到场并就绪。","Check roles, mode, dungeon, floor and instance. Everyone must be present and ready.",Page.Treasure,Pane.Team);
                    HelpTopic("导入后没生效","Imported preset not active","导入仅保存。打开个人分类，选中后点击应用。","Import saves only. Select the saved preset and apply it.",Page.Assist,Pane.Presets);
                    Jump(Page.Help,Pane.Logs,L10n.Text("反馈与日志","Report an issue"));
                    break;
                case Pane.Logs:
                    Section(L10n.Text("反馈与日志","Feedback and logs"));
                    ImGui.TextWrapped(L10n.Text("附地宫、楼层、模式、职业、异常发生时间和最后一步操作。组队时尽量附上队长和队员同一时段的完整日志。","Include dungeon, floor, mode, job, time and last action. For parties include the leader and member archives."));
                    PollRunExport();
                    ImGui.BeginDisabled(_runExport!=null);
                    if(ImGui.Button(L10n.Text("导出日志","Export logs"))) BeginRunExport(null);
                    ImGui.EndDisabled();
                    if(!string.IsNullOrEmpty(_runLogExportNotice))ImGui.TextWrapped(_runLogExportNotice);
                    DrawRunLogHistory();
                    if(ImGui.Button(L10n.Text("打开快照目录","Open snapshots"))) OpenIncidentSnapshotDirectory();
                    break;
                case Pane.About: DrawGuideHelp(); break;
            }
        }
        finally { ImGui.EndDisabled(); }
    }

    private void HelpTopic(string title,string en,string why,string whyEn,Page page,Pane pane)
    {
        if(!ImGui.CollapsingHeader(L10n.Text(title,en)))return;
        ImGui.TextWrapped(L10n.Text(why,whyEn));
        ImGui.PushID((int)pane);
        try { Jump(page,pane,L10n.Text("前往检查","Check setting")); }
        finally { ImGui.PopID(); }
    }

    private void DrawBackgroundRendering()
    {
        ImGui.Spacing();
        Section(L10n.Text("后台显示","Background display"));
        bool enabled=_configuration.PauseBackgroundRendering;
        if (ImGui.Checkbox(L10n.Text("后台暂停画面渲染","Pause background rendering"),ref enabled))
        {
            _configuration.PauseBackgroundRendering=enabled;
            _configuration.Save();
        }
        ImGui.TextWrapped(L10n.Text("切到其他应用时暂停游戏画面绘制，每 5 秒刷新一帧。切回游戏自动恢复。已开启其他插件的同类功能时，请只保留一处。",
            "Pauses game rendering while another app is active. Refreshes every 5 seconds and resumes when you return. Use only one plugin for this feature."));
        if (enabled && _backgroundRendering.Unavailable)
            WrapColor(WarningText,L10n.Text("当前客户端无法启用，已保留正常显示。","Unavailable on this client. Rendering normally."));
    }

}
