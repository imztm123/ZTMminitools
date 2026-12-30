#nullable enable
using System.Reflection;
using Dalamud.Game.Gui.NamePlate;
using Dalamud.Plugin.Services;
using DeepDungeon.Fsd.Dalamud;
using Xunit;
using Handler = Dalamud.Game.Gui.NamePlate.INamePlateUpdateHandler;
using Update = Dalamud.Plugin.Services.INamePlateGui.OnPlateUpdateDelegate;

namespace FsdInteractionChecks;

public sealed class ScreenshotModeTests : IDisposable
{
    public class Endpoint : DispatchProxy
    {
        internal readonly Dictionary<string,Delegate?> Events = new();
        internal NamePlateKind Kind;
        internal bool Full;
        internal string? Fail;
        internal int Redraws;
        internal readonly List<string> Calls = new();
        internal int Count(string name) => Events.GetValueOrDefault(name)?.GetInvocationList().Length ?? 0;

        protected override object? Invoke(MethodInfo? method, object?[]? args)
        {
            string name = method!.Name;
            if (name == Fail) throw new InvalidOperationException("private marker, never log");
            if (name.StartsWith("add_") || name.StartsWith("remove_"))
            {
                string key = name[(name.IndexOf('_')+1)..];
                var previous = Events.GetValueOrDefault(key);
                var listener = (Delegate)args![0]!;
                Events[key] = name.StartsWith("add_") ? Delegate.Combine(previous, listener)
                    : Delegate.Remove(previous, listener);
                return null;
            }
            switch (name)
            {
                case "get_NamePlateKind": return Kind;
                case "get_IsFullUpdate": return Full;
                case "RequestRedraw": ++Redraws; return null;
                case "RemoveName": case "RemoveTitle": case "RemoveFreeCompanyTag":
                    Calls.Add(name);
                    return null;
                default:
                    Calls.Add("unexpected:" + name);
                    throw new InvalidOperationException(name);
            }
        }

        internal void Zone()
        {
            var callback = Events["TerritoryChanged"]!;
            var arg = callback.GetType().GetMethod("Invoke")!.GetParameters()[0].ParameterType;
            callback.DynamicInvoke(Convert.ChangeType(613, arg));
        }
    }

    private readonly INamePlateGui _gui = DispatchProxy.Create<INamePlateGui,Endpoint>();
    private readonly IClientState _client = DispatchProxy.Create<IClientState,Endpoint>();
    private readonly INamePlateUpdateContext _ctx = DispatchProxy.Create<INamePlateUpdateContext,Endpoint>();
    private readonly List<string> _warnings = new();
    private readonly ScreenshotMode _mode;
    private Endpoint Gui => (Endpoint)_gui;
    private Endpoint Client => (Endpoint)_client;
    private static Handler Plate(NamePlateKind kind)
    {
        var h = DispatchProxy.Create<Handler,Endpoint>();
        ((Endpoint)h).Kind = kind;
        return h;
    }
    private static readonly string[] Removed = { "RemoveName", "RemoveTitle", "RemoveFreeCompanyTag" };

    public ScreenshotModeTests() => _mode = new(_gui,_client,_warnings.Add);
    public void Dispose() => _mode.Dispose();

    private void Send(bool full, params Handler[] rows)
    {
        ((Endpoint)_ctx).Full = full;
        foreach (string name in new[] { "OnNamePlateUpdate", "OnPostNamePlateUpdate" })
            ((Update?)Gui.Events.GetValueOrDefault(name))?.Invoke(_ctx,rows);
    }

    [Fact]
    public void All_kinds_filtered_by_current_kind_only_and_no_other_fields_written()
    {
        Assert.False(_mode.Enabled);
        Assert.Equal(0, Gui.Redraws);
        _mode.Set(true,7,true,0);
        var kinds = Enum.GetValues<NamePlateKind>().Append((NamePlateKind)255).ToArray();
        var handlers = kinds.Select(Plate).ToArray();
        Send(true,handlers);
        for (int i=0; i<handlers.Length; ++i)
            Assert.Equal(kinds[i]==NamePlateKind.PlayerCharacter ? Removed : Array.Empty<string>(),
                ((Endpoint)handlers[i]).Calls);
        Assert.Empty(_warnings);
        Assert.Equal(ScreenshotStatus.Refreshed,_mode.Status);
        Assert.Equal(1,Gui.Redraws);
        Assert.Empty(Gui.Calls);
    }

    [Fact]
    public void New_player_incremental_update_and_recycled_slot()
    {
        _mode.Set(true,9,true,10);
        Send(true);
        var h = Plate(NamePlateKind.PlayerCharacter);
        var p = (Endpoint)h;
        Send(false,h);
        Assert.Equal(Removed,p.Calls);
        Assert.Equal(ScreenshotStatus.Waiting,_mode.Status);
        p.Calls.Clear();
        p.Kind = NamePlateKind.BattleNpcFriendly;
        Send(false,h);
        Assert.Empty(p.Calls);
        p.Kind = NamePlateKind.PlayerCharacter;
        Send(true,h);
        Assert.Equal(Removed,p.Calls);
        Assert.Equal(ScreenshotStatus.Refreshed,_mode.Status);
        Assert.Equal(1,Gui.Redraws);
    }

    [Theory]
    [InlineData("get_NamePlateKind")]
    [InlineData("RemoveName")]
    [InlineData("RemoveTitle")]
    [InlineData("RemoveFreeCompanyTag")]
    public void A_fault_is_local_and_throttled_without_logging_the_payload(string fault)
    {
        _mode.Set(true,12345,true,0);
        var bad = Plate(NamePlateKind.PlayerCharacter);
        ((Endpoint)bad).Fail = fault;
        var next = Plate(NamePlateKind.PlayerCharacter);
        for (int i=0;i<50;i++) Send(true,null!,bad,next);
        Assert.Equal(150,((Endpoint)next).Calls.Count);
        if (fault=="get_NamePlateKind") Assert.Empty(((Endpoint)bad).Calls);
        else
        {
            var calls=((Endpoint)bad).Calls;
            Assert.Equal(100,calls.Count);
            Assert.DoesNotContain(fault,calls);
        }
        Assert.Equal(ScreenshotStatus.Check,_mode.Status);
        var warning=Assert.Single(_warnings);
        Assert.DoesNotContain("private marker",warning);
        Assert.DoesNotContain("12345",warning);
        Assert.Equal(1,Gui.Redraws);
    }

    [Fact]
    public void Disabled_and_disposed_handlers_cannot_filter_even_if_a_callback_was_queued()
    {
        for (int i=0;i<25;i++)
        {
            _mode.Set(true,7,true,i*10);
            _mode.Set(true,7,true,i*10);
            Assert.Equal(1,Gui.Count("OnNamePlateUpdate"));
            Assert.Equal(1,Gui.Count("OnPostNamePlateUpdate"));
            var stale = (Update)Gui.Events["OnNamePlateUpdate"]!;
            _mode.Set(false,7,true,i*10+1);
            _mode.Set(false,7,true,i*10+2);
            var off = Plate(NamePlateKind.PlayerCharacter);
            stale(_ctx,new[] {off});
            Assert.Empty(((Endpoint)off).Calls);
            Assert.Equal(0,Gui.Count("OnNamePlateUpdate"));
            Assert.Equal(0,Gui.Count("OnPostNamePlateUpdate"));
        }
        Assert.Equal(50,Gui.Redraws);
        _mode.Set(true,7,true,300);
        _mode.Dispose();
        _mode.Dispose();
        Assert.Equal(52,Gui.Redraws);
        Assert.False(_mode.Enabled);
        Assert.All(Client.Events.Values,Assert.Null);
        Assert.All(Gui.Events.Values,Assert.Null);
    }

    [Fact]
    public void Zone_load_defers_then_rebuilds_once_until_next_full_event()
    {
        _mode.Set(true,7,true,100);
        Send(true,Plate(NamePlateKind.PlayerCharacter));
        Client.Zone();
        long t=Environment.TickCount64+1000;
        _mode.Tick(0,false,t);
        _mode.Tick(0,false,t+1000);
        Assert.True(_mode.Enabled);
        Assert.Equal(1,Gui.Redraws);
        _mode.Tick(7,true,t+2000);
        Assert.Equal(2,Gui.Redraws);
        Send(true,Plate(NamePlateKind.PlayerCharacter));
        _mode.Tick(7,true,t+20000);
        Assert.Equal(2,Gui.Redraws);
        Assert.Equal(1,Gui.Count("OnNamePlateUpdate"));
        _mode.Set(false,7,false,t+21000);
        Assert.Equal(ScreenshotStatus.Restoring,_mode.Status);
        _mode.Tick(7,true,t+22000);
        Assert.Equal(3,Gui.Redraws);
        Assert.False(_mode.Enabled);
    }

    [Fact]
    public void No_forced_visibility_when_service_or_redraw_confirmation_is_missing()
    {
        using var missing = new ScreenshotMode(null,_client,_warnings.Add);
        missing.Set(true,7,true,0);
        Assert.False(missing.Enabled);
        Assert.Equal(ScreenshotStatus.Unavailable,missing.Status);
        _mode.Set(true,7,false,0);
        for (int t=0;t<5000;t++) _mode.Tick(0,false,t);
        Assert.Equal(0,Gui.Redraws);
        for (int t=5000;t<50000;t++) _mode.Tick(7,true,t);
        Assert.Equal(2,Gui.Redraws);
        Assert.Equal(ScreenshotStatus.Check,_mode.Status);
    }

    [Fact]
    public void Failed_hookup_does_not_leave_a_live_filter()
    {
        Gui.Fail = "add_OnPostNamePlateUpdate";
        _mode.Set(true,7,true,0);
        Assert.False(_mode.Enabled);
        Assert.Equal(ScreenshotStatus.Unavailable,_mode.Status);
        Assert.Equal(0,Gui.Count("OnNamePlateUpdate"));
        Assert.Equal(0,Gui.Redraws);
        Assert.All(Client.Events.Values,Assert.Null);
    }

    [Fact]
    public void Redraw_exception_remains_unverified_and_recovers_without_spam()
    {
        Gui.Fail="RequestRedraw";
        _mode.Set(true,7,true,0);
        Assert.Equal(ScreenshotStatus.Check,_mode.Status);
        Gui.Fail=null;
        _mode.Tick(7,true,1600);
        Assert.Equal(ScreenshotStatus.Waiting,_mode.Status);
        Send(true,Plate(NamePlateKind.PlayerCharacter));
        Assert.Equal(ScreenshotStatus.Refreshed,_mode.Status);
        Assert.Equal(1,Gui.Redraws);
        Assert.Single(_warnings);
    }

    [Fact]
    public void Logout_login_and_character_change_start_visible()
    {
        _mode.Set(true,0,false,0);
        Assert.False(_mode.Enabled);
        _mode.Set(true,7,true,1);
        Client.Events["Logout"]!.DynamicInvoke(0,0);
        Assert.False(_mode.Enabled);
        Assert.Equal(0,Gui.Count("OnNamePlateUpdate"));
        Client.Events["Login"]!.DynamicInvoke();
        Assert.False(_mode.Enabled);
        _mode.Set(true,7,true,3);
        _mode.Tick(8,true,4);
        Assert.False(_mode.Enabled);
        Assert.Equal(0,Gui.Count("OnNamePlateUpdate"));
        Assert.Equal(0,Gui.Count("OnPostNamePlateUpdate"));
    }

    [Fact]
    public void Missing_handler_does_not_report_a_verified_full_frame()
    {
        _mode.Set(true,7,true,0);
        Send(true,null!,Plate(NamePlateKind.Treasure));
        Assert.Equal(ScreenshotStatus.Check,_mode.Status);
        Assert.Single(_warnings);
        Send(true,Plate(NamePlateKind.PlayerCharacter));
        Assert.Equal(ScreenshotStatus.Refreshed,_mode.Status);
    }

    [Fact]
    public void Client_subscription_failure_does_not_keep_partial_callbacks()
    {
        var broken = DispatchProxy.Create<IClientState,Endpoint>();
        var endpoint = (Endpoint)broken;
        endpoint.Fail="add_TerritoryChanged";
        using var unavailable = new ScreenshotMode(_gui,broken,_warnings.Add);
        Assert.Equal(ScreenshotStatus.Unavailable,unavailable.Status);
        Assert.False(unavailable.Enabled);
        Assert.All(endpoint.Events.Values,Assert.Null);
        Assert.Equal(0,Gui.Count("OnNamePlateUpdate"));
        Assert.Single(_warnings);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Chat_is_balanced_only_if_DDH_hid_it(bool initiallyVisible)
    {
        bool visible = initiallyVisible;
        var actions = new List<bool>();
        var chat = new ScreenshotChat(()=>visible, show => { actions.Add(show); visible=show; return true; });
        using var mode = new ScreenshotMode(_gui,_client,_warnings.Add,chat);
        mode.Set(true,11,true,0);
        Assert.False(visible);
        mode.Tick(11,true,2000);
        Client.Zone();
        mode.Tick(11,true,Environment.TickCount64+3000);
        Assert.Equal(initiallyVisible ? 1 : 0,actions.Count);
        mode.Set(false,11,true,4000);
        Assert.Equal(initiallyVisible,visible);
        Assert.Equal(initiallyVisible ? new[] {false,true} : Array.Empty<bool>(),actions);
        Assert.False(chat.Owned);
    }

    [Theory]
    [InlineData("logout")]
    [InlineData("dispose")]
    [InlineData("switch")]
    public void Chat_restored_on_detach(string reason)
    {
        bool visible = true;
        var chat = new ScreenshotChat(()=>visible, show => {visible=show;return true;});
        using var mode = new ScreenshotMode(_gui,_client,_warnings.Add,chat);
        mode.Set(true,11,true,0);
        Assert.False(visible);
        if (reason=="logout") Client.Events["Logout"]!.DynamicInvoke(0,0);
        if (reason=="dispose") mode.Dispose();
        if (reason=="switch") mode.Tick(12,true,300);
        Assert.True(visible);
        Assert.False(chat.Owned);
    }

    [Fact]
    public void Missing_chat_never_triggers_a_blind_show_and_keeps_the_player_filter()
    {
        int calls = 0;
        var chat = new ScreenshotChat(()=>null, _=>{++calls;return true;});
        using var mode = new ScreenshotMode(_gui,_client,_warnings.Add,chat);
        mode.Set(true,3,true,2);
        var player=Plate(NamePlateKind.PlayerCharacter);
        Send(true,player);
        Assert.Equal(Removed,((Endpoint)player).Calls);
        Assert.Equal(ScreenshotStatus.Check,mode.Status);
        mode.Set(false,3,true,3);
        Assert.Equal(0,calls);
    }
}
