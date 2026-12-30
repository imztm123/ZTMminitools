// API13 equivalent of DDH's native LogMessage source.
// API15 exposes RaptureLogModule.LogMessageQueue + Delegates.Update; API13 has neither.
// API13 does expose the RaptureLogModule.ShowLogMessage* entry points, which carry the
// LogMessageId plus uint parameters used by DDH's ChatWatchers. Hook those instead:
// it preserves the same NativeDeepDungeonLogMessage event contract without parsing the
// undocumented LogMessageCount/LogMessageIndex/LogMessageData layout.
#nullable enable
using System;
using System.Collections.Generic;
using Dalamud.Hooking;
using Dalamud.Plugin.Services;
using FFXIVClientStructs.FFXIV.Client.System.String;
using FFXIVClientStructs.FFXIV.Client.UI.Misc;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Helpers;

public sealed class NativeDeepDungeonLogMessageSource : IDisposable
{
    private unsafe delegate void ShowLogMessageFn(RaptureLogModule* module, uint logMessageId);
    private unsafe delegate void ShowLogMessageUIntFn(RaptureLogModule* module, uint logMessageId, uint value);
    private unsafe delegate void ShowLogMessageUIntUIntFn(RaptureLogModule* module, uint logMessageId, uint value1, uint value2);
    private unsafe delegate void ShowLogMessageUIntUIntUIntFn(RaptureLogModule* module, uint logMessageId, uint value1, uint value2, uint value3);
    private unsafe delegate void ShowLogMessageStringFn(RaptureLogModule* module, uint logMessageId, Utf8String* value);

    private readonly Hook<ShowLogMessageFn>? _show;
    private readonly Hook<ShowLogMessageUIntFn>? _showUInt;
    private readonly Hook<ShowLogMessageUIntUIntFn>? _showUIntUInt;
    private readonly Hook<ShowLogMessageUIntUIntUIntFn>? _showUIntUIntUInt;
    private readonly Hook<ShowLogMessageStringFn>? _showString;
    private bool _disposed;
    [ThreadStatic] private static NativeDeepDungeonLogMessage? _dispatch;
    private long _sequence;
    private bool _reportedError;
    private readonly List<(string Name, nint Address, bool Enabled, string? Error)> _hookStates = new();

    internal event Action<NativeDeepDungeonLogMessage>? MessageReceived;

    internal unsafe NativeDeepDungeonLogMessageSource(IGameInteropProvider gameInteropProvider)
    {
        ArgumentNullException.ThrowIfNull(gameInteropProvider, nameof(gameInteropProvider));
        try
        {
            _show = TryHook("ShowLogMessage", gameInteropProvider, RaptureLogModule.Addresses.ShowLogMessage.Value,
                (ShowLogMessageFn)OnShowLogMessage);
            _showUInt = TryHook("ShowLogMessageUInt", gameInteropProvider, RaptureLogModule.Addresses.ShowLogMessageUInt.Value,
                (ShowLogMessageUIntFn)OnShowLogMessageUInt);
            _showUIntUInt = TryHook("ShowLogMessageUIntUInt", gameInteropProvider, RaptureLogModule.Addresses.ShowLogMessageUIntUInt.Value,
                (ShowLogMessageUIntUIntFn)OnShowLogMessageUIntUInt);
            _showUIntUIntUInt = TryHook("ShowLogMessageUIntUIntUInt", gameInteropProvider, RaptureLogModule.Addresses.ShowLogMessageUIntUIntUInt.Value,
                (ShowLogMessageUIntUIntUIntFn)OnShowLogMessageUIntUIntUInt);
            _showString = TryHook("ShowLogMessageString", gameInteropProvider, RaptureLogModule.Addresses.ShowLogMessageString.Value,
                (ShowLogMessageStringFn)OnShowLogMessageString);
        }
        catch (Exception ex)
        {
            try { Service.Log?.Warning("[DDH TW][NativeLog] Could not install all log-message hooks: " + ex.Message); } catch { }
        }
        var states=_hookStates.ConvertAll(s=>new { hook=s.Name,resolved=s.Address!=0,installed=s.Enabled,failure=s.Error });
        TwTrace.Emit("tw-native-log",new { stage="install",hooks=states,attempted=states.Count,expected=5 },"native-install","install",true);
    }

    private unsafe Hook<T>? TryHook<T>(string name, IGameInteropProvider provider, nint address, T detour) where T : Delegate
    {
        if (address == nint.Zero)
        {
            _hookStates.Add((name, address, false, "address zero"));
            try { Service.Log?.Warning("[DDH TW][NativeLog] log-message hook address is zero; one log variant unavailable."); } catch { }
            return null;
        }
        Hook<T>? hook = null;
        try
        {
            hook = provider.HookFromAddress(address, detour);
            hook.Enable();
            _hookStates.Add((name, address, hook.IsEnabled, null));
            return hook;
        }
        catch (Exception ex)
        {
            try { hook?.Dispose(); } catch { }
            _hookStates.Add((name, address, false, ex.GetType().Name));
            try { Service.Log?.Warning("[DDH TW][NativeLog] log-message hook failed: " + ex.Message); } catch { }
            return null;
        }
    }

    internal string DescribeHookStatus()
    {
        if (_hookStates.Count == 0)
            return "FAIL (no hooks installed)";
        List<string> parts = new(_hookStates.Count);
        foreach ((string name, nint address, bool enabled, string? error) in _hookStates)
            parts.Add(enabled ? $"{name}=enabled (0x{address:X})" : $"{name}=FAIL ({error ?? "unavailable"})");
        return string.Join("; ", parts);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        MessageReceived = null;
        _show?.Dispose();
        _showUInt?.Dispose();
        _showUIntUInt?.Dispose();
        _showUIntUIntUInt?.Dispose();
        _showString?.Dispose();
    }

    private unsafe void OnShowLogMessage(RaptureLogModule* module, uint id)
    {
        var outer = _dispatch;
        try
        {
            try { Publish(new NativeDeepDungeonLogMessage(id, 0, 0, 0)); }
            catch (Exception ex) { Report(ex); }
            _show!.Original(module, id);
        }
        finally { _dispatch = outer; }
    }

    private unsafe void OnShowLogMessageUInt(RaptureLogModule* module, uint id, uint value1)
    {
        var outer = _dispatch;
        try
        {
            try { Publish(new NativeDeepDungeonLogMessage(id, value1, 0, 1)); }
            catch (Exception ex) { Report(ex); }
            _showUInt!.Original(module, id, value1);
        }
        finally { _dispatch = outer; }
    }

    private unsafe void OnShowLogMessageUIntUInt(RaptureLogModule* module, uint id, uint value1, uint value2)
    {
        var outer = _dispatch;
        try
        {
            try { Publish(new NativeDeepDungeonLogMessage(id, value1, value2, 2)); }
            catch (Exception ex) { Report(ex); }
            _showUIntUInt!.Original(module, id, value1, value2);
        }
        finally { _dispatch = outer; }
    }

    private unsafe void OnShowLogMessageUIntUIntUInt(RaptureLogModule* module, uint id, uint value1, uint value2, uint value3)
    {
        var outer = _dispatch;
        try
        {
            try { Publish(new NativeDeepDungeonLogMessage(id, value1, value2, 3) { Value3 = value3 }); }
            catch (Exception ex) { Report(ex); }
            _showUIntUIntUInt!.Original(module, id, value1, value2, value3);
        }
        finally { _dispatch = outer; }
    }

    private unsafe void OnShowLogMessageString(RaptureLogModule* module, uint id, Utf8String* text)
    {
        var outer = _dispatch;
        try
        {
            try { Publish(new NativeDeepDungeonLogMessage(id, 0, 0, 1) { HasString = true, StringBytes = text == null || text->BufUsed is <1 or >4096 || text->BufUsed>text->BufSize || !text->StringPtr.HasValue ? Array.Empty<byte>() : text->AsSpan().ToArray() }); }
            catch (Exception ex) { Report(ex); }
            _showString!.Original(module, id, text);
        }
        finally { _dispatch = outer; }
    }

    private void Report(Exception ex)
    {
        if (_reportedError) return;
        _reportedError = true;
        try { Service.Log?.Warning("[DDH TW] Native log consumer failure: " + ex.GetType().Name); } catch { }
    }

    // Collapse only identical re-entry in the same synchronous native call.
    // Two independent identical events in the same frame are both delivered.
    internal static bool SamePayload(NativeDeepDungeonLogMessage x, NativeDeepDungeonLogMessage y) =>
        x.Id == y.Id && x.ParameterCount == y.ParameterCount && x.HasString == y.HasString &&
        x.Value1 == y.Value1 && x.Value2 == y.Value2 && x.Value3 == y.Value3 &&
        x.StringBytes.Span.SequenceEqual(y.StringBytes.Span);

    private void Publish(NativeDeepDungeonLogMessage message)
    {
        if (_disposed || (_dispatch is { } outer && SamePayload(outer, message))) return;
        message = message with { Sequence = System.Threading.Interlocked.Increment(ref _sequence) };
        _dispatch = message;
        TwRuntimeProbe.ObserveLogMessage(message);
        TwNativeLog.Observe(message);
        if (MessageReceived is not { } handlers) return;
        foreach (Action<NativeDeepDungeonLogMessage> handler in handlers.GetInvocationList())
        {
            try { handler(message); }
            catch (Exception ex) { Report(ex); }
        }
    }
}
