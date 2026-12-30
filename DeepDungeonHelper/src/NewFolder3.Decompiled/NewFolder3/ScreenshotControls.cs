#nullable enable
using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Runtime;

namespace NewFolder3;

internal sealed class ScreenshotControls(ScreenshotMode mode, GuideShortcuts shortcuts)
{
    private long _noticeUntil;

    internal static string Title => L10n.Text("截图模式", "Screenshot mode");
    internal static string Privacy(UiLanguage language) => language switch
    {
        UiLanguage.Traditional => "同時隱藏原生聊天框和玩家頭頂的姓名、稱號及部隊簡稱。隊伍列表、目標欄及其他外掛仍可能顯示姓名，分享前請檢查截圖。",
        UiLanguage.English => "Hides game chat, player names, titles and free company tags. Party lists, the target bar and third-party overlays may still show names. Check before sharing.",
        _ => "同时隐藏原生聊天框和玩家头顶的姓名、称号及部队简称。队伍列表、目标栏及其他插件仍可能显示姓名，分享前请检查截图。"
    };

    private string StatusText => mode.Status switch
    {
        ScreenshotStatus.Unavailable => L10n.Text("姓名板服务不可用", "Nameplate service unavailable"),
        ScreenshotStatus.Waiting => L10n.Text("正在等待姓名板刷新", "Waiting for nameplate refresh"),
        ScreenshotStatus.Refreshed => L10n.Text("已收到刷新，请核对画面", "Redraw received. Check the screen."),
        ScreenshotStatus.Restoring => L10n.Text("正在等待恢复显示", "Waiting to restore nameplates"),
        ScreenshotStatus.Check => L10n.Text("请检查姓名板和聊天框", "Check nameplates and chat."),
        _ => L10n.Text("已关闭", "Off")
    };

    internal void DrawSettings()
    {
        GuideTheme.Section(Title);
        float em = ImGui.GetFontSize();
        bool enabled = mode.Enabled;
        string label = L10n.Text("隐藏玩家姓名和聊天框", "Hide player names and chat");
        ImGui.BeginDisabled(mode.Status == ScreenshotStatus.Unavailable);
        bool changed = ImGui.Checkbox(label + "###ddhScreenshot", ref enabled);
        ImGui.EndDisabled();
        if (changed) Toggle();
        string state = StatusText;
        float gap = em * 1.25f;
        if (ImGui.GetContentRegionAvail().X >= ImGui.CalcTextSize(label).X +
            ImGui.GetFrameHeight() + ImGui.CalcTextSize(state).X + gap + em)
            ImGui.SameLine(0, gap);
        ImGui.TextColored(GuideTheme.Gold, state);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(L10n.Text("切换快捷键", "Toggle shortcut"));
        ImGui.SameLine();
        shortcuts.DrawBinding(GuideShortcut.Screenshot);
        ImGui.TextWrapped(L10n.Text("再按一次恢复。请等画面刷新后再截图。", "Press again to restore. Wait for the screen to refresh before taking a screenshot."));
        ImGui.TextWrapped(Privacy(L10n.Current));
    }

    internal void Toggle()
    {
        mode.Toggle();
        _noticeUntil = Environment.TickCount64 + 1800;
    }

    // Short, non-interactive feedback also works while the main window is closed.
    internal void DrawNotice()
    {
        if (Environment.TickCount64 >= _noticeUntil) return;
        string text = Title + "  ·  " + StatusText;
        var viewport = ImGui.GetMainViewport();
        var size = ImGui.CalcTextSize(text);
        float em = ImGui.GetFontSize();
        var p = viewport.WorkPos + new Vector2((viewport.WorkSize.X - size.X) / 2, em * 3f);
        var padding = new Vector2(em, em * .42f);
        var draw = ImGui.GetForegroundDrawList();
        float radius = GuideTheme.Block ? 0 : em * .18f;
        draw.AddRectFilled(p-padding, p+size+padding,
            GuideTheme.Block ? 0xffc3c5bf : GuideTheme.Wild ? 0xffe9debf : 0xff282235, radius);
        uint accent = ImGui.GetColorU32(GuideTheme.Gold);
        draw.AddRect(p-padding, p+size+padding, accent, radius);
        draw.AddText(p,accent,text);
    }
}
