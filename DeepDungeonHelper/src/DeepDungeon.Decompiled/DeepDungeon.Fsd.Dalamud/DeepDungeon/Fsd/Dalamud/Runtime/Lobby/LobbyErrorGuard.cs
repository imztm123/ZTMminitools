#nullable enable
using System;
using System.Threading;
using Dalamud.Hooking;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Lobby;

// Only the client message-box dispatch for known lobby connection errors.
// The network, authentication, session, explicit exit and queue stay untouched.
internal sealed unsafe class LobbyErrorGuard : IDisposable
{
    private const string MessageDispatch="40 53 48 83 EC 30 48 8B D9 49 8B C8 E8 ?? ?? ?? ?? 8B D0";
    private delegate bool Dispatch(AtkMessageBoxManager* manager,nint result,AtkValue* values);
    private Hook<Dispatch>? _handler;
    private Dispatch? _original;
    private volatile bool _active;
    private int _last;
    internal bool Ready => _active;
    internal bool Unavailable { get; private set; }
    internal int TakeNotice() => Interlocked.Exchange(ref _last,0);

    internal void Configure(bool enabled)
    {
        if (!enabled)
        {
            if (_handler!=null || _active) Disable();
            Unavailable=false;
            return;
        }
        if (Unavailable || _active) return;
        try
        {
            if (_handler==null)
            {
                nint entry=0;
                foreach(var address in Service.Scanner.ScanAllText(MessageDispatch))
                {
                    if (entry!=0) throw new InvalidOperationException("ambiguous lobby handler");
                    entry=address;
                }
                if (entry==0) throw new InvalidOperationException("lobby handler unavailable");
                _handler=Service.GameInteropProvider.HookFromAddress<Dispatch>(entry,OnMessage);
                _original=_handler.Original;
            }
            if (!_handler.IsEnabled) _handler.Enable();
            _active=true;
            Service.Log.Information("[DDH lobby] connection error protection enabled");
        }
        catch(Exception ex)
        {
            Disable();
            Unavailable=true;
            Service.Log.Warning(ex,"[DDH lobby] unsupported message handler, native errors retained.");
        }
    }

    internal static bool TryRedirect(AtkValue* value)
    {
        if (value==null || value->Type is not (AtkValueType.UInt or AtkValueType.Int) ||
            !LobbyMessages.LobbyFailure(value->UInt)) return false;
        value->UInt=LobbyMessages.Lost;
        return true;
    }

    private bool OnMessage(AtkMessageBoxManager* manager,nint result,AtkValue* values)
    {
        if (_active && manager!=null && values!=null && values->Type is AtkValueType.UInt or AtkValueType.Int)
        {
            uint row=values->UInt;
            if (TryRedirect(values) || row==LobbyMessages.Lost)
                Interlocked.Exchange(ref _last,(int)row);
        }
        return _original!(manager,result,values);
    }

    private void Disable()
    {
        _active=false;
        try { if (_handler is {IsEnabled:true}) _handler.Disable(); }
        catch(Exception ex) { Service.Log.Warning(ex,"[DDH lobby] handler disable failed"); }
        Interlocked.Exchange(ref _last,0);
    }

    public void Dispose()
    {
        Disable();
        try { _handler?.Dispose(); }
        catch(Exception ex) { Service.Log.Warning(ex,"[DDH lobby] handler disposal failed"); }
        _handler=null;
    }
}
