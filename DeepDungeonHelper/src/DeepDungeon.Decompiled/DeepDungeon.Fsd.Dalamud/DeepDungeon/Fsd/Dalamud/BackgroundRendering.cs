#nullable enable
using System;
using System.Threading;
using Dalamud.Hooking;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime;

namespace DeepDungeon.Fsd.Dalamud;

// Device post-tick reference: Siren / Daily Routines, NoRenderWhenBackground.
// No synthetic input, frame cap or global device flag. Keep the framework,
// overlay and nameplate callbacks independent of the render decision.
internal sealed class BackgroundRendering : IDisposable
{
    private const string Signature = "48 89 5C 24 ?? 48 89 6C 24 ?? 48 89 74 24 ?? 57 41 54 41 55 41 56 41 57 B8 ?? ?? ?? ?? E8 ?? ?? ?? ?? 48 2B E0 48 8B 05 ?? ?? ?? ?? 48 33 C4 48 89 84 24 ?? ?? ?? ?? 8B 15";
    private delegate void Frame(nint device);
    private Hook<Frame>? _hook;
    private Frame? _original;
    private bool _attempted, _disposed;
    private long _backgroundAt, _nextFrame;

    internal bool Unavailable { get; private set; }

    internal static bool Eligible(bool enabled,bool loggedIn,bool player,bool background,bool transition) =>
        enabled && loggedIn && player && background && !transition;

    internal static bool Draw(long now,long sample,ref long next)
    {
        // If updates stop, fail open instead of leaving a black screen.
        if (sample<=0 || now<sample || now-sample>500)
        {
            next=0;
            return true;
        }
        if (now<next) return false;
        next=now+5000;
        return true;
    }

    internal void Update(bool enabled)
    {
        if (_disposed) return;
        if (!enabled || Unavailable)
        {
            Volatile.Write(ref _backgroundAt,0);
            if (!Unavailable && _hook!=null) Disable();
            return;
        }
        try
        {
            if (!_attempted)
            {
                _attempted=true;
                nint address=0;
                foreach(var site in Service.Scanner.ScanAllText(Signature))
                {
                    if (address!=0) throw new InvalidOperationException("ambiguous render entry");
                    address=site;
                }
                if (address==0) throw new InvalidOperationException("render entry unavailable");
                _hook=Service.GameInteropProvider.HookFromAddress<Frame>(address,OnFrame);
                _original=_hook.Original;
            }
            if (_hook==null) return;
            if (!_hook.IsEnabled) _hook.Enable();
            bool allow=Eligible(enabled,Service.ClientState.IsLoggedIn,Service.LocalPlayer!=null,
                Win32WindowFlasher.GameInBackground(),DutyState.IsClientTransitioning);
            Volatile.Write(ref _backgroundAt, allow ? Environment.TickCount64 : 0);
        }
        catch(Exception e)
        {
            Volatile.Write(ref _backgroundAt,0);
            Unavailable=true;
            Disable();
            Service.Log.Warning(e,"[DDH] Background render suppression unavailable. Normal rendering retained.");
        }
    }

    private void OnFrame(nint device)
    {
        // No game services or allocations on the render thread.
        long stamp=Volatile.Read(ref _backgroundAt);
        bool draw=Draw(Environment.TickCount64,stamp,ref _nextFrame);
        if (draw) _original!(device);
    }

    private void Disable()
    {
        try { if (_hook is {IsEnabled:true}) _hook.Disable(); }
        catch(Exception e)
        {
            Unavailable=true;
            Service.Log.Warning(e,"[DDH] Background rendering restored via passthrough.");
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed=true;
        Volatile.Write(ref _backgroundAt,0);
        Disable();
        try { _hook?.Dispose(); }
        catch(Exception e) { Service.Log.Warning(e,"[DDH] Render hook cleanup failed."); }
    }
}
