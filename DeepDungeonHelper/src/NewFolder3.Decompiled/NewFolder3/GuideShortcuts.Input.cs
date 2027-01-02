#nullable enable
using System;
using Dalamud.Bindings.ImGui;
using DeepDungeon.Fsd.Dalamud;

namespace NewFolder3;

// Use the game's own key-state service alongside ImGui. Only arm the
// picker while it is drawn and never inspect text or install a global hook.
internal sealed partial class GuideShortcuts
{
    private const int Down=1, Pressed=2;
    private ImGuiKey _edge, _held;
    private readonly bool[] _down=new bool[256];
    private bool _sampling;
    private GuideShortcut _edgeSlot;
    private int _edgeMods,_uiMods;
    private long _listenUntil;
    private bool _editing;
    private GuideShortcut _saveError;
    private long _errorUntil;

    internal static int VirtualCode(ImGuiKey k) => k switch
    {
        >=ImGuiKey.Key0 and <=ImGuiKey.Key9 => 0x30 + (k-ImGuiKey.Key0),
        >=ImGuiKey.A and <=ImGuiKey.Z => 0x41 + (k-ImGuiKey.A),
        >=ImGuiKey.F1 and <=ImGuiKey.F12 => 0x70 + (k-ImGuiKey.F1),
        >=ImGuiKey.Keypad0 and <=ImGuiKey.Keypad9 => 0x60 + (k-ImGuiKey.Keypad0),
        ImGuiKey.LeftArrow=>0x25,ImGuiKey.UpArrow=>0x26,ImGuiKey.RightArrow=>0x27,ImGuiKey.DownArrow=>0x28,
        ImGuiKey.PageUp=>0x21,ImGuiKey.PageDown=>0x22,ImGuiKey.End=>0x23,ImGuiKey.Home=>0x24,
        ImGuiKey.Insert=>0x2D,ImGuiKey.Delete=>0x2E,ImGuiKey.Escape=>0x1B,
        ImGuiKey.Apostrophe=>0xDE,ImGuiKey.Comma=>0xBC,ImGuiKey.Minus=>0xBD,ImGuiKey.Period=>0xBE,
        ImGuiKey.Slash=>0xBF,ImGuiKey.Semicolon=>0xBA,ImGuiKey.Equal=>0xBB,ImGuiKey.LeftBracket=>0xDB,
        ImGuiKey.Backslash=>0xDC,ImGuiKey.RightBracket=>0xDD,ImGuiKey.GraveAccent=>0xC0,
        ImGuiKey.KeypadDecimal=>0x6E,ImGuiKey.KeypadDivide=>0x6F,ImGuiKey.KeypadMultiply=>0x6A,
        ImGuiKey.KeypadSubtract=>0x6D,ImGuiKey.KeypadAdd=>0x6B,
        // Keypad Enter has the same VK as chat's Enter. Keep the
        // extended-key distinction provided by ImGui for that key.
        _=>0
    };

    internal void Listen(long now,int mods,bool editing)
    {
        _listenUntil=now+250;
        _uiMods=mods;
        _editing=editing;
    }

    internal void GameInput() => ReadGame(Environment.TickCount64, ScreenshotMode.ShortcutKeyState,
        ScreenshotMode.ConsumeShortcutKey, ScreenshotMode.CanUseKeys);

    internal void ReadGame(long now,Func<int,int> read,Action<int> consume,Func<bool> allowed)
    {
        if(now>=_listenUntil || _editing)
        {
            _edge=_held=ImGuiKey.None;
            _sampling=false;
            return;
        }
        if(_held!=ImGuiKey.None)
        {
            int vk=VirtualCode(_held);
            if(vk!=0 && (Math.Max(0,read(vk)) & (Down|Pressed))!=0)
            {
                if(allowed())consume(vk);
                return;
            }
            _down[vk]=false;
            _held=ImGuiKey.None;
        }
        if (_capture!=GuideShortcut.None)
        {
            // Read only the assignment key edge. The UI still handles
            // unsupported VKs and keys already captured by ImGui.
            if (!allowed()){_sampling=false;return;}
            if(Receive(ImGuiKey.Escape))return;
            for(var key=ImGuiKey.LeftArrow;key<=ImGuiKey.KeypadEqual;++key)
                if(Bindable(key) && Receive(key))return;
            _sampling=true;
        }
        else
        {
            var shot=(ImGuiKey)config.ScreenshotKey;
            var manual=(ImGuiKey)config.ManualKey;
            var height=(ImGuiKey)config.HeightKey;
            if (Bindable(shot) && Receive(shot)) return;
            if (_allowManual && Bindable(manual) && manual!=shot && Receive(manual)) return;
            if (_allowHeight && Bindable(height) && height!=shot && (!_allowManual || height!=manual))
                Receive(height);
            _sampling=true;
        }

        bool Receive(ImGuiKey key)
        {
            int vk=VirtualCode(key);
            if(vk==0)return false;
            int state=read(vk);
            if(state<0)return false;
            bool fresh=(state&Pressed)!=0 || _sampling && !_down[vk] && (state&Down)!=0;
            _down[vk]=(state&(Down|Pressed))!=0;
            if(!fresh)return false;
            if(_capture==GuideShortcut.None && !allowed())return false;
            int mods=Modifier(0x11,1)|Modifier(0x10,2)|Modifier(0x12,4)|(_uiMods&8);
            if((mods&8)!=0 || _capture==GuideShortcut.None && !Enabled(Match(key,mods)))return false;
            _edgeSlot=_capture;
            _held=_edge=key;
            _edgeMods=mods;
            consume(vk);
            return true;
        }

        int Modifier(int vk,int mask)
        {
            int flags=read(vk);
            return flags<0 ? _uiMods&mask : (flags&(Down|Pressed))!=0 ? mask : 0;
        }
    }

    internal ImGuiKey TakeEdge(GuideShortcut slot,out int mods)
    {
        var key=_edge;
        _edge=ImGuiKey.None;
        mods=_edgeMods;
        return slot==_edgeSlot ? key : ImGuiKey.None;
    }

    private void Consume(ImGuiKey key)
    {
        var vk=VirtualCode(key);
        if(vk!=0)
        {
            ScreenshotMode.ConsumeShortcutKey(vk);
            _held=key;
        }
    }
}
