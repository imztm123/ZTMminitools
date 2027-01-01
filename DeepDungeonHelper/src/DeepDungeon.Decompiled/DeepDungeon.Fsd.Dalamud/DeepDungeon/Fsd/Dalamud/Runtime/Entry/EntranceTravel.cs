#nullable enable
using System;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.moveHelper;
using DeepDungeon.Fsd.Runtime;
using DeepDungeon.SmartDiveTp;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.Game.UI;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Entry;

// One unsupported-quick-travel fallback is emitted per travel operation.
// RecheckApproach starts another approach, not another travel operation.
internal sealed class EntranceTravelFallbackGuard
{
    private bool _claimed;
    internal bool Claimed => _claimed;
    internal bool TryClaim(bool requested, bool supported)
    {
        if (_claimed || !requested || supported) return false;
        _claimed=true;
        return true;
    }
    internal void Reset() => _claimed=false;
}

// Scoped to the pre-entry part of a single run. No travel during a duty,
// settlement, save cleanup or a trip back from a grip vendor.
internal sealed class EntranceTravel : IDisposable
{
    private EntranceRouteState _state=new();
    internal EntranceNpcRetry NpcRetry { get; private set; } = new();
    internal bool CanWalkCloser => _enabled && !_skip && Ready && _state.HandedOff && !_disposed;
    private PreparedEntranceCleanup _preparedCleanup=new();
    private string? _blockReason;
    private int _entryFloor;
    private string? _origin;
    private EntranceFlight _flight=new();
    private readonly OrthosEntranceTransfer _transfer=new();
    private long _flightProbeAt, _guideLoadAt;
    private FlightMesh _flightMesh;
    private bool _flightStarted;
    private readonly EntranceNavigation _path=new(VNav.MeshRouter);
    private (EntrancePath Step,long Request,int Attempts,bool Moved)? _lastPath;
    private long _nextPathReport;
    private EntranceRoute _route;
    private ulong _owner;
    private uint _job;
    private bool _enabled, _skip, _disposed;
    private Vector3? _verifiedNpc;
    private long _commencedUntil;
    internal void Commenced() => _commencedUntil=Environment.TickCount64+60000;
    private bool _queueObserved;
    internal bool KeepHandshake => _state.HandedOff &&
        (NpcRetry.Walking || _queueObserved && _last==EntranceStep.Load || Environment.TickCount64<_commencedUntil);
    private long _started, _nextRead, _nextPartyCheck, _missingSince;
    private EntranceStep? _last;
    private string? _roster;
    private int _expected, _actual;
    private EntrancePartyScan _scan;
    private (EntranceStep Step,string Phase,int Actual,int Expected,EntrancePartyScan Scan)? _logState;
    private long _nextTrace;
    internal const float SmartDiveFlightThreshold = 75f;
    private const long SmartDiveSettleMs = 2500;
    private bool _smartDiveAttempted, _smartDiveSent, _flightNavigationDecided, _flightNavigationMode;
    private long _smartDiveSentAt;
    private string? _smartDiveNote;
    private readonly EntranceTravelFallbackGuard _quickFallback=new();
    private DdhSmartDiveTpEnvironment? _smartDiveEnvironment;
    private SmartDiveTpService? _smartDiveService;
    internal bool Ready {get;private set;}
    internal string? Mini {get;private set;}

    internal static bool SmartDiveTpSupported
    {
        get
        {
            return true;
        }
    }

    internal static bool RequestsSmartDiveTp(FsdSettings settings) =>
        settings.SmartDiveTpEnabled || settings.EntranceTravelMode == DeepDungeonTravelMode.SmartDiveTp;

    internal static bool QuickTravelFallbackRequested(FsdSettings settings) =>
        RequestsSmartDiveTp(settings) && !SmartDiveTpSupported;

    internal static bool UseSmartDiveTp(FsdSettings settings) =>
        SmartDiveTpSupported && RequestsSmartDiveTp(settings);

    // Known modes are always accepted: an unsupported quick-travel preference
    // falls back to normal navigation once. Only malformed enum values stop
    // before any aetheryte fee is paid. In-duty takeovers still bypass this.
    internal static string? SelectionError(FsdSettings settings, bool inDuty)
    {
        if (inDuty || !settings.AutoTravelToEntrance) return null;
        if (settings.EntranceTravelMode is DeepDungeonTravelMode.Normal or DeepDungeonTravelMode.SmartDiveTp)
            return null;
        return L10n.Text("无法识别出行方式。请在「设置 → 探索设置」重新选择，或关闭自动前往。",
            "Unknown travel mode. Choose a mode in Settings → Run settings or turn off automatic travel.");
    }

    internal static string? QuickTravelFallbackMessage(FsdSettings settings) =>
        QuickTravelFallbackRequested(settings)
            ? L10n.Text("台服目前不支援快速傳送，將自動改用常規導航（水晶傳送＋Navex/vnavmesh）。",
                "Quick travel is unavailable on TW; DDH will use normal navigation (aetheryte travel + Navex/vnavmesh).")
            : null;

    private static string ModeName(DeepDungeonTravelMode mode) => mode switch
    {
        DeepDungeonTravelMode.Normal => "Normal",
        DeepDungeonTravelMode.SmartDiveTp => "SmartDiveTp",
        _ => ((int)mode).ToString()
    };

    private static string? TwBuild
    {
        get
        {
#if DDH_TW
            return DeepDungeon.Fsd.Dalamud.TwTrace.BuildTag;
#else
            return null;
#endif
        }
    }

    internal void Begin(RunContext ctx,FarmingSession session)
    {
        var plan=session.Plan;
        _entryFloor=session.NextFloor;
        _origin=TeamLobbyStatus.Source(session);
        _state=new();
        NpcRetry=new();
        _preparedCleanup=new();
        _blockReason=null;
        _verifiedNpc=null;
        _nextRead=_nextPartyCheck=_commencedUntil=_missingSince=_nextTrace=0;
        _queueObserved=Ready=false;
        _last=null;
        _logState=null;
        _expected=plan.IsTeam && plan.MemberCount is >=1 and <=3 ? plan.MemberCount+1 : 0;
        _actual=0;
        _scan=default;
        _enabled=ctx.Configuration.AutoTravelToEntrance;
        _quickFallback.Reset();
        ResetSmartDiveAttempt();
        _skip=!EntranceRouteState.Applies(plan,ctx.Duty.IsInDuty) || (!_enabled && !plan.FixedParty.Enabled);
        if(_skip)
        {
            // An in-duty party takeover can request a checkpoint in this very
            // set. The post-clear member read still needs the original owner.
            if(plan.IsSavedClimb && plan.IsTeam && ctx.Duty.IsInDuty)
            {
                _owner=session.ResumeCharacter ?? Service.PlayerState.ContentId;
                _job=Service.LocalPlayer?.ClassJob.RowId ?? 0;
            }
            Ready=true;
            return;
        }
        _started=Environment.TickCount64;
        _owner=session.ResumeCharacter ?? Service.PlayerState.ContentId;
        _job=Service.LocalPlayer?.ClassJob.RowId ?? 0;
        _roster=plan.TeamRoster;
        if(!EntranceRoute.TryGet(plan.DungeonId,out _route) || _owner==0)
            Stop(ctx,L10n.Text("无法确认入口或角色，未执行传送。","Entrance or character unavailable. Travel cancelled."));
    }

    // The target may leave object range between verification and interaction.
    // Re-enter the same travel session without another paid teleport.
    internal bool RecheckApproach()
    {
        if(_skip || _disposed || !_enabled || !_state.HandedOff)return false;
        NpcRetry.ClearAttempts();
        _state.Recheck();
        _flight=new();
        _flightProbeAt=0;
        _flightStarted=false;
        _verifiedNpc=null;
        _nextRead=_nextPartyCheck=_commencedUntil=0;
        _started=Environment.TickCount64;
        _queueObserved=Ready=false;
        _scan=default;
        ResetSmartDiveAttempt();
        return true;
    }

    private void ResetSmartDiveAttempt()
    {
        _smartDiveAttempted=false;
        _smartDiveSent=false;
        _flightNavigationDecided=false;
        _flightNavigationMode=false;
        _smartDiveSentAt=0;
        _smartDiveNote=null;
    }

    internal bool Update(RunContext ctx,FarmingPlan plan)
    {
        if(_disposed || ctx.Token.IsCancellationRequested || ctx.StatusIsError)
        {
            if (NpcRetry.Walking) { Release(); NpcRetry.Finish(); }
            return false;
        }
        if (NpcRetry.Walking && WalkCloser(ctx, plan)) return false;
        if(_skip || ctx.Duty.IsInDuty || Ready && !plan.FixedParty.Enabled)
        {
            Release();
            Mini=null;
            return Ready=true;
        }
        if (_enabled && !_state.HandedOff && SelectionError(ctx.Configuration, ctx.Duty.IsInDuty) is { } error)
            return Stop(ctx, error);
        try
        {
            long now=Environment.TickCount64;
            var player=Service.LocalPlayer;
            if(_state.HandedOff && now<_commencedUntil)
            {
                // Only a successfully dispatched, matching duty confirmation
                // arms this. Loading must not discard an accepted team nonce.
                Mini=null;
                return Ready=true;
            }
            if(ctx.Duty.IsTransitioning || ctx.Duty.StateReadFailed || DutyState.IsClientTransitioning ||
                player==null || !Service.ClientState.IsLoggedIn || Service.PlayerState.ContentId==0)
            {
                _state.Next(now,_route,0,false,true,true,false,false,default,null,false,false);
                _nextPartyCheck=0;
                return Wait(ctx,EntranceStep.Load,L10n.Text("等待地图与角色载入","Loading area"));
            }
            if(player.ClassJob.RowId==0)
                return Wait(ctx,EntranceStep.Load,L10n.Text("等待职业载入","Loading job"),phase:"local-job");
            if(_owner!=Service.PlayerState.ContentId || _job!=0 && player.ClassJob.RowId!=_job ||
                plan.DungeonId!=_route.Area || player.IsDead)
                return Stop(ctx,L10n.Text("角色、职业或探索状态已变化，停止前往入口。","Character, job or run changed. Travel stopped."));
            uint zone=Service.ClientState.TerritoryType;
            if(zone==0)return Wait(ctx,EntranceStep.Load,L10n.Text("等待地图载入","Loading area"));
            if(!ctx.Configuration.AutoTravelToEntrance)_enabled=false;
            if(!_enabled && !plan.FixedParty.Enabled)
            {
                Release();Mini=null;
                return Ready=true;
            }
            if(!Ready && now-_started>EntranceRouteState.TravelTimeoutMs)
                return Stop(ctx,L10n.Text("前往入口或等待集合超时，请核对地图、分区与队员位置。","Entrance timeout. Check map, instance and party positions."));
            if(now<_nextRead && !Service.Condition[ConditionFlag.InCombat])return Ready;
            _nextRead=now+120;
            bool leader=plan.FixedParty.Enabled && plan.FixedParty.Role==FixedPartyRole.Leader;
            bool mustCheck=plan.FixedParty.Enabled && (now>=_nextPartyCheck || leader && zone==_route.Zone);
            TeamRoster actual=default;
            if(mustCheck)
            {
                _scan=default;
                _actual=Service.PartyList.Length;
                // Remote jobs can be unavailable while travelling. Require a full
                // reading once at the entrance, including manual travel.
                bool approaching=!_state.HandedOff && (zone!=_route.Zone ||
                    Vector3.DistanceSquared(player.Position,_route.Origin)>100f);
                if(!TeamRoster.TryRead(plan.Mode,plan.FixedParty.Role,out actual,out var reason,
                    allowUnloadedJobs:approaching))
                {
                    if(reason is TeamRoster.LoadingJob or TeamRoster.LoadingParty)
                    {
                        bool jobs=reason==TeamRoster.LoadingJob;
                        InvalidateParty(jobs?"job-loading":"roster");
                        return Wait(ctx,EntranceStep.Gather,jobs
                            ? L10n.Text("等待队员职业加载","Loading party jobs")
                            : L10n.Text("等待队伍信息","Checking party"));
                    }
                    _scan=EntrancePartyScan.Pending(reason==TeamRoster.WrongJob?"job":"identity");
                    return Stop(ctx,reason);
                }
                if(string.IsNullOrEmpty(_roster))_roster=actual.Key;
                if(!EntrancePartyScan.TryBind(actual,_roster,_actual,ref _expected))
                {
                    _scan=EntrancePartyScan.Pending("roster-changed");
                    return Stop(ctx,L10n.Text("队伍成员或队长发生变化，已停止。","Party or leader changed. Run stopped."));
                }
                _nextPartyCheck=now+250;
            }
            // Once the game has accepted a queue do not interfere with transitions.
            var flags=Service.Condition;
            if(_state.HandedOff && (Ready || _queueObserved) && (flags[ConditionFlag.WaitingForDuty] || flags[ConditionFlag.InDutyQueue] ||
                DeepDungeonUi.IsAddonVisible("ContentsFinderConfirm")))
            {
                _queueObserved=true;
                Mini=null;
                return Ready=true;
            }
            _queueObserved=false;
            if(flags[ConditionFlag.BoundByDuty] || flags[ConditionFlag.BoundByDuty56] ||
                flags[ConditionFlag.BoundByDuty95] || flags[ConditionFlag.InDeepDungeon] || Service.ClientState.IsPvP)
                return Stop(ctx,L10n.Text("当前副本或区域不允许前往迷宫入口。","Leave the current duty or area before travelling."));
            Vector3? npc=null;
            float? yaw=null;
            if(zone==_route.Zone)
            {
                var obj=NpcInteractionGuard.FindByBaseId(_route.Npc);
                if(obj!=null && _route.MatchesNpc(obj.BaseId,obj.Position))
                {
                    npc=obj.Position;
                    yaw=obj.Rotation;
                }
            }
            if(zone==_route.Zone && npc==null && !_state.HandedOff &&
                Vector3.DistanceSquared(player.Position,_route.Origin)<100f && !Blocked())
            {
                if(_missingSince==0)_missingSince=now;
                if(now-_missingSince>20000)
                    return Stop(ctx,L10n.Text("已到入口区域，未找到可交互的 NPC。请确认解锁任务与分区。","No entrance NPC found. Check unlocks and instance."));
            }
            else _missingSince=0;
            // During the owned NPC dialogue its targetable bit can disappear.
            // Only a previously confirmed position can bridge this interval.
            if(_state.HandedOff && zone==_route.Zone && npc==null && Blocked() &&
                _verifiedNpc is { } known && EntranceRoute.Near(player.Position,known))npc=known;
            if(leader && mustCheck)
                _scan=npc.HasValue ? CheckParty(actual,plan.Mode,npc.Value) : EntrancePartyScan.Pending("npc-unavailable");
            _blockReason=BlockReason();
#if DDH_TW
            TwEmitFallback(ctx,now,player.Position,npc,_blockReason);
#endif
            if (PreparedEntranceCleanup.Applies(plan,_state.HandedOff,_transfer.Pending,zone,_route,player.Position) &&
                _blockReason is null or "occupied" or "quest" or "event" or "confirmation")
            {
                _blockReason=_preparedCleanup.Inspect(ctx,_route,player.Position,npc,now) ?? _blockReason;
                if (_blockReason!=null) return WaitForMovement(ctx,_blockReason);
            }
            bool blocked=_blockReason!=null;
            if(flags[ConditionFlag.InCombat])
                return Wait(ctx,EntranceStep.Wait,L10n.Text("等待战斗结束","Waiting for combat"));
            bool mounted=flags[ConditionFlag.Mounted];
            bool airborne=flags[ConditionFlag.InFlight];
            if(_enabled && !_state.HandedOff && zone==_route.Zone)
            {
                if(_transfer.Pending)
                    return TransferPrompt(ctx,now,zone,player.Position);
                if(!_flightNavigationDecided && (mounted || airborne) && !blocked &&
                    !UseSmartDiveTp(ctx.Configuration) && !OrthosEntranceTransfer.AtHub(_route,zone,player.Position) &&
                    EntranceFlight.WantsFlight(Vector3.Distance(player.Position,npc??_route.Origin)))
                {
                    // Keep an existing mount for regular travel.
                    _flightNavigationMode=_flightNavigationDecided=true;
                }
                // A route owns its own takeoff and landing. Dismounting on
                // every frame would cancel the very flight we just requested.
                if(_flightNavigationMode && _flightNavigationDecided && (mounted || airborne))
                {
                    bool arriving=npc.HasValue && (plan.TeamMember ? EntranceRoute.Near(player.Position,npc.Value)
                        : EntranceRoute.AtInteractionDistance(player.Position,npc.Value));
                    if(!arriving || airborne)
                    {
                        if(flags[ConditionFlag.RidingPillion])return Wait(ctx,EntranceStep.Land,L10n.Text("请先下坐骑","Dismount first"));
                        if(blocked && _path.Request!=0 && (flags[ConditionFlag.Jumping] ||
                           flags[ConditionFlag.BeingMoved] || flags[ConditionFlag.MountOrOrnamentTransition]) &&
                           !flags[ConditionFlag.WatchingCutscene] && !flags[ConditionFlag.WatchingCutscene78] &&
                           !flags[ConditionFlag.OccupiedInCutSceneEvent] && !flags[ConditionFlag.Casting])
                            return Wait(ctx,EntranceStep.Navigate,L10n.Text("等待起降","Taking off or landing"));
                        if(airborne && arriving && _path.Request==0)
                            return Wait(ctx,EntranceStep.Land,L10n.Text("请在入口附近落地","Land near the entrance"));
                        if(!blocked) return Navigate(ctx,now,player.Position,npc,yaw);
                    }
                    else
                    {
                        _flightNavigationMode=false;
                        Release();
                    }
                }
            }
            var step=_state.Next(now,_route,zone,_enabled,false,blocked,mounted,
                airborne || flags[ConditionFlag.RidingPillion],player.Position,npc,leader,_scan.Complete,interacts:!plan.TeamMember);
            if(step==EntranceStep.Ready)
            {
                _verifiedNpc=npc;
                if(!Ready)
                {
#if DDH_TW
                    TwEmitResult(ctx,player.Position,true,null);
#endif
                    Release();Trace(ctx,step);
                }
                Ready=true;
                Mini=null;
                return true;
            }
            if(Ready)_started=now;
            Ready=false;
            switch(step)
            {
                case EntranceStep.Crystal:
                    return SendTeleport(ctx,zone);
                case EntranceStep.AwaitZone:
                    return Wait(ctx,step,L10n.Text("等待传送至","Travelling to ")+_route.CrystalName);
                case EntranceStep.Dismount:
                    Release();
                    Dismount();
                    return Wait(ctx,step,L10n.Text("等待下坐骑","Dismounting"));
                case EntranceStep.Land:
                    return Wait(ctx,step,L10n.Text("请落地并下坐骑","Land and dismount"));
                case EntranceStep.Navigate:
                    return Navigate(ctx,now,player.Position,npc,yaw);
                case EntranceStep.Verify:
                    return Wait(ctx,step,L10n.Text("确认入口位置","Checking arrival"));
                case EntranceStep.Gather:
                    string count=$"{_scan.Nearby?.ToString() ?? "–"}/{_expected}";
                    string detail = _scan.Complete ? L10n.Text("确认全员到场 ","Checking arrival ")+count :
                        L10n.Text("等待队员到达入口 ","Waiting at entrance ")+count;
                    if (_scan.MissingSlot > 0)
                    {
                        string why = _scan.Reason switch
                        {
                            "zone" => L10n.Text("不在同一地图","different zone"),
                            "height" or "distance" => L10n.Text("请靠近入口","move closer to the entrance"),
                            "dead" => L10n.Text("等待复活","waiting for revival"),
                            "job" or "job-loading" => L10n.Text("请确认职业","check job"),
                            _ => L10n.Text("等待加载，请核对分区","loading, check instance")
                        };
                        detail += L10n.Text($" · 队伍第 {_scan.MissingSlot} 位 · {why}",$" · Party slot {_scan.MissingSlot} · {why}");
                    }
                    return Wait(ctx,step,L10n.Text("入口集合 ","Gathering ")+count,detail);
                case EntranceStep.Manual:
                    return Wait(ctx,step,L10n.Text("请靠近入口 NPC","Move to the NPC"));
                case EntranceStep.Failed:
                    return Stop(ctx,L10n.Text("传送超时或地图不符，已停止。请手动前往入口。","Travel timed out or map changed. Move to the entrance manually."));
                case EntranceStep.Wait:
                    return WaitForMovement(ctx,_blockReason??"busy");
                default:
                    return Wait(ctx,step,L10n.Text("等待地图和入口 NPC","Loading entrance"));
            }
        }
        catch(Exception ex)
        {
            Service.Log.Warning("[Entrance] "+ex.GetType().Name);
            return Stop(ctx,L10n.Text("无法核验入口状态，已停止。请导出日志。","Could not verify the entrance. Export the run log."));
        }
    }

    // The normal entry flow already verified this NPC and the group. Walk on
    // the ground mesh only. Do not restart travel, open a menu or select a save.
    private bool WalkCloser(RunContext ctx, FarmingPlan plan)
    {
        float? distance=null;
        string? reason;
        try { reason=AdvanceCloser(ctx,plan,out distance); }
        catch (Exception ex) { reason=ex.GetType().Name; }
        if (reason==null)
        {
            ctx.StatusLine=L10n.Text("入口未响应，正在靠近 NPC","No response. Moving closer to the entrance NPC.");
            return true;
        }
        var provider=_path.LastProvider;
        var goal=_path.Target;
        int attempts=NpcRetry.TotalAttempts;
        Release();
        NpcRetry.Finish();
        ctx.RecordDiagnostic?.Invoke("entrance-interaction",new {
            area=_route.Area,stage="walk-end",reason,distance,provider,attempts,
            goalX=goal?.X,goalY=goal?.Y,goalZ=goal?.Z
        });
        return false;
    }

    private string? AdvanceCloser(RunContext ctx, FarmingPlan plan, out float? distance)
    {
        distance=null;
        if (!CanWalkCloser || !ctx.Configuration.AutoTravelToEntrance || plan.TeamMember ||
            plan.DungeonId!=_route.Area) return "disabled";
        if (ctx.Duty.IsInDuty || ctx.Duty.IsTransitioning || ctx.Duty.StateReadFailed ||
            DutyState.IsClientTransitioning || !Service.ClientState.IsLoggedIn ||
            Service.ClientState.IsPvP || Service.ClientState.TerritoryType!=_route.Zone) return "transition";
        if (Service.LocalPlayer is not { IsDead:false } player || player.ClassJob.RowId==0 ||
            !SameMember(Service.PlayerState.ContentId,player.ClassJob.RowId)) return "actor";
        var flags=Service.Condition;
        if (flags[ConditionFlag.Mounted] || flags[ConditionFlag.InFlight] ||
            flags[ConditionFlag.RidingPillion]) return "mounted";
        if (flags[ConditionFlag.BoundByDuty] || flags[ConditionFlag.BoundByDuty56] ||
            flags[ConditionFlag.BoundByDuty95] || flags[ConditionFlag.InDeepDungeon]) return "in-duty";
        if (BlockReason() is { } block) return block;
        if (EntryUiReader.HasWindowOrQueue()) return "window-or-queue";
        var npc=NpcInteractionGuard.FindByBaseId(_route.Npc);
        if (npc==null) return "missing";
        float meters=Vector3.Distance(player.Position,npc.Position);
        if (float.IsFinite(meters)) distance=meters;
        return NpcRetry.Advance(Environment.TickCount64,npc.GameObjectId,player.Position,npc.Position,
            npc.Rotation,_route,_path,ConfirmGroup(ctx));
    }

    // Revalidate on the actual entry action, even if the periodic lobby poll
    // was cached. Never use old READY messages to substitute for local objects.
    internal bool ConfirmGroup(RunContext ctx)
    {
        if(ctx.FarmingPlan is not { FixedParty.Enabled:true, FixedParty.Role:FixedPartyRole.Leader } plan)
            return true;
        _actual=Service.PartyList.Length;
        if(_disposed || !Ready || _verifiedNpc is not { } npc || ctx.Token.IsCancellationRequested ||
            Service.ClientState.TerritoryType!=_route.Zone || _owner!=Service.PlayerState.ContentId)
            _scan=EntrancePartyScan.Pending("local-unavailable");
        else if(!TeamRoster.TryRead(plan.Mode,plan.FixedParty.Role,out var party,out var failure))
            _scan=EntrancePartyScan.Pending(failure==TeamRoster.LoadingJob?"job-loading":"roster");
        else
            _scan=CheckParty(party,plan.Mode,npc);
        if(_scan.Complete)
        {
            Trace(ctx,EntranceStep.Ready,"final-check");
            return true;
        }
        // A peer can leave while a dialog is open. Revoke readiness even if
        // the peer returns before the next periodic poll.
        _started=Environment.TickCount64;
        Ready=false;
        _state.InvalidateArrival();
        _queueObserved=false;
        _nextRead=_nextPartyCheck=_commencedUntil=0;
        Trace(ctx,EntranceStep.Gather,"final-check");
        return false;
    }

    private void InvalidateParty(string reason)
    {
        _state.InvalidateArrival();
        _scan=EntrancePartyScan.Pending(reason);
        if(reason!="loading") _queueObserved=false;
        _nextPartyCheck=0;
    }

    private EntrancePartyScan CheckParty(in TeamRoster roster,FarmingMode mode,Vector3 npc)
    {
        var party=Service.PartyList;
        _actual=party.Length;
        if(_expected!=roster.PartySize || !EntrancePartyScan.Matches(roster,_roster,_actual))
            return EntrancePartyScan.Pending("roster");
        Span<EntranceMember> members=stackalloc EntranceMember[_actual];
        for(int i=0;i<members.Length;i++)
        {
            var member=party[i];
            if(member==null)return EntrancePartyScan.Pending("roster");
            bool self=(ulong)member.ContentId==_owner;
            var actor=self ? Service.LocalPlayer : member.GameObject as IPlayerCharacter;
            uint zone=self ? Service.ClientState.TerritoryType : member.Territory.RowId;
            // An actor resolved in the local object table is required even
            // when both members report the same territory (different instances).
            members[i]=actor!=null && actor.Address!=0
                ? new(zone,member.EntityId,actor.EntityId,true,!actor.IsDead && actor.CurrentHp>0,
                    actor.ClassJob.RowId,actor.Position)
                : new(zone,member.EntityId,0,false,false,0,default);
        }
        return EntrancePartyScan.Inspect(roster,_roster,party.Length,mode,_route,npc,members);
    }

    private static bool Blocked()=>BlockReason()!=null;

    internal bool SameMember(ulong actor, uint job) => _owner != 0 && actor == _owner && (_job == 0 || _job == job);

    internal void RevalidateMember() => _nextRead = _nextPartyCheck = 0;

    internal static string? BlockReason()
    {
        var c=Service.Condition;
        if(c[ConditionFlag.InCombat])return "combat";
        if(c[ConditionFlag.Casting] || c[ConditionFlag.Casting87] || Service.LocalPlayer?.IsCasting==true)return "casting";
        if(c[ConditionFlag.OccupiedInCutSceneEvent] || c[ConditionFlag.WatchingCutscene] ||
            c[ConditionFlag.WatchingCutscene78])return "cutscene";
        if(c[ConditionFlag.Jumping] || c[ConditionFlag.MountOrOrnamentTransition] ||
            c[ConditionFlag.BeingMoved])return "moving";
        if(c[ConditionFlag.LoggingOut])return "logout";
        if(c[ConditionFlag.TradeOpen] || c[ConditionFlag.Crafting] || c[ConditionFlag.Gathering])return "trade";
        if(c[ConditionFlag.InDutyQueue] || c[ConditionFlag.WaitingForDuty] ||
            DeepDungeonUi.IsAddonVisible("ContentsFinderConfirm"))return "queue";
        if(DeepDungeonUi.IsAddonVisible("SelectYesno"))return "confirmation";
        if(c[ConditionFlag.OccupiedInQuestEvent])return "quest";
        if(c[ConditionFlag.OccupiedInEvent])return "event";
        return c[ConditionFlag.Occupied] ? "occupied" : null;
    }

    private bool WaitForMovement(RunContext ctx,string reason)
    {
        var message=reason switch
        {
            "entry-dialog" => L10n.Text("清理上次入口对话","Closing previous entrance dialog"),
            "dialog-loading" => L10n.Text("等待入口窗口加载","Loading entrance dialog"),
            "queue" => L10n.Text("等待已有排队结束","Waiting for current queue"),
            "cutscene" => L10n.Text("等待过场结束","Waiting for cutscene"),
            "casting" => L10n.Text("等待施法结束","Waiting for cast"),
            "trade" => L10n.Text("等待交易、制作或采集结束","Waiting for trade, crafting or gathering"),
            "close-limit" or "confirmation" or "other-dialog" or "entry-text" =>
                L10n.Text("请手动关闭当前对话","Please close the current dialog"),
            "event" or "quest" or "occupied" when ctx.FarmingPlan?.TeamMember == true =>
                L10n.Text("队员交互尚未结束。请检查入口菜单或对话，按取消退出，勿重置存档。",
                    "Still interacting. Check the entrance dialog and cancel it. Do not reset saves."),
            "event" or "quest" or "occupied" => L10n.Text("等待交互结束，请检查对话框","Waiting for interaction. Check open dialogs."),
            _ => L10n.Text("等待角色可移动","Waiting to move")
        };
        return Wait(ctx,EntranceStep.Wait,message,phase:reason);
    }

    private unsafe bool SendTeleport(RunContext ctx,uint originalZone)
    {
        var unlocked=Service.Aetherytes;
        for(int i=0;i<unlocked.Length;i++)
        {
            var entry=unlocked[i];
            if(entry==null || entry.AetheryteId!=_route.Crystal || entry.SubIndex!=0 ||
                entry.TerritoryId!=_route.Zone)continue;
            uint cost=entry.GilCost;
            var tp=Telepo.Instance();
            bool sent=tp!=null && Service.ClientState.TerritoryType==originalZone && !Blocked() &&
                !ctx.Token.IsCancellationRequested && tp->Teleport(_route.Crystal,0);
            ctx.RecordDiagnostic?.Invoke("entrance-teleport",new {from=originalZone,to=_route.Zone,
                crystal=_route.Crystal,fee=cost,sent});
            if(!sent)return Stop(ctx,L10n.Text("游戏未接受传送，已停止。请检查传送条件。","Teleport refused. Check your current status."));
            return Wait(ctx,EntranceStep.Crystal,L10n.Text("正在传送至","Teleporting to ")+_route.CrystalName);
        }
        return Stop(ctx,L10n.Text("未找到已解锁的传送水晶，请手动前往入口。","Aetheryte unavailable. Travel manually. ")+_route.CrystalName);
    }

    private static unsafe void Dismount()
    {
        var manager=ActionManager.Instance();
        if(manager!=null && Service.Condition[ConditionFlag.Mounted] && !Service.Condition[ConditionFlag.InFlight])
            manager->UseAction(ActionType.GeneralAction,9);
    }

    private bool Navigate(RunContext ctx,long now,Vector3 player,Vector3? npc,float? heading)
    {
        if(ctx.Token.IsCancellationRequested || Service.ClientState.TerritoryType!=_route.Zone ||
            ctx.Duty.IsInDuty || DutyState.IsClientTransitioning || Service.PlayerState.ContentId!=_owner ||
            (!_flightNavigationMode && (Service.Condition[ConditionFlag.Mounted] ||
                Service.Condition[ConditionFlag.InFlight])) || Blocked())
            return WaitForMovement(ctx,BlockReason()??"travel-state");

        bool smartDive=UseSmartDiveTp(ctx.Configuration);
        bool flying=false;
        // A player in the old 5.4-5.5 m gap only needs the last walking step.
        if(smartDive && npc.HasValue && EntranceRoute.Near(player,npc.Value)) _smartDiveAttempted=true;
        if(smartDive && !_smartDiveAttempted)
        {
            _smartDiveAttempted=true;
            var diveTarget=_route.ApproachPoint(npc,heading);
            SmartDiveTeleportResult result=TrySmartDive(ctx,diveTarget);
            ctx.RecordDiagnostic?.Invoke("entrance-smart-dive",new {
                area=_route.Area,zone=_route.Zone,npcId=_route.Npc,observed=npc.HasValue,
                x=diveTarget.X,y=diveTarget.Y,z=diveTarget.Z,result=result.ToString()
            });
            if(result is SmartDiveTeleportResult.Sent or SmartDiveTeleportResult.ScheduledAfterGrounding)
            {
                _smartDiveSent=true;
                _smartDiveSentAt=now;
                _smartDiveNote=result==SmartDiveTeleportResult.ScheduledAfterGrounding
                    ? L10n.Text("已请求落地/下坐骑后快速传送","Quick travel requested after grounding/dismount")
                    : L10n.Text("已发送快速传送，等待落点核验","Quick travel sent; waiting to verify arrival");
                return Wait(ctx,EntranceStep.Navigate,
                    L10n.Text("快速传送中","Quick travelling"),
                    L10n.Text("已发送野外智能潜水TP，等待角色抵达入口附近。",
                        "Smart Dive TP sent; waiting to verify arrival near the entrance."));
            }

            _smartDiveSent=false;
            _smartDiveSentAt=0;
            _smartDiveNote=L10n.Text("快速传送未成功，改用步行导航：","Quick travel did not succeed; using walking navigation: ")+result;
        }
        if(smartDive && _smartDiveSent)
        {
            if(now-_smartDiveSentAt<SmartDiveSettleMs)
                return Wait(ctx,EntranceStep.Navigate,
                    L10n.Text("等待快速传送落点","Waiting for quick travel"),
                    L10n.Text("已发送野外智能潜水TP，等待落点稳定后核验距离。",
                        "Smart Dive TP sent; verifying position after the landing settles."));
        }

        // Navigation is tiered by the remaining distance for every travel mode:
        // 75 m or less walks; more than 75 m flies. After a quick teleport the
        // decision waits for the landing to settle above.
        if(!_flightNavigationDecided)
        {
            float remaining=Vector3.Distance(player,npc??_route.Origin);
            _flightNavigationMode=EntranceFlight.WantsFlight(remaining);
            _flightNavigationDecided=true;
            if(smartDive && _smartDiveSent)
                _smartDiveNote=_flightNavigationMode
                    ? L10n.Text("快速传送后距入口超过75米，改用飞行导航","More than 75 m remain after quick travel; using flight navigation")
                    : L10n.Text("快速传送后距入口不足75米，使用步行导航","Less than 75 m remain after quick travel; using walking navigation");
        }
        // In Revenant's Toll the normal in-game transfer to the Eight
        // Sentinels has two short walkable legs. Both meshes can reach Burnel.
        if(!smartDive && _route.Area==3 && !_state.HandedOff && !_flightStarted)
        {
            if(_transfer.Walking)return WalkToTransfer(ctx,now,player);
            if(_transfer.State==OrthosEntranceTransfer.Phase.None &&
                OrthosEntranceTransfer.AtHub(_route,Service.ClientState.TerritoryType,player))
            {
                if(_guideLoadAt==0)_guideLoadAt=now;
                var guide=NpcInteractionGuard.FindByBaseId(OrthosEntranceTransfer.Guide.Npc);
                if(guide!=null && OrthosEntranceTransfer.Guide.MatchesNpc(guide.BaseId,guide.Position) &&
                    _transfer.Start(now))
                {
                    Release();
                    _flightNavigationMode=false;
                    return WalkToTransfer(ctx,now,player);
                }
                if(now-_guideLoadAt<5000)
                    return Wait(ctx,EntranceStep.Navigate,L10n.Text("等待伯内尔加载","Waiting for Burnel"));
                ctx.RecordDiagnostic?.Invoke("entrance-transfer",new {stage="unavailable",npcLoaded=guide!=null});
                _transfer.Skip();
            }
        }
        flying=_flightNavigationMode;
        if(flying && !_flightStarted)
        {
            if(now>=_flightProbeAt)
            {
                _flightProbeAt=now+500;
                _flightMesh=_path.CheckFlight();
            }
            bool mounted=Service.Condition[ConditionFlag.Mounted];
            var action=_flight.Evaluate(now,_flightMesh,EntranceFlight.Allowed(mounted),mounted);
            if(action==FlightStart.Wait)
                return Wait(ctx,EntranceStep.Navigate,L10n.Text("等待飞行准备","Preparing flight"));
            if(action==FlightStart.Mount)
            {
                if(EntranceFlight.Summon())
                    return Wait(ctx,EntranceStep.Navigate,L10n.Text("正在召唤坐骑","Mounting"));
                return GroundFallback(ctx,player,now,"mount-unavailable");
            }
            if(action==FlightStart.Walk)return GroundFallback(ctx,player,now,_flight.Reason);
            _flightStarted=true;
        }
        if(flying && _flightStarted && !Service.Condition[ConditionFlag.Mounted] &&
            !Service.Condition[ConditionFlag.InFlight])
            return GroundFallback(ctx,player,now,"flight-ended");
        var step=_path.Tick(now,_route,player,npc,heading,flying);
        if(step==EntrancePath.Failed && flying)
            return GroundFallback(ctx,player,now,_path.Reason);
        var distance=(int)MathF.Ceiling(Vector3.Distance(player,npc??_route.Origin));
        var key=(step,_path.Request,_path.Attempts,_path.Travelled>=1f);
        if(key!=_lastPath || now>=_nextPathReport)
        {
            _lastPath=key;
            _nextPathReport=now+10000;
            ctx.RecordDiagnostic?.Invoke("entrance-navigation",new {
                area=_route.Area,zone=_route.Zone,npcId=_route.Npc,observed=npc.HasValue,
                state=step.ToString(),provider=_path.LastProvider,request=_path.Request,
                mode=NavexDriver.NavigationMode(flying),readiness=_flightMesh.ToString(),
                mounted=Service.Condition[ConditionFlag.Mounted],airborne=Service.Condition[ConditionFlag.InFlight],
                player=new{player.X,player.Y,player.Z},goal=_path.Target is { } goal?new{goal.X,goal.Y,goal.Z}:null,
                displacement=_path.Travelled,navex=_path.LastNavexProbe,
                attempts=_path.Attempts,reason=_path.Reason,distance,flight=flying,
                smartDiveSent=_smartDiveSent,smartDiveNote=_smartDiveNote,
                elapsedMs=now-_started,build=TwBuild,
                selectedMode=ModeName(ctx.Configuration.EntranceTravelMode),
                effectiveMode=UseSmartDiveTp(ctx.Configuration)?"SmartDiveTp":"Normal",
                legacyQuick=ctx.Configuration.SmartDiveTpEnabled,
                quickFallback=QuickTravelFallbackRequested(ctx.Configuration)
            });
        }
        if(step==EntrancePath.Failed)
            return Stop(ctx,L10n.Text("入口导航未取得进展。请检查 Navex 或 vnavmesh，也可到 NPC 身边重新开始。",
                "Could not reach the entrance. Check Navex or vnavmesh, or restart beside the NPC."));
        string status=step switch
        {
            EntrancePath.Loading => L10n.Text("等待导航网格","Loading mesh"),
            EntrancePath.Busy => L10n.Text("等待导航空闲","Navigation busy"),
            EntrancePath.Retrying => L10n.Text("重新规划路线","Replanning"),
            _ => flying
                ? (L10n.English ? $"Flying · {distance}m" : L10n.Chinese($"飞行 · {distance}米"))
                : (L10n.English ? $"Walking · {distance}m" : L10n.Chinese($"步行 · {distance}米"))
        };
        string? detail=step switch
        {
            EntrancePath.Walking when flying => L10n.English
                ? $"{_path.Provider} · Flying to the entrance NPC ({distance} m)"
                : L10n.Chinese($"{_path.Provider} · 正在飞行前往入口 NPC（距离约 {distance} 米）"),
            EntrancePath.Walking => L10n.English
                ? $"{_path.Provider} · Walking to the entrance NPC ({distance} m)"
                : L10n.Chinese($"{_path.Provider} · 正在步行前往入口 NPC（距离约 {distance} 米）"),
            EntrancePath.Loading => FsdStartupPolicy.VNavReminder,
            _ => null
        };
        if(!string.IsNullOrEmpty(_smartDiveNote) && step==EntrancePath.Walking)
            detail=(detail is null ? "" : detail+" · ")+_smartDiveNote;
        return Wait(ctx,EntranceStep.Navigate,status,detail);
    }

    private SmartDiveTeleportResult TrySmartDive(RunContext ctx,Vector3 target)
    {
        _smartDiveEnvironment??=new DdhSmartDiveTpEnvironment(ctx.Configuration);
        _smartDiveService??=new SmartDiveTpService(_smartDiveEnvironment,() => new SmartDiveTpOptions { Enabled=true });
        return _smartDiveService.TeleportByDivePacket(target);
    }

    private bool GroundFallback(RunContext ctx,Vector3 player,long now,string reason)
    {
        ctx.RecordDiagnostic?.Invoke("entrance-flight-fallback",new {
            area=_route.Area,zone=_route.Zone,npcId=_route.Npc,distance=Vector3.Distance(player,_route.Origin),
            provider=_path.LastProvider,reason,displacement=_path.Travelled,navex=_path.LastNavexProbe
        });
        Release();
        _flightStarted=_flightNavigationMode=false;
        _smartDiveNote=reason switch {
            "zone-or-character"=>L10n.Text("当前区域或角色无法飞行，切换步行。","Flight not allowed here. Walking instead."),
            "mount-timeout" or "mount-unavailable"=>L10n.Text("未能上坐骑，切换步行。","Could not mount. Walking instead."),
            "flight-unsupported" or "flight-mesh-timeout" or "flight-unavailable"=>
                L10n.Text("飞行网格不可用，切换步行。","Flight mesh unavailable. Walking instead."),
            _=>L10n.Text("飞行导航失败，切换步行。","Flight failed. Walking instead.")
        };
        return Wait(ctx,EntranceStep.Navigate,_smartDiveNote);
    }

    private bool WalkToTransfer(RunContext ctx,long now,Vector3 player)
    {
        var guide=OrthosEntranceTransfer.Guide;
        var npc=NpcInteractionGuard.FindByBaseId(guide.Npc);
        if(_transfer.Expired(now) || npc==null || !guide.MatchesNpc(npc.BaseId,npc.Position))
            return Stop(ctx,L10n.Text("未能确认伯内尔，请手动前往八剑士前庭。","Burnel unavailable. Travel to the Eight Sentinels manually."));
        if(Vector3.Distance(player,npc.Position)<=3.5f)
        {
            Release();
            if(!_transfer.Interact(now,npc.GameObjectId))
                return Stop(ctx,L10n.Text("无法与伯内尔互动，请手动确认。","Could not interact with Burnel."));
            ctx.RecordDiagnostic?.Invoke("entrance-transfer",new {stage="interact",npc=guide.Npc});
            return Wait(ctx,EntranceStep.Navigate,L10n.Text("等待前往八剑士前庭","Waiting for transfer"));
        }
        var step=_path.Tick(now,guide,player,npc.Position,npc.Rotation,false);
        if(step==EntrancePath.Failed)
            return Stop(ctx,L10n.Text("无法导航至伯内尔，请手动靠近。","Unable to reach Burnel. Move closer."));
        var key=(step,_path.Request,_path.Attempts,_path.Travelled>=1f);
        if(_lastPath!=key || now>=_nextPathReport)
        {
            _lastPath=key;
            _nextPathReport=now+5000;
            ctx.RecordDiagnostic?.Invoke("entrance-transfer",new {stage="walk",npc=guide.Npc,
                provider=_path.LastProvider,request=_path.Request,reason=_path.Reason,mode=1,
                distance=Vector3.Distance(player,npc.Position),displacement=_path.Travelled,navex=_path.LastNavexProbe});
        }
        return Wait(ctx,EntranceStep.Navigate,L10n.Text("步行至伯内尔","Walk to Burnel"));
    }

    private bool TransferPrompt(RunContext ctx,long now,uint zone,Vector3 player)
    {
        if(_transfer.Reached(zone,player))
        {
            Release();
            _flightNavigationMode=false;
            _nextPartyCheck=0;
            ctx.RecordDiagnostic?.Invoke("entrance-transfer",new {stage="arrived",zone});
            return Wait(ctx,EntranceStep.Load,L10n.Text("等待合敦加载","Waiting for Khatun"));
        }
        if(_transfer.Expired(now))return Stop(ctx,L10n.Text("未确认抵达八剑士前庭，请检查传送对话。","Transfer to the Eight Sentinels not confirmed."));
        var flags=Service.Condition;
        if(!flags[ConditionFlag.WatchingCutscene] && !flags[ConditionFlag.WatchingCutscene78] &&
            !flags[ConditionFlag.OccupiedInCutSceneEvent] && !flags[ConditionFlag.Casting] &&
            _transfer.TryConfirm(now,player,zone))
            ctx.RecordDiagnostic?.Invoke("entrance-transfer",new {stage="confirmed",warp=OrthosEntranceTransfer.WarpId});
        return Wait(ctx,EntranceStep.Navigate,L10n.Text("前往八剑士前庭","To Eight Sentinels"));
    }

    private bool Wait(RunContext ctx,EntranceStep step,string compact,string? full=null,string? phase=null)
    {
        if(step is EntranceStep.Load or EntranceStep.Wait)
        {
            if(step==EntranceStep.Load)_actual=-1;
            InvalidateParty(phase??(step==EntranceStep.Load?"loading":"blocked"));
        }
        if(Ready)_started=Environment.TickCount64;
        Ready=false;
        if(step!=EntranceStep.Navigate)Release();
        Mini=compact;
        ctx.StatusLine=full??compact;
        Trace(ctx,step,phase);
        return false;
    }
    private bool Stop(RunContext ctx,string reason)
    {
        Release();Mini=null;Ready=false;
        _state.InvalidateArrival();
        _queueObserved=false;
        _commencedUntil=0;
        if(_scan.Complete)_scan=EntrancePartyScan.Pending("stopped");
        ctx.StatusLine=reason;
        ctx.StatusIsError=true;
#if DDH_TW
        TwEmitResult(ctx,null,false,reason);
#endif
        Trace(ctx,EntranceStep.Failed);
        return false;
    }

#if DDH_TW
    private void TwEmitFallback(RunContext ctx,long now,Vector3 player,Vector3? npc,string? blockedBy)
    {
        if(!_enabled || _state.HandedOff)return;
        if(!_quickFallback.TryClaim(RequestsSmartDiveTp(ctx.Configuration),SmartDiveTpSupported))return;
        _smartDiveNote=L10n.Text("台服目前不支援快速傳送，已自動改用常規導航。",
            "Quick travel is unavailable on TW; using normal navigation.");
        var data=new {
            build=TwBuild,area=_route.Area,targetZone=_route.Zone,zone=Service.ClientState.TerritoryType,
            npcId=_route.Npc,crystal=_route.Crystal,step="Navigate",phase="fallback",
            selectedMode=ModeName(ctx.Configuration.EntranceTravelMode),
            legacyQuick=ctx.Configuration.SmartDiveTpEnabled,
            effectiveMode=UseSmartDiveTp(ctx.Configuration)?"SmartDiveTp":"Normal",
            reason="quick-unavailable",fallback=true,arrived=false,
            elapsedMs=now-_started,distance=Vector3.Distance(player,npc??_route.Origin),
            displacement=0f,npcLoaded=npc.HasValue,blockedBy,
            player=new{player.X,player.Y,player.Z},provider=(string?)null,attempts=0
        };
        DeepDungeon.Fsd.Dalamud.TwTrace.Emit("tw-entrance-travel-fallback",data,
            "entrance-quick-fallback","quick-unavailable",sticky:true);
    }

    private void TwEmitResult(RunContext ctx,Vector3? position,bool arrived,string? reason)
    {
        try
        {
            var player=position??Service.LocalPlayer?.Position;
            var data=new {
                build=TwBuild,area=_route.Area,targetZone=_route.Zone,zone=Service.ClientState.TerritoryType,
                npcId=_route.Npc,crystal=_route.Crystal,stage=arrived?"arrived":"stopped",arrived,
                reason=reason??(arrived?"confirmed-arrival":"stopped"),
                selectedMode=ModeName(ctx.Configuration.EntranceTravelMode),
                legacyQuick=ctx.Configuration.SmartDiveTpEnabled,
                effectiveMode=UseSmartDiveTp(ctx.Configuration)?"SmartDiveTp":"Normal",
                fallback=QuickTravelFallbackRequested(ctx.Configuration),
                elapsedMs=Environment.TickCount64-_started,
                distance=player is { } p?Vector3.Distance(p,_route.Origin):(float?)null,
                displacement=_path.Travelled,npcLoaded=NpcInteractionGuard.FindByBaseId(_route.Npc)!=null,
                provider=_path.LastProvider,attempts=_path.Attempts,
                player=player is { } at?new{at.X,at.Y,at.Z}:(object?)null
            };
            DeepDungeon.Fsd.Dalamud.TwTrace.Emit("tw-entrance-travel-result",data,
                "entrance-result-"+_route.Area,arrived?"arrived":"stopped",sticky:true);
        }
        catch(Exception ex)
        {
            Service.Log.Debug("[Entrance][TW] outcome diagnostics failed: "+ex.GetType().Name);
        }
    }
#endif
    private void Trace(RunContext ctx,EntranceStep step,string? phase=null)
    {
        _last=step;
        var plan=ctx.FarmingPlan;
        bool party=plan?.FixedParty.Enabled==true;
        phase??=step switch
        {
            EntranceStep.Gather when _scan.Complete => "party-stabilizing",
            EntranceStep.Gather => _scan.Nearby.HasValue ? "party-position" : _scan.Reason??"roster",
            EntranceStep.Verify => "local-stabilizing",
            _ => step.ToString()
        };
        var key=(step,phase,_actual,_expected,_scan);
        long now=Environment.TickCount64;
        if(_logState==key && (step==EntranceStep.Ready || !party && step!=EntranceStep.Wait || now<_nextTrace))return;
        _logState=key;
        _nextTrace=now+5000;
        ctx.RecordDiagnostic?.Invoke("entrance-travel",new {area=_route.Area,step=step.ToString(),phase,
            target=_route.Zone,crystal=_route.Crystal,enabled=_enabled,elapsed=now-_started,
            localFloor=_entryFloor,source=_origin,
            mode=plan?.Mode.ToString(),role=party?plan!.FixedParty.Role.ToString():"Solo",
            zone=Service.ClientState.TerritoryType,prepared=plan?.ReusesSave,handedOff=_state.HandedOff,
            blockedBy=step==EntranceStep.Wait?phase:null,
            memberWindow=step==EntranceStep.Wait && plan?.TeamMember==true && phase is "quest" or "event" or "occupied"
                ? FixedPartySaveWindowOpener.VisibleLayer() : null,
            actual=party && _actual>=0?_actual:(int?)null,total=_expected,repliesRequired=Math.Max(0,_expected-1),
            nearby=_scan.Nearby,scanned=_scan.Nearby.HasValue,missingSlot=_scan.MissingSlot,reason=_scan.Reason,
            outcome=step==EntranceStep.Ready?"arrived":step==EntranceStep.Failed?"stopped":null,
            selectedMode=ModeName(ctx.Configuration.EntranceTravelMode),
            effectiveMode=UseSmartDiveTp(ctx.Configuration)?"SmartDiveTp":"Normal",
            legacyQuick=ctx.Configuration.SmartDiveTpEnabled,
            quickFallback=QuickTravelFallbackRequested(ctx.Configuration),
            fallbackReason=QuickTravelFallbackRequested(ctx.Configuration)?"quick-unavailable":_smartDiveNote,
            provider=_path.LastProvider,npcLoaded=_route.Npc!=0&&NpcInteractionGuard.FindByBaseId(_route.Npc)!=null,
            distance=Service.LocalPlayer is { } player?Vector3.Distance(player.Position,_route.Origin):(float?)null,
            build=TwBuild});
    }
    private void Release()
    {
        _path.Cancel();
        _lastPath=null;
    }
    public void Dispose()
    {
        if(_disposed)return;
        _disposed=true;
        Release();
    }
}
