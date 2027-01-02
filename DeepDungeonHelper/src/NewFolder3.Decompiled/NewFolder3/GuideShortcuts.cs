#nullable enable
using System;
using Dalamud.Bindings.ImGui;
using DeepDungeon.Fsd.Dalamud;

namespace NewFolder3;

internal enum GuideShortcut { None, Height, Screenshot, Manual }

internal sealed partial class GuideShortcuts(Configuration config)
{
    private GuideShortcut _capture, _conflict;
    private int _seen = -10, _quietUntil = -10, _dispatched = -10;
    private long _conflictUntil;

    internal static bool Bindable(ImGuiKey key) =>
        key is >= ImGuiKey.LeftArrow and <= ImGuiKey.Delete or >= ImGuiKey.Key0 and <= ImGuiKey.GraveAccent
            or >= ImGuiKey.Keypad0 and <= ImGuiKey.KeypadEqual;

    private (int Key,int Mods) Binding(GuideShortcut slot) => slot switch
    {
        GuideShortcut.Height => (config.HeightKey,config.HeightModifiers),
        GuideShortcut.Screenshot => (config.ScreenshotKey,config.ScreenshotModifiers),
        GuideShortcut.Manual => (config.ManualKey,config.ManualModifiers),
        _ => default
    };

    private void Bind(GuideShortcut slot,int key,int mods)
    {
        if (slot==GuideShortcut.Height) (config.HeightKey,config.HeightModifiers)=(key,mods);
        if (slot==GuideShortcut.Screenshot) (config.ScreenshotKey,config.ScreenshotModifiers)=(key,mods);
        if (slot==GuideShortcut.Manual) (config.ManualKey,config.ManualModifiers)=(key,mods);
    }

    private GuideShortcut Match(ImGuiKey key,int mods)
    {
        if(!Bindable(key) || (uint)mods>7) return GuideShortcut.None;
        if(Binding(GuideShortcut.Height)==((int)key,mods)) return GuideShortcut.Height;
        if(Binding(GuideShortcut.Screenshot)==((int)key,mods)) return GuideShortcut.Screenshot;
        return Binding(GuideShortcut.Manual)==((int)key,mods) ? GuideShortcut.Manual : GuideShortcut.None;
    }

    private bool Duplicate(GuideShortcut slot)
    {
        var (key,mods)=Binding(slot);
        return Bindable((ImGuiKey)key) && Match((ImGuiKey)key,mods)!=slot;
    }
    internal bool Conflicting => Duplicate(GuideShortcut.Screenshot) || Duplicate(GuideShortcut.Manual);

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
        if(slot is not (GuideShortcut.Height or GuideShortcut.Screenshot or GuideShortcut.Manual) ||
            (uint)mods>7 || key!=ImGuiKey.None && !Bindable(key))return false;
        if (key==ImGuiKey.None) mods=0;
        else if (slot!=GuideShortcut.Height && Binding(GuideShortcut.Height)==((int)key,mods) ||
                 slot!=GuideShortcut.Screenshot && Binding(GuideShortcut.Screenshot)==((int)key,mods) ||
                 slot!=GuideShortcut.Manual && Binding(GuideShortcut.Manual)==((int)key,mods)) return false;
        Bind(slot,(int)key,mods);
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
        var binding=Binding(slot);
        string label = _capture==slot ? L10n.Text("请按键…","Press a key…") :
            KeyLabel((ImGuiKey)binding.Key,binding.Mods);
        float em = ImGui.GetFontSize();
        float width = Math.Max(em * 6, ImGui.CalcTextSize(label).X + em * 1.6f);
        if (ImGui.GetContentRegionAvail().X < width) ImGui.NewLine();
        bool clicked = GuideTheme.Bevel(slot==GuideShortcut.Manual ? "##manualBind" : slot==GuideShortcut.Height ? "##heightBind" : "##shotBind", label, width, _capture == slot);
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
        if ((_conflict == slot && Environment.TickCount64 < _conflictUntil) || Duplicate(slot))
        {
            ImGui.PushStyleColor(ImGuiCol.Text, GuideTheme.Gold);
            ImGui.TextWrapped(Duplicate(slot)
                ? L10n.Text("快捷键重复，请为此功能选择其他按键。", "This shortcut conflicts with another action. Choose a different key.")
                : L10n.Text("此组合键已被另一项占用，请换一个。", "This combination is already in use. Choose another."));
            ImGui.PopStyleColor();
        }
    }

    private void Save(GuideShortcut slot, ImGuiKey key, int mods, int frame)
    {
        Capture(GuideShortcut.None,frame);
        var (oldKey,oldMods)=Binding(slot);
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
            Bind(slot,oldKey,oldMods);
            _saveError=slot;
            _errorUntil=Environment.TickCount64+4000;
        }
    }

    internal GuideShortcut Resolve(int frame, ImGuiKey key, int mods, bool pressed,
        bool gameAllows, bool textInput, bool editing)
    {
        if (!pressed || !gameAllows || textInput || editing || (uint)mods > 7 || !Bindable(key) ||
            _quietUntil >= frame || _dispatched == frame) return GuideShortcut.None;
        var action=Match(key,mods);
        if (action != GuideShortcut.None) _dispatched = frame;
        return action;
    }

    private bool _ctrl,_shift,_alt;
    private void DrawPicker(GuideShortcut slot,int frame)
    {
        string id=slot==GuideShortcut.Manual ? "##manualList" : slot==GuideShortcut.Height ? "##heightList" : "##screenshotList";
        string label=L10n.Text("选键","Pick key");
        if(GuideTheme.NextItemFits(ImGui.CalcTextSize(label).X+2*ImGui.GetStyle().FramePadding.X))
            ImGui.SameLine();
        if(ImGui.SmallButton(label+id))
        {
            Capture(GuideShortcut.None,frame);
            int mods=Binding(slot).Mods;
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

    internal GuideShortcut Poll(bool allowManual=false,bool allowHeight=true)
    {
        SetScopes(allowManual,allowHeight);
        int frame=ImGui.GetFrameCount();
        if(_capture!=GuideShortcut.None && _seen!=frame)Capture(GuideShortcut.None,frame);
        int mods=Modifiers();
        bool text=ImGui.GetIO().WantTextInput,editing=ImGui.IsAnyItemActive();
        Listen(Environment.TickCount64,mods,text || (_capture==GuideShortcut.None && editing));
        var edge=TakeEdge(GuideShortcut.None,out int nativeMods);
        if(_quietUntil>=frame || text || editing || _capture!=GuideShortcut.None)return GuideShortcut.None;
        var key=edge;
        if (edge!=ImGuiKey.None) mods=nativeMods;
        else
        {
            if (BoundKeyPressed(GuideShortcut.Height,mods)) key=(ImGuiKey)config.HeightKey;
            else if (BoundKeyPressed(GuideShortcut.Screenshot,mods)) key=(ImGuiKey)config.ScreenshotKey;
            else if (BoundKeyPressed(GuideShortcut.Manual,mods)) key=(ImGuiKey)config.ManualKey;
        }
        if (!Enabled(Match(key,mods)))return GuideShortcut.None;
        var result=Resolve(frame,key,mods,true,ScreenshotMode.CanUseKeys(),text,editing);
        if(result!=GuideShortcut.None)
        {
            Consume(key);
            _quietUntil=frame+1;
        }
        return result;
    }


    internal void SetScopes(bool allowManual,bool allowHeight)
    {
        _allowManual=allowManual;
        _allowHeight=allowHeight;
    }

    private bool _allowManual, _allowHeight=true;
    private bool Enabled(GuideShortcut slot) => slot switch
    {
        GuideShortcut.Height=>_allowHeight,
        GuideShortcut.Manual=>_allowManual,
        GuideShortcut.Screenshot=>true,
        _=>false
    };
    private bool BoundKeyPressed(GuideShortcut slot,int mods)
    {
        var b=Binding(slot);
        return Enabled(slot) && b.Mods==mods && Bindable((ImGuiKey)b.Key) && ImGui.IsKeyPressed((ImGuiKey)b.Key,false);
    }

}
