#nullable enable
using System;
using Dalamud.Bindings.ImGui;
using DeepDungeon.Fsd.Dalamud;

namespace NewFolder3;

internal enum GuideShortcut { None, Height, Screenshot }

internal sealed partial class GuideShortcuts(Configuration config)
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
        if (_capture!=slot){ _edge=ImGuiKey.None; _sampling=false; }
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
            ImGui.SetTooltip(L10n.Text("支持字母、数字、F1–F12 等，可搭配 Ctrl、Shift、Alt。Esc 取消，右键清除。也可点「选键」。",
                "Use letters, digits, F1–F12 and more with Ctrl, Shift or Alt. Esc cancels. Right-click clears. You can also use Pick key."));
        if (clear) Save(slot, ImGuiKey.None, 0, frame);
        else if (clicked) Capture(_capture == slot ? GuideShortcut.None : slot, frame);
        if (_capture==slot)
        {
            Capture(slot,frame);
            var native=TakeEdge(slot,out int mods);
            bool blocked=ImGui.GetIO().WantTextInput || !ScreenshotMode.CanUseKeys();
            if (!clicked && ImGui.IsMouseClicked(ImGuiMouseButton.Left) && !ImGui.IsItemHovered())
                Capture(GuideShortcut.None,frame);
            else if(!blocked)
            {
                // Request exclusive keyboard input on the click frame, not
                // just after a key was already processed by the game.
                var key=native;
                if (ImGui.IsKeyPressed(ImGuiKey.Escape,false)) key=ImGuiKey.Escape;
                if (key==ImGuiKey.None)
                {
                    mods=Modifiers();
                    for (var k=ImGuiKey.LeftArrow;k<=ImGuiKey.KeypadEqual;++k)
                        if (Bindable(k) && ImGui.IsKeyPressed(k,false)) { key=k;break; }
                }
                if (key==ImGuiKey.Escape)
                {
                    Consume(key);
                    Capture(GuideShortcut.None,frame);
                }
                else if (Bindable(key) && (uint)mods<=7)
                {
                    Consume(key);
                    Save(slot,key,mods,frame);
                }
                else ImGui.SetNextFrameWantCaptureKeyboard(true);
            }
            else ImGui.TextWrapped(L10n.Text("请切回游戏并退出聊天输入，或点「选键」直接选择。","Focus the game and leave text input, or click Pick key."));
        }
        DrawPicker(slot,frame);
        if(_saveError==slot && Environment.TickCount64<_errorUntil)
            ImGui.TextWrapped(L10n.Text("保存快捷键失败，已恢复原设置。","Could not save the shortcut. Previous binding restored."));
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
        int oldKey=slot==GuideShortcut.Height ? config.HeightKey : config.ScreenshotKey;
        int oldMods=slot==GuideShortcut.Height ? config.HeightModifiers : config.ScreenshotModifiers;
        if (!Assign(slot,key,mods))
        {
            _conflict = slot;
            _conflictUntil = Environment.TickCount64 + 4000;
            return;
        }
        _conflict = GuideShortcut.None;
        try { config.Save(config.Fsd); _saveError=GuideShortcut.None; }
        catch (Exception)
        {
            if(slot==GuideShortcut.Height) (config.HeightKey,config.HeightModifiers)=(oldKey,oldMods);
            else (config.ScreenshotKey,config.ScreenshotModifiers)=(oldKey,oldMods);
            _saveError=slot;
            _errorUntil=Environment.TickCount64+4000;
        }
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

    private bool _ctrl,_shift,_alt;
    private void DrawPicker(GuideShortcut slot,int frame)
    {
        string id=slot==GuideShortcut.Height ? "##heightList" : "##screenshotList";
        string label=L10n.Text("选键","Pick key");
        if(GuideTheme.NextItemFits(ImGui.CalcTextSize(label).X+2*ImGui.GetStyle().FramePadding.X))
            ImGui.SameLine();
        if(ImGui.SmallButton(label+id))
        {
            Capture(GuideShortcut.None,frame);
            int mods=slot==GuideShortcut.Height ? config.HeightModifiers : config.ScreenshotModifiers;
            _ctrl=(mods&1)!=0;_shift=(mods&2)!=0;_alt=(mods&4)!=0;
            ImGui.OpenPopup(id);
        }
        if(!ImGui.BeginPopup(id))return;
        _quietUntil=frame+1;
        try
        {
            ImGui.Checkbox("Ctrl",ref _ctrl); ImGui.SameLine();
            ImGui.Checkbox("Shift",ref _shift); ImGui.SameLine();
            ImGui.Checkbox("Alt",ref _alt);
            int mods=(_ctrl?1:0)|(_shift?2:0)|(_alt?4:0);
            ImGui.SetNextItemWidth(Math.Max(14*ImGui.GetFontSize(),ImGui.GetContentRegionAvail().X));
            bool chosen=false;
            if(ImGui.BeginCombo("##chooseKey",L10n.Text("选择主键","Choose a key"),ImGuiComboFlags.HeightLarge))
            {
                try
                {
                    for(var key=ImGuiKey.LeftArrow;key<=ImGuiKey.KeypadEqual;++key)
                    {
                        if(!Bindable(key) || !ImGui.Selectable(KeyLabel(key,mods)))continue;
                        Save(slot,key,mods,frame);
                        chosen=true;
                        break;
                    }
                }
                finally { ImGui.EndCombo(); }
            }
            if(chosen)ImGui.CloseCurrentPopup();
        }
        finally { ImGui.EndPopup(); }
    }

    internal GuideShortcut Poll()
    {
        int frame=ImGui.GetFrameCount();
        if(_capture!=GuideShortcut.None && _seen!=frame)Capture(GuideShortcut.None,frame);
        int mods=Modifiers();
        bool text=ImGui.GetIO().WantTextInput,editing=ImGui.IsAnyItemActive();
        Listen(Environment.TickCount64,mods,text || (_capture==GuideShortcut.None && editing));
        var edge=TakeEdge(GuideShortcut.None,out int nativeMods);
        if(_quietUntil>=frame || text || editing || _capture!=GuideShortcut.None)return GuideShortcut.None;
        var key=(ImGuiKey)config.HeightKey;
        if(!Bindable(key) || mods!=config.HeightModifiers || !ImGui.IsKeyPressed(key,false))
        {
            key=(ImGuiKey)config.ScreenshotKey;
            if(!Bindable(key))return GuideShortcut.None;
            if(edge==key)mods=nativeMods;
            else if(!ImGui.IsKeyPressed(key,false))return GuideShortcut.None;
        }
        var result=Resolve(frame,key,mods,true,ScreenshotMode.CanUseKeys(),text,editing);
        if(result==GuideShortcut.Screenshot)
        {
            Consume(key);
            // ImGui and the game can report the same key one frame apart.
            _quietUntil=frame+1;
        }
        return result;
    }

}
