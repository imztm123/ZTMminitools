#nullable enable
using System;
using System.Runtime.InteropServices;
using Dalamud.Game.ClientState.Conditions;
using FFXIVClientStructs.FFXIV.Client.Game;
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

    internal static int Exclude(int used, int key) =>
        key is >=F21 and <=F24 ? used | (1 << (key-F21)) : used;

    internal static bool LocalWindow(nint handle, uint pid, uint thread, int process, uint current) =>
        handle != 0 && pid != 0 && pid == process && thread != 0 && thread == current;

    internal static unsafe bool Observed(int key)
    {
        var input = UIInputData.Instance();
        if (input == null || key is <F21 or >F24) return false;
        var keys=input->KeyboardInputs.KeyState;
        return key < keys.Length && (int)keys[key] != 0;
    }

    internal static bool Occupied() =>
        Service.Condition[ConditionFlag.Occupied] || Service.Condition[ConditionFlag.Occupied33] ||
        Service.Condition[ConditionFlag.OccupiedInQuestEvent] || Service.Condition[ConditionFlag.OccupiedInEvent] ||
        Service.Condition[ConditionFlag.OccupiedInCutSceneEvent] || Service.Condition[ConditionFlag.WatchingCutscene78] ||
        Service.Condition[ConditionFlag.WatchingCutscene] || Service.Condition[ConditionFlag.Unconscious] ||
        Service.Condition[ConditionFlag.BetweenAreas] || Service.Condition[ConditionFlag.BetweenAreas51];

    internal static unsafe string? Dispatch(int reserved, out int key)
    {
        key=0;
        if (!Service.Framework.IsInFrameworkUpdateThread) return "thread";
        if (Occupied() || !Service.PluginInterface.UiBuilder.UiPrepared || Service.GameGui.GameUiHidden) return "busy";
        var ui=RaptureAtkModule.Instance();
        var input=UIInputData.Instance();
        if (ui==null || input==null || ui->IsTextInputActive()) return "text-or-ui";
        if (input->CurrentKeyModifier!=0 || input->KeyboardInputsChanged ||
            input->CursorInputs.MouseButtonHeldFlags!=0 || input->CursorInputs.MouseWheel!=0 ||
            input->CursorInputs.DeltaX!=0 || input->CursorInputs.DeltaY!=0 ||
            input->GamepadInputs.Buttons!=0 || input->GamepadInputsButtonsChanged ||
            Math.Abs(input->GamepadInputs.RightStickX)>10 || Math.Abs(input->GamepadInputs.RightStickY)>10 ||
            Movement.UserMovementInput.IsActive) return "user-input";
        foreach(var value in input->KeyboardInputs.KeyState)
            if ((int)value != 0) return "key-active";

        if (MechanicExecutionState.ActionsBlocked || MechanicExecutionState.MovementBlocked) return "mechanic";
        var action=ActionManager.Instance();
        if (action==null || action->ActionQueued || action->AnimationLock>0.05f ||
            Service.LocalPlayer is not { IsCasting:false, IsDead:false } ||
            Service.Condition[ConditionFlag.Casting] || Service.Condition[ConditionFlag.Casting87]) return "action";

        if (input->NumKeybinds is <=0 or >4096 || input->Keybinds==null) return "bindings-unavailable";
        int used=Exclude(0,reserved);
        foreach (ref var binding in input->GetKeybindSpan())
            foreach(var setting in binding.KeySettings)
                used=Exclude(used,(int)setting.Key);
        key=ChooseKey(used);
        if (key==0) return "keys-bound";
        var hwnd=Service.PluginInterface.UiBuilder.WindowHandlePtr;
        uint thread=GetWindowThreadProcessId(hwnd,out var pid);
        if (!LocalWindow(hwnd,pid,thread,Environment.ProcessId,GetCurrentThreadId())) return "window-owner";
        uint scan=MapVirtualKeyW((uint)key,0);
        if (scan is 0 or >255) return "scan-unavailable";
        nint flags=(nint)(1u | (scan << 16));
        try { SendMessageW(hwnd,0x0100,key,flags); }
        finally { SendMessageW(hwnd,0x0101,key,flags | unchecked((nint)0xC0000000u)); }
        return null;
    }

    [DllImport("user32.dll",ExactSpelling=true)] private static extern uint GetWindowThreadProcessId(nint window, out uint process);
    [DllImport("kernel32.dll",ExactSpelling=true)] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll",ExactSpelling=true)] private static extern uint MapVirtualKeyW(uint key,uint mapType);
    [DllImport("user32.dll",ExactSpelling=true)] private static extern nint SendMessageW(nint window,uint message,nint key,nint data);
}
