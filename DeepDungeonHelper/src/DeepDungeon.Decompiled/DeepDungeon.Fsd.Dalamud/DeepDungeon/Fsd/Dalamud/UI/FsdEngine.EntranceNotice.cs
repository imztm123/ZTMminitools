#nullable enable
using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;
using DeepDungeon.Fsd.Runtime;
using static DeepDungeon.Fsd.Dalamud.GuideTheme;

namespace DeepDungeon.Fsd.Dalamud;

internal sealed class EntranceNotice
{
    private bool _closed;
    internal bool SaveFailed { get; private set; }

    internal bool ShouldShow(FsdSettings settings, bool opened, bool busy)
    {
        if (opened || !settings.AutoTravelToEntrance)
        {
            _closed=false;
            SaveFailed=false;
        }
        return settings.AutoTravelToEntrance && !settings.EntranceTravelNoticeAcknowledged && !_closed && !busy;
    }

    internal void Close() => _closed=true;

    internal bool Acknowledge(FsdSettings settings)
    {
        if (settings.EntranceTravelNoticeAcknowledged) return true;
        settings.EntranceTravelNoticeAcknowledged=true;
        try
        {
            settings.Save();
            SaveFailed=false;
            return true;
        }
        catch (Exception ex)
        {
            settings.EntranceTravelNoticeAcknowledged=false;
            SaveFailed=true;
            Service.Log?.Warning($"[EntranceNotice] Could not save acknowledgement ({ex.GetType().Name}).");
            return false;
        }
    }

    internal static string Confirmation => L10n.Traditional
        ? "請確認您已徹底了解此提示內容，點擊此選項下次將不會再顯示此頁面。"
        : L10n.Text("请确认您已彻底了解此提示内容，点击此选项下次将不会再显示此页面。",
            "Please make sure you understand this notice. Selecting this option hides it on future visits.");
}

internal partial class FsdEngine
{
    private EntranceNotice? _entranceNotice;
    private double _noticeFeedbackUntil;
    private Vector2 _noticeAnchor;

    private void DrawEntranceNotice(bool opened, bool busy)
    {
        var notice=_entranceNotice??=new EntranceNotice();
        if(opened || busy || !_configuration.AutoTravelToEntrance)_noticeFeedbackUntil=0;
        bool visible=notice.ShouldShow(_configuration,opened,busy);
        bool hover=false;
        var viewport=ImGui.GetMainViewport();
        if(visible)
        {
            var margin=Em*.7f;
            float width=Math.Min(Em*(L10n.English?31:26),viewport.WorkSize.X-2*margin);
            if(width<12*Em)return;
            var center=ImGui.GetWindowPos()+ImGui.GetWindowSize()*.5f;
            center.X=Math.Clamp(center.X,viewport.WorkPos.X+width*.5f,viewport.WorkPos.X+viewport.WorkSize.X-width*.5f);
            center.Y=Math.Clamp(center.Y,viewport.WorkPos.Y+.4f*viewport.WorkSize.Y,viewport.WorkPos.Y+.6f*viewport.WorkSize.Y);
            ImGui.SetNextWindowPos(center,ImGuiCond.Appearing,new Vector2(.5f));
            ImGui.SetNextWindowSize(new Vector2(width,0),ImGuiCond.Always);
            ImGui.SetNextWindowSizeConstraints(new Vector2(width,0),new Vector2(width,viewport.WorkSize.Y-2*margin));
            ImGui.SetNextWindowBgAlpha(1f);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding,new Vector2(1.12f,.94f)*Em);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding,Light?0:Em*.45f);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize,Block?2f:1.5f);
            ImGui.PushStyleColor(ImGuiCol.Border,Block?Rgb(0x36452e):Wild?Rgb(0x856133):Rgb(0x99825c));
            try
            {
                bool draw=ImGui.Begin(L10n.Text("DDH · 出行提示###DDHEntranceNotice","DDH · Entrance travel###DDHEntranceNotice"),
                    ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.NoResize |
                    ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.AlwaysAutoResize |
                    (viewport.WorkSize.Y>=25*Em && width>=25*Em ? ImGuiWindowFlags.NoScrollbar : ImGuiWindowFlags.None));
                try
                {
                    if(draw)
                    {
                        Section(L10n.Text("常规移动 · 默认","Normal travel · Default"));
                        ImGui.TextWrapped(L10n.Traditional
                            ? "由 Navex 或 vnavmesh 導航至入口。\n跨地圖時會先傳送至乙太之光，可能消耗金幣。"
                            : L10n.Text("由 Navex 或 vnavmesh 导航至入口。\n跨地图时会先使用水晶传送，可能消耗金币。",
                                "DDH uses Navex or vnavmesh to walk or fly to the entrance. Aetheryte travel between areas may cost gil."));
                        ImGui.Spacing();
                        if(EntranceTravel.SmartDiveTpSupported)
                        {
                            Section(L10n.Text("快速传送 · 可选","Quick travel · Optional"));
                            ImGui.TextWrapped(L10n.Traditional
                                ? "快速傳送可節省時間，但可能引發位置回彈、\n斷線或帳號處分。若有疑慮，建議使用常規移動。"
                                : L10n.Text("快速传送能节省时间，但可能导致位置回弹、\n掉线或账号处罚。如有顾虑，建议使用常规移动。",
                                    "Quick travel can save time, but may cause position resets, disconnects or account penalties. If unsure, use normal travel."));
                        }
                        else
                            WrapColor(MutedText,EntranceTravel.RequestsSmartDiveTp(_configuration)
                                ? L10n.Text("台服目前不支援快速傳送；既有偏好會保留，實際將使用常規移動。",
                                    "Quick travel is unavailable on TW. Your preference is kept, but normal travel will be used.")
                                : L10n.Text("当前版本仅支持常规移动。","Only normal travel is available in this build."));
                        ImGui.Spacing();
                        ImGui.Separator();
                        ImGui.Spacing();
                        bool quick=EntranceTravel.UseSmartDiveTp(_configuration);
                        bool requested=EntranceTravel.RequestsSmartDiveTp(_configuration);
                        WrapColor(quick||requested?WarningText:SuccessText,quick?
                            L10n.Text("当前选择 · 快速传送","Selected · Quick travel"):
                            requested?L10n.Text("当前选择 · 快速传送不可用，将使用常规移动","Selected · Quick travel unavailable; normal travel will be used"):
                            L10n.Text("当前选择 · 常规移动","Selected · Normal travel"));
                        WrapColor(MutedText,L10n.Traditional?"可在「設定」頁的「探索設定」調整出行方式。":
                            L10n.Text("可在「设置」页的「探索设置」调整出行方式。","Change travel mode under Run settings in Settings."));
                        if(notice.SaveFailed)WrapColor(ErrorText,L10n.Text("未能保存确认记录，请重试。","Could not save your choice. Please try again."));
                        ImGui.Spacing();
                        float button=(ImGui.GetContentRegionAvail().X-ImGui.GetStyle().ItemSpacing.X)*.5f;
                        if(Bevel("##entranceLater",L10n.Text("关闭","Close"),button))notice.Close();
                        if(ImGui.IsItemHovered())ImGui.SetTooltip(L10n.Text("仅本次关闭，下次打开主窗口时再提示。","Show again when you reopen DDH."));
                        ImGui.SameLine();
                        bool confirm=Bevel("##entranceUnderstood",L10n.Text("我知道了","Got it"),button,true);
                        hover=ImGui.IsItemHovered() || ImGui.IsItemActive();
                        _noticeAnchor=ImGui.GetItemRectMin()+new Vector2(button*.5f,-.5f*Em);
                        if(confirm && notice.Acknowledge(_configuration))_noticeFeedbackUntil=ImGui.GetTime()+3.5;
                    }
                }
                finally { ImGui.End(); }
            }
            finally { ImGui.PopStyleColor(); ImGui.PopStyleVar(3); }
        }
        bool saved=ImGui.GetTime()<_noticeFeedbackUntil;
        if(!hover && !saved)return;
        float wrap=Math.Min((L10n.English?23:19)*Em,viewport.WorkSize.X-3*Em);
        if(wrap<Em*6)return;
        var anchor=_noticeAnchor;
        anchor.X=Math.Clamp(anchor.X,viewport.WorkPos.X+wrap*.5f+Em,viewport.WorkPos.X+viewport.WorkSize.X-wrap*.5f-Em);
        ImGui.SetNextWindowPos(anchor,ImGuiCond.Always,new Vector2(.5f,1));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding,new Vector2(.88f,.65f)*Em);
        ImGui.PushStyleVar(ImGuiStyleVar.PopupBorderSize,1.5f);
        ImGui.PushStyleColor(ImGuiCol.PopupBg,Light?LightPopupBackground:Rgb(0x152a38));
        ImGui.PushStyleColor(ImGuiCol.Border,Block?Rgb(0x315230):Wild?Rgb(0x845921):Rgb(0x6ab2b1));
        try
        {
            ImGui.BeginTooltip();
            try
            {
                if(saved)ImGui.TextColored(SuccessText,L10n.Text("已确认 · 下次不再显示","Saved · Notice dismissed"));
                ImGui.PushTextWrapPos(ImGui.GetCursorPosX()+wrap);
                var text=EntranceNotice.Confirmation;
                int split=text.IndexOf('，');
                if(split<0)ImGui.TextUnformatted(text);
                else
                {
                    ImGui.TextUnformatted(text[..(split+1)]);
                    ImGui.TextUnformatted(text[(split+1)..]);
                }
                ImGui.PopTextWrapPos();
            }
            finally {ImGui.EndTooltip();}
        }
        finally {ImGui.PopStyleColor(2);ImGui.PopStyleVar(2);}
    }
}
