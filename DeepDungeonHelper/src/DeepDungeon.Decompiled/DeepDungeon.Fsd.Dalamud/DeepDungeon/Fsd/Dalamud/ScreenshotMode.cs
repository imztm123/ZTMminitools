#nullable enable
using System;
using System.Collections.Generic;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.Gui.NamePlate;
using Dalamud.IoC;
using Dalamud.Plugin;
using Dalamud.Plugin.Services;
using DeepDungeon.Fsd.Dalamud.Runtime;
using FFXIVClientStructs.FFXIV.Client.UI;

namespace DeepDungeon.Fsd.Dalamud;

// Inject separately: an unavailable nameplate service must not prevent DDH from loading.
internal sealed class ScreenshotServices
{
    [PluginService] public INamePlateGui Plates { get; private set; } = null!;
}

public enum ScreenshotStatus { Off, Waiting, Refreshed, Check, Restoring, Unavailable }

public sealed class ScreenshotMode : IDisposable
{
    private readonly INamePlateGui? _gui;
    private readonly ScreenshotChat? _chat;
    private long _checkChatAt;
    private readonly IClientState? _client;
    private readonly Action<string> _warning;
    private bool _disposed, _bound, _attached, _pending, _wasReady, _failedPass;
    private long _notBefore, _nextWarning;
    private int _requests;
    private ulong _owner;
    public bool Enabled { get; private set; }
    public ScreenshotStatus Status { get; private set; }

    public static ScreenshotMode Create(IDalamudPluginInterface pi, IPluginLog log)
    {
        INamePlateGui? gui = null;
        try { gui = pi.Create<ScreenshotServices>(Array.Empty<object>())?.Plates; }
        catch (Exception) { /* Report once as unavailable below. */ }
        return new ScreenshotMode(gui, Service.ClientState,
            reason => log.Warning("[DDH screenshot] " + reason), ScreenshotChat.Native());
    }

    internal ScreenshotMode(INamePlateGui? gui, IClientState? client, Action<string> warning, ScreenshotChat? chat = null)
    {
        _gui = gui;
        _chat = chat;
        _client = client;
        _warning = warning;
        if (gui == null || client == null)
        {
            Status = ScreenshotStatus.Unavailable;
            Warn("nameplate service unavailable");
            return;
        }
        try
        {
            _bound = true;
            client.Login += ResetSession;
            client.Logout += Logout;
            ClientStateEventCompat.SubscribeTerritoryChanged(client, ZoneChanged);
        }
        catch (Exception)
        {
            Unbind();
            Status = ScreenshotStatus.Unavailable;
            Warn("client events unavailable");
        }
    }

    private void Warn(string reason)
    {
        long now = Environment.TickCount64;
        if (now < _nextWarning) return;
        _nextWarning = now + 30000;
        try { _warning(reason); } catch (Exception) { }
    }

    private readonly record struct Scene(ulong Actor, bool Ready);

    private Scene Current()
    {
        try
        {
            if (_client?.IsLoggedIn != true) return default;
            ulong actor = Service.PlayerState.ContentId;
            return new(actor, actor != 0 && Service.LocalPlayer != null &&
                !Service.Condition[ConditionFlag.BetweenAreas] && !Service.Condition[ConditionFlag.BetweenAreas51] &&
                Service.PluginInterface.UiBuilder.UiPrepared && !Service.GameGui.GameUiHidden);
        }
        catch (Exception) { Warn("UI state unavailable"); return default; }
    }

    // The shortcut picker is in the host assembly. Keep the Dalamud service
    // here, and only clear the single key handled by DDH.
    public static int ShortcutKeyState(int vk)
    {
        try
        {
            var keys=Service.KeyState;
            return keys!=null && keys.IsVirtualKeyValid(vk) ? keys.GetRawValue(vk) : -1;
        }
        catch (Exception) { return -1; }
    }

    public static void ConsumeShortcutKey(int vk)
    {
        try
        {
            var keys=Service.KeyState;
            if(keys!=null && keys.IsVirtualKeyValid(vk))keys[vk]=false;
        }
        catch (Exception) { /* An unsupported key still has the ImGui path. */ }
    }

    // Unknown native input fails closed.
    public static bool CanUseKeys()
    {
        try
        {
            return KeyboardAllowed(Win32WindowFlasher.GameInForeground(), Service.ClientState?.IsLoggedIn == true,
                Service.LocalPlayer != null, Service.Condition[ConditionFlag.BetweenAreas] ||
                Service.Condition[ConditionFlag.BetweenAreas51], NativeInput);
        }
        catch (Exception) { return false; }
    }

    internal static bool KeyboardAllowed(bool foreground, bool loggedIn, bool player, bool loading,
        Func<bool?> textActive)
    {
        if (!foreground || !loggedIn || !player || loading) return false;
        try { return textActive() == false; }
        catch (Exception) { return false; }
    }

    private static unsafe bool? NativeInput()
    {
        var ui = RaptureAtkModule.Instance();
        return ui == null ? null : ui->IsTextInputActive();
    }

    public void Toggle()
    {
        var scene = Current();
        Set(!Enabled, scene.Actor, scene.Ready, Environment.TickCount64);
    }

    internal void Set(bool enable, ulong actor, bool ready, long now)
    {
        if (_disposed || Status == ScreenshotStatus.Unavailable || enable == Enabled) return;
        if (enable)
        {
            if (actor == 0) return;
            _owner = actor;
            try
            {
                _attached = true;
                _gui!.OnNamePlateUpdate += Filter;
                _gui.OnPostNamePlateUpdate += AfterUpdate;
                Enabled = true;
            }
            catch (Exception)
            {
                Detach();
                Unbind();
                Status = ScreenshotStatus.Unavailable;
                Warn("nameplate callbacks unavailable");
                return;
            }
        }
        else Detach();
        _wasReady = ready;
        Schedule(now);
        if (ready) Redraw(now);
    }

    private void Schedule(long now)
    {
        _pending = true;
        _requests = 0;
        _notBefore = now;
        Status = Enabled ? ScreenshotStatus.Waiting : ScreenshotStatus.Restoring;
    }

    private void Redraw(long now)
    {
        _pending = false;
        _requests++;
        _notBefore = now + 1500;
        try
        {
            bool chatOk = _chat?.Apply(Enabled) != false;
            _checkChatAt = now + 600;
            _gui!.RequestRedraw();
            if (!chatOk)
            {
                _pending = _requests < 2;
                Status = ScreenshotStatus.Check;
                Warn("chat visibility could not be confirmed");
            }
            else Status = Enabled ? ScreenshotStatus.Waiting : ScreenshotStatus.Off;
        }
        catch (Exception)
        {
            _pending = _requests < 2;
            Status = ScreenshotStatus.Check;
            Warn("redraw request failed");
        }
    }

    public void Update()
    {
        if (_disposed || (!Enabled && !_pending)) return;
        var scene = Current();
        Tick(scene.Actor, scene.Ready, Environment.TickCount64);
    }

    internal void Tick(ulong actor, bool ready, long now)
    {
        if (_disposed || (!Enabled && !_pending)) return;
        if (Enabled && actor != 0 && actor != _owner)
        {
            Set(false, actor, ready, now);
            return;
        }
        if (!ready || actor == 0)
        {
            if (_wasReady) Schedule(now);
            _wasReady = false;
            return;
        }
        _wasReady = true;
        if (Enabled && !_pending && _chat != null && now >= _checkChatAt)
        {
            _checkChatAt = now + 1000;
            if (!_chat.Hidden()) Status = ScreenshotStatus.Check;
        }
        if (now < _notBefore) return;
        if (_pending) Redraw(now);
        else if (Enabled && Status == ScreenshotStatus.Waiting)
        {
            // A hidden/empty layer might never produce a full event. No polling redraw loop.
            if (_requests < 2) Redraw(now);
            else Status = ScreenshotStatus.Check;
        }
    }

    private void ZoneChanged(uint _)
    {
        if (!_disposed && (Enabled || _pending)) Schedule(Environment.TickCount64 + 250);
    }

    private void Filter(INamePlateUpdateContext context, IReadOnlyList<INamePlateUpdateHandler> handlers)
    {
        if (!Enabled) return;
        _failedPass = false;
        for (int i = 0; i < handlers.Count; ++i)
        {
            INamePlateUpdateHandler h;
            try
            {
                h = handlers[i];
                if (h == null) { Partial(); continue; }
                if (h.NamePlateKind != NamePlateKind.PlayerCharacter) continue;
            }
            catch (Exception) { Partial(); continue; }

            // If another plugin has already removed a field, still try the other two.
            try { h.RemoveName(); } catch (Exception) { Partial(); }
            try { h.RemoveTitle(); } catch (Exception) { Partial(); }
            try { h.RemoveFreeCompanyTag(); } catch (Exception) { Partial(); }
        }
    }

    private void Partial()
    {
        _failedPass = true;
        Status = ScreenshotStatus.Check;
        Warn("plate update incomplete, check image before sharing");
    }

    private void AfterUpdate(INamePlateUpdateContext context, IReadOnlyList<INamePlateUpdateHandler> handlers)
    {
        if (!Enabled || _failedPass || _pending || !_wasReady) return;
        try
        {
            if (handlers.Count > 0 && context.IsFullUpdate)
                Status = _chat?.Hidden() == false ? ScreenshotStatus.Check : ScreenshotStatus.Refreshed;
        }
        catch (Exception)
        {
            Status = ScreenshotStatus.Check;
            Warn("redraw confirmation unavailable");
        }
    }

    private void Detach()
    {
        Enabled = false;
        _owner = 0;
        if (!_attached) return;
        _attached = false;
        try { _gui!.OnNamePlateUpdate -= Filter; } catch (Exception) { Warn("filter removal failed"); }
        try { _gui!.OnPostNamePlateUpdate -= AfterUpdate; } catch (Exception) { Warn("status callback removal failed"); }
    }

    private void Logout(int type, int code) => ResetSession();

    private void ResetSession()
    {
        if (_disposed || (!Enabled && !_pending)) return;
        Detach();
        _pending = _chat?.Apply(false) == false;
        _requests = 0;
        Status = _pending ? ScreenshotStatus.Restoring : ScreenshotStatus.Off;
    }

    private void Unbind()
    {
        if (!_bound || _client == null) return;
        _bound = false;
        try { _client.Login -= ResetSession; } catch (Exception) { Warn("login cleanup failed"); }
        try { _client.Logout -= Logout; } catch (Exception) { Warn("logout cleanup failed"); }
        try { ClientStateEventCompat.UnsubscribeTerritoryChanged(_client, ZoneChanged); }
        catch (Exception) { Warn("territory cleanup failed"); }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        bool redraw = (Enabled || _pending) && _wasReady;
        Detach();
        Unbind();
        if (redraw) Redraw(Environment.TickCount64);
        else if (_chat?.Apply(false) == false) Warn("chat restore unavailable");
        _pending = false;
    }
}
