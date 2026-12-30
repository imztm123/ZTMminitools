#nullable enable
using System;
using Dalamud.Bindings.ImGui;
using DeepDungeon.Fsd.Dalamud;

namespace NewFolder3;

internal enum GuideShortcut { None, Height, Screenshot }

internal sealed class GuideShortcuts(Configuration config)
{
    private GuideShortcut _capture, _conflict;
    private int _seen = -10, _quietUntil = -10, _dispatched = -10;
    private long _conflictUntil;

    internal static bool Bindable(ImGuiKey key) =>
        key is >= ImGuiKey.LeftArrow and <= ImGuiKey.Delete or >= ImGuiKey.Key0 and <= ImGuiKey.GraveAccent
            or >= ImGuiKey.Keypad0 and <= ImGuiKey.KeypadEqual;

    internal bool Conflicting => Bindable((ImGuiKey)config.HeightKey) && config.HeightKey == config.ScreenshotKey &&
        config.HeightModifiers == config.ScreenshotModifiers;

    private static int Modifiers()
    {
        var io = ImGui.GetIO();
        return (io.KeyCtrl ? 1 : 0) | (io.KeyShift ? 2 : 0) | (io.KeyAlt ? 4 : 0) | (io.KeySuper ? 8 : 0);
    }

    internal static string KeyLabel(ImGuiKey key, int mods)
    {
        if (!Bindable(key) || (uint)mods > 7) return L10n.Text("点击绑定", "Bind");
        string name = key.ToString();
        if (key is >= ImGuiKey.Key0 and <= ImGuiKey.Key9) name = name[3..];
        return ((mods & 1) != 0 ? "Ctrl+" : "") + ((mods & 2) != 0 ? "Shift+" : "") +
            ((mods & 4) != 0 ? "Alt+" : "") + name;
    }

    internal bool Assign(GuideShortcut slot, ImGuiKey key, int mods)
    {
        if (slot == GuideShortcut.None || (uint)mods > 7 || key != ImGuiKey.None && !Bindable(key)) return false;
        bool height = slot == GuideShortcut.Height;
        if (key == ImGuiKey.None) mods = 0;
        else if ((int)key == (height ? config.ScreenshotKey : config.HeightKey) &&
            mods == (height ? config.ScreenshotModifiers : config.HeightModifiers)) return false;
        if (height) (config.HeightKey,config.HeightModifiers) = ((int)key,mods);
        else (config.ScreenshotKey,config.ScreenshotModifiers) = ((int)key,mods);
        return true;
    }

    internal void Capture(GuideShortcut slot, int frame)
    {
        _seen = frame;
        _quietUntil = frame + 1;
        _capture = slot;
    }

    internal void DrawBinding(GuideShortcut slot)
    {
        int frame = ImGui.GetFrameCount();
        if (frame - _seen > 1) _capture = GuideShortcut.None;
        bool height = slot == GuideShortcut.Height;
        string label = _capture == slot ? L10n.Text("请按键…", "Press a key…") :
            height ? KeyLabel((ImGuiKey)config.HeightKey, config.HeightModifiers)
                : KeyLabel((ImGuiKey)config.ScreenshotKey, config.ScreenshotModifiers);
        float em = ImGui.GetFontSize();
        float width = Math.Max(em * 6, ImGui.CalcTextSize(label).X + em * 1.6f);
        if (ImGui.GetContentRegionAvail().X < width) ImGui.NewLine();
        bool clicked = GuideTheme.Bevel(height ? "##heightBind" : "##shotBind", label, width, _capture == slot);
        bool clear = ImGui.IsItemClicked(ImGuiMouseButton.Right);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(L10n.Text("支持 Ctrl、Shift、Alt 组合。Esc 取消，右键清除。",
                "Ctrl, Shift and Alt supported. Esc cancels. Right-click to clear."));
        if (clear) Save(slot, ImGuiKey.None, 0, frame);
        else if (clicked) Capture(_capture == slot ? GuideShortcut.None : slot, frame);
        else if (_capture == slot)
        {
            Capture(slot, frame);
            if (ImGui.IsKeyPressed(ImGuiKey.Escape, false)) Capture(GuideShortcut.None, frame);
            else if (!ImGui.GetIO().WantTextInput && !ImGui.IsAnyItemActive())
            {
                for (var key = ImGuiKey.LeftArrow; key <= ImGuiKey.KeypadEqual; key++)
                {
                    if (!Bindable(key) || !ImGui.IsKeyPressed(key, false)) continue;
                    if (Modifiers() <= 7 && ScreenshotMode.CanUseKeys()) Save(slot, key, Modifiers(), frame);
                    break;
                }
            }
        }
        if ((_conflict == slot && Environment.TickCount64 < _conflictUntil) || (!height && Conflicting))
        {
            ImGui.PushStyleColor(ImGuiCol.Text, GuideTheme.Gold);
            ImGui.TextWrapped(Conflicting
                ? L10n.Text("快捷键重复，已优先保留快捷偏移。请重新绑定截图模式。", "Key conflict. Quick offset takes priority. Rebind screenshot mode.")
                : L10n.Text("此组合键已被另一项占用，请换一个。", "This combination is already in use. Choose another."));
            ImGui.PopStyleColor();
        }
    }

    private void Save(GuideShortcut slot, ImGuiKey key, int mods, int frame)
    {
        Capture(GuideShortcut.None,frame);
        if (!Assign(slot,key,mods))
        {
            _conflict = slot;
            _conflictUntil = Environment.TickCount64 + 4000;
            return;
        }
        _conflict = GuideShortcut.None;
        config.Save(config.Fsd);
    }

    internal GuideShortcut Resolve(int frame, ImGuiKey key, int mods, bool pressed,
        bool gameAllows, bool textInput, bool editing)
    {
        if (!pressed || !gameAllows || textInput || editing || (uint)mods > 7 || !Bindable(key) ||
            _quietUntil >= frame || _dispatched == frame) return GuideShortcut.None;
        var action = (int)key == config.HeightKey && mods == config.HeightModifiers ? GuideShortcut.Height :
            (int)key == config.ScreenshotKey && mods == config.ScreenshotModifiers ? GuideShortcut.Screenshot : GuideShortcut.None;
        if (action != GuideShortcut.None) _dispatched = frame;
        return action;
    }

    internal GuideShortcut Poll()
    {
        int frame = ImGui.GetFrameCount();
        if (_quietUntil >= frame) return GuideShortcut.None;
        var key = (ImGuiKey)config.HeightKey;
        if (!Bindable(key) || !ImGui.IsKeyPressed(key, false))
        {
            key = (ImGuiKey)config.ScreenshotKey;
            if (!Bindable(key) || !ImGui.IsKeyPressed(key, false)) return GuideShortcut.None;
        }
        return Resolve(frame, key, Modifiers(), true, ScreenshotMode.CanUseKeys(),
            ImGui.GetIO().WantTextInput, ImGui.IsAnyItemActive());
    }
}
