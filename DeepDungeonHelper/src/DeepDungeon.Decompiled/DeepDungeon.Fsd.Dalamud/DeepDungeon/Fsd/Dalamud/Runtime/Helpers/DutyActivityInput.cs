#nullable enable
using System;
using System.Runtime.InteropServices;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;
using FFXIVClientStructs.FFXIV.Client.UI;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Helpers;

// No desktop input, focus change, deferred message, game action, or timer write.
// Restrict dispatch to the local UI thread: the down/up pair is executed inline
// by the game's window procedure. Never wait on another thread or guess an HWND.
internal static class DutyActivityInput
{
    private const int F21=0x84, F24=0x87;
    internal static int ChooseKey(int used)
    {
        for (int k=F24; k>=F21; --k)
            if ((used & (1 << (k-F21))) == 0) return k;
        return 0;
    }

    // The supported ImGui shortcut pickers end at F12. In SeVirtualKey 0x80/0x81 are NumLock and ScrollLock, not F17/F18.
    internal static int Candidate(int used)
    {
        int original=ChooseKey(used);
        if (original!=0) return original;
        foreach (int k in Alternatives)
            if (Exclude(used,k)!=used) return k;
        return 0;
    }

    private static ReadOnlySpan<int> Alternatives => [0x83,0x82,0x7f,0x7e,0x7d,0x7c];
    internal static int Exclude(int used, int key) => key switch
    {
        >=F21 and <=F24 => used | (1<<(key-F21)),
        0x82 or 0x83 => used | (1<<(4+0x83-key)),
        >=0x7c and <=0x7f => used | (1<<(6+0x7f-key)),
        _ => used
    };

    internal static bool LocalWindow(nint handle, uint pid, uint thread, int process, uint current) =>
        handle != 0 && pid != 0 && pid == process && thread != 0 && thread == current;

    internal static unsafe bool Observed(int key)
    {
        var input = UIInputData.Instance();
        if (input == null || Exclude(0,key)==0) return false;
        var keys=input->KeyboardInputs.KeyState;
        return key < keys.Length && (int)keys[key] != 0;
    }

    internal static bool Occupied() =>
        Service.Condition[ConditionFlag.Occupied] || Service.Condition[ConditionFlag.Occupied33] ||
        Service.Condition[ConditionFlag.OccupiedInQuestEvent] || Service.Condition[ConditionFlag.OccupiedInEvent] ||
        Service.Condition[ConditionFlag.OccupiedInCutSceneEvent] || Service.Condition[ConditionFlag.WatchingCutscene78] ||
        Service.Condition[ConditionFlag.WatchingCutscene] || Service.Condition[ConditionFlag.Unconscious] ||
        Service.Condition[ConditionFlag.BetweenAreas] || Service.Condition[ConditionFlag.BetweenAreas51];

    // No action, chat or motion is requested. Casting and ordinary animation
    // locks alone do not consume a key. Mechanic restrictions still win.
    internal static string? Blocked(bool alive,bool mechanic,bool typing,bool input,bool occupied) =>
        !alive || occupied ? "busy" : typing ? "text-or-ui" : input ? "user-input" : mechanic ? "mechanic" : null;

    internal static unsafe bool UserInput(UIInputData* input, int observing=0)
    {
        if (input==null || input->CurrentKeyModifier!=0 ||
            input->CursorInputs.MouseButtonHeldFlags!=0 || input->CursorInputs.MouseWheel!=0 ||
            input->CursorInputs.DeltaX!=0 || input->CursorInputs.DeltaY!=0 ||
            input->GamepadInputs.Buttons!=0 || input->GamepadInputsButtonsChanged ||
            Math.Abs((int)input->GamepadInputs.RightStickX)>10 || Math.Abs((int)input->GamepadInputs.RightStickY)>10 ||
            Math.Abs((int)input->GamepadInputs.LeftStickX)>10 || Math.Abs((int)input->GamepadInputs.LeftStickY)>10 ||
            Movement.UserMovementInput.IsActive) return true;
        var keys=input->KeyboardInputs.KeyState;
        for (int i=0;i<keys.Length;i++)
            if (i!=observing && (int)keys[i]!=0) return true;
        return input->KeyboardInputsChanged && (observing==0 || !Observed(observing));
    }

    internal static unsafe float? ContentClock()
    {
        var module=InputTimerModule.Instance();
        if (module==null) return null;
        float elapsed=module->ContentInputTimer;
        return float.IsFinite(elapsed) && elapsed>=0 ? elapsed : null;
    }

    internal static unsafe ActivitySample Observe(int key)
    {
        var ui=RaptureAtkModule.Instance();
        return new(Observed(key),ContentClock(),ui==null || ui->IsTextInputActive() ||
            Physical(key) || UserInput(UIInputData.Instance(),key));
    }

    private static bool Physical(int key) => (GetAsyncKeyState(key)&0x8000)!=0;

    internal static unsafe string? Dispatch(int reserved, out int key, out ActivitySample start, out int excluded)
    {
        key=0;
        start=default;
        excluded=reserved;
        if (!Service.Framework.IsInFrameworkUpdateThread) return "thread";
        if (Occupied() || !Service.PluginInterface.UiBuilder.UiPrepared || Service.GameGui.GameUiHidden) return "busy";
        var ui=RaptureAtkModule.Instance();
        var input=UIInputData.Instance();
        if (ui==null || input==null) return "text-or-ui";
        string? block=Blocked(Service.LocalPlayer is { IsDead:false, CurrentHp:>0 },
            MechanicExecutionState.ActionsBlocked || MechanicExecutionState.MovementBlocked,
            ui->IsTextInputActive(),UserInput(input),false);
        if (block!=null) return block;
        if (input->NumKeybinds is <=0 or >4096 || input->Keybinds==null) return "bindings-unavailable";
        foreach (ref var binding in input->GetKeybindSpan())
        foreach(var setting in binding.KeySettings)
            excluded=Exclude(excluded,(int)setting.Key);
        var hwnd=Service.PluginInterface.UiBuilder.WindowHandlePtr;
        uint scan;
        while (true)
        {
            key=Candidate(excluded);
            if (key==0) return "keys-bound";
            scan=MapVirtualKeyW((uint)key,0);
            if (scan is >0 and <=255) break;
            excluded=Exclude(excluded,key);
        }
        if (Physical(key) || UserInput(input)) return "user-input";
        var before=ContentClock();
        if (!SendLocalPair(hwnd,key,scan,Observed,out bool observed)) return "window-owner";
        start=new(observed,before,false);
        return null;
    }

    internal static bool SendLocalPair(nint hwnd,int key,uint scan,Func<int,bool> observe,out bool seen)
    {
        seen=false;
        if (hwnd==0 || Exclude(0,key)==0 || scan is 0 or >255) return false;
        uint thread=GetWindowThreadProcessId(hwnd,out var pid);
        if (!LocalWindow(hwnd,pid,thread,Environment.ProcessId,GetCurrentThreadId())) return false;
        nint flags=(nint)(1u | (scan << 16));
        try
        {
            SendMessageW(hwnd,0x0100,key,flags);
            seen=observe(key);
        }
        finally { SendMessageW(hwnd,0x0101,key,flags | unchecked((nint)0xC0000000u)); }
        return true;
    }

    [DllImport("user32.dll",ExactSpelling=true)] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll",ExactSpelling=true)] private static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("kernel32.dll",ExactSpelling=true)] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll",ExactSpelling=true)] private static extern uint MapVirtualKeyW(uint key,uint mapType);
    [DllImport("user32.dll",ExactSpelling=true)] private static extern nint SendMessageW(nint window,uint message,nint key,nint data);
}

internal readonly record struct ActivitySample(bool KeySeen,float? Timer,bool Manual);

// Only a client-side observation. The server's inactivity clock is not observable.
internal sealed class ActivityFeedback
{
    internal bool Seen { get; private set; }
    internal bool Manual { get; private set; }
    internal bool TimerDropped { get; private set; }
    internal float? Before { get; private set; }
    internal bool Retry => !Manual && !TimerDropped && (!Seen || Before is >=1);
    internal void Start(ActivitySample sample)
    {
        Before=sample.Timer;
        Manual=sample.Manual;
        Seen=sample.KeySeen;
        TimerDropped=false;
    }

    internal void Observe(ActivitySample sample)
    {
        Manual|=sample.Manual;
        if (Manual) return;
        Seen|=sample.KeySeen;
        TimerDropped|=Before is >=0.5f && sample.Timer is >=0 && sample.Timer<Before-.25f;
    }
}
