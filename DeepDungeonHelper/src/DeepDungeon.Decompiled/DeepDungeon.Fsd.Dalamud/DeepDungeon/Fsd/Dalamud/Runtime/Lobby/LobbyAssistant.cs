#nullable enable
using System;
using System.Threading;
using DeepDungeon.Fsd.Runtime;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Lobby;

// Login is independent from both the run host and the anti-idle feature.
// Drive UI only on the framework thread. Logout never initiates a new run.
internal sealed class LobbyAssistant : IDisposable
{
#if DDH_TW
    internal const bool UseListRefresh=true;
#else
    internal const bool UseListRefresh=false;
#endif
    private readonly LobbyLoginPlan _plan=new();
    private readonly LobbyClientUi _ui=new();
    private readonly LobbyErrorGuard _guard=new();
    private bool _watching,_hasSetup,_fault,_disposed,_onlyGuardPressed;
    private long _nextRead, _nextOnlineCheck;
    private int _lost;
    private long _recentConnection;
    private RejoinPhase _reported;
    private string? _targetSetting;
    private bool _activeLogin;

    internal bool GuardReady => _guard.Ready;
    internal bool GuardFailed => _guard.Unavailable;
    internal bool LoginFault => _fault;


    private void Logout(int type,int code)
    {
        if (LobbyMessages.Dropped(code)) Interlocked.Exchange(ref _lost,1);
    }

    private void Watch(bool value)
    {
        if (value==_watching) return;
        if (value) Service.ClientState.Logout+=Logout;
        else Service.ClientState.Logout-=Logout;
        _watching=value;
    }

    private void Trace()
    {
        if (_reported==_plan.Phase) return;
        _reported=_plan.Phase;
        Service.Log.Information($"[DDH lobby] phase={_plan.Phase} reason={_plan.Reason} attempt={_plan.Attempts}");
    }

    internal void Update(FsdSettings settings)
    {
        if (_disposed) return;
        bool login=settings.AutoLoginOnTitle;
        bool protect=settings.KeepClientOnLobbyError;
        if (!login && !protect && !_hasSetup) return;
        long now=Environment.TickCount64;
        try
        {
            _guard.Configure(protect);
            bool setup=!_hasSetup || login!=_activeLogin || _targetSetting!=settings.LobbyCharacterId;
            if (!login && !protect)
            {
                Watch(false);
                _hasSetup=_activeLogin=_fault=false;
                _plan.Setup(default,false,0,now);
                _targetSetting=null;
                return;
            }
            var client=Service.ClientState;
            bool online=client.IsLoggedIn;
            if (setup)
            {
                _activeLogin=login;
                _targetSetting=settings.LobbyCharacterId;
                _fault=_onlyGuardPressed=false;
                _nextRead=_recentConnection=0;
                Interlocked.Exchange(ref _lost,0);
                bool valid=LoginCharacter.TryRead(_targetSetting,out var target);
                _plan.Setup(login && valid ? target:default,online,online?Service.PlayerState.ContentId:0,now);
                Watch(_plan.Target.Valid);
                _hasSetup=true;
            }
            if (_fault) return;
            int row=_guard.TakeNotice();
            if (row!=0)
            {
                _recentConnection=now;
                Service.Log.Information($"[DDH lobby] connection notice row={row} redirect={row!=LobbyMessages.Lost}");
            }
            bool lost=Interlocked.Exchange(ref _lost,0)!=0;
            if (lost) _recentConnection=now;
            if (online)
            {
                if (_plan.Target.Valid)
                {
                    if (_plan.Phase!=RejoinPhase.Online)
                    {
                        _recentConnection=0;
                        _onlyGuardPressed=false;
                    }
                    _plan.Online(Service.PlayerState.ContentId,now);
                    Trace();
                }
                if(now<_nextOnlineCheck) return;
                _nextOnlineCheck=now+600;
                bool owns=_plan.Target.Valid && Service.PlayerState.ContentId==_plan.Target.Id;
                var notice=_ui.DisconnectNotice(owns,_guard.Ready);
                if (notice==LobbyPrompt.None) _onlyGuardPressed=false;
                else if (!_onlyGuardPressed && _ui.DismissDisconnect(notice))
                {
                    _recentConnection=now;
                    _onlyGuardPressed=true;
                    Service.Log.Information($"[DDH lobby] network notice before logout kind={notice}");
                }
                return;
            }
            bool interrupted=_recentConnection!=0 && now-_recentConnection<=10000;
            if (_plan.Phase==RejoinPhase.Online)
            {
                _plan.Offline(interrupted,now);
                _nextRead=0;
                Trace();
            }
            if (now<_nextRead || Service.LocalPlayer!=null) return;
            _nextRead=now+250;
            var view=_ui.Read(_plan.Target,_plan.Phase is RejoinPhase.Confirming or RejoinPhase.Entering or RejoinPhase.Queued);
            if (view.Prompt==LobbyPrompt.None) _onlyGuardPressed=false;
            else if (_onlyGuardPressed && view.Prompt is LobbyPrompt.Connection or LobbyPrompt.LobbyError) return;
            // With just the first toggle, acknowledge only a verified lobby
            // failure. Never open the character list or choose a character.
            if (!_plan.Target.Valid || _plan.Phase==RejoinPhase.Stopped)
            {
                if (_guard.Ready && !_onlyGuardPressed && view.Prompt==LobbyPrompt.LobbyError)
                {
                    _onlyGuardPressed=true;
                    _ui.Dispatch(RejoinAction.Acknowledge,default,view);
                }
                return;
            }
            var action=_plan.Tick(view,_guard.Ready,now,legacyList:UseListRefresh);
            if (action!=RejoinAction.None)
            {
                if (!_ui.Dispatch(action,_plan.Target,view)) _plan.Stop("ui-changed",now);
                else Service.Log.Information($"[DDH lobby] action={action} prompt={view.Prompt} attempt={_plan.Attempts}");
            }
            Trace();
        }
        catch(Exception ex)
        {
            if(!_fault) Service.Log.Warning($"[DDH lobby] stopped safely ({ex.GetType().Name})");
            _fault=true;
            _plan.Stop("client-unavailable",now);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed=true;
        try { Watch(false); }
        finally { _guard.Dispose(); }
    }
}
