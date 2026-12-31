#nullable enable
using System;
using System.Collections.Concurrent;
using Dalamud.Game.Chat;
using Dalamud.Game.Text;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using DeepDungeon.Fsd.Dalamud.Runtime.Scenarios;
using DeepDungeon.Fsd.Runtime;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Helpers;

// Owned by one RunContext. Only callbacks belonging to that attempt may add
// immutable observations. No work or input is scheduled from native/chat callbacks.
internal sealed class DutyActivity(RunContext context, long generation,
    NativeDeepDungeonLogMessageSource native, Func<string,string>? remote) : IDisposable
{
#if DDH_TW
    private const string Region="TW";
#elif DDH_GLOBAL
    private const string Region="Global";
#else
    private const string Region="CN";
#endif
    private readonly DutyActivityClock _clock=new();
    private readonly ConcurrentQueue<(ActivitySignal signal,string source,long time)> _events=new();
    private ActivityOwner _owner;
    private FarmingPlan? _plan;
    private DutyActivityMessages? _messages;
    private bool _attached;
    private int _floor, _key;
    private string? _blocked;
    private long _observeUntil, _lastDuplicate=-1;
    private readonly ActivityFeedback _feedback=new();
    private int _tried;
    private int _tries;
    private long _lastDeferred=-1;
    private bool Ending(FarmingScenario farming,bool leaving) =>
        leaving || farming.IsLeavingDuty || farming.IsDeletingSave || farming.IsComplete ||
        context.TerminalRoomObserved || context.TerminalReviewRequested || context.TerminalStayRequested ||
        context.TerminalRewardVerified;
    internal bool Expelled => _clock.Expelled;
    internal string StopMessage { get; private set; } = "";

    internal void Enter(FarmingPlan plan)
    {
        if (_plan!=null || _clock.Closed) return;
        _plan=plan;
        var player=CreatedSaveProof.Current();
        _owner=new(generation,player.Actor,player.Job,plan.DungeonId,Service.ClientState.TerritoryType);
        _floor=context.Duty.Floor;
        _messages=DutyActivityMessages.Load();
        _attached=true;
        native.MessageReceived+=Native;
        ChatEvents.Message+=Chat;
        Record("entry",new { validatedOwner=_owner.Valid, warning=_messages.WarningAvailable,
            expulsion=_messages.ExitAvailable, enabled=context.Configuration.PreventDutyInactivity,
            takeover=plan.EmergencyTakeover || plan.IsSavedClimb, team=plan.FixedParty.Enabled, member=plan.TeamMember });
    }

    private void Native(NativeDeepDungeonLogMessage message)
    {
        if (_messages==null || message.Id is not (914 or 915 or 916 or 11665 or 97 or 1479 or 1533 or 2609)) return;
        var signal=_messages.Native(in message);
        _events.Enqueue((signal,"native",Environment.TickCount64));
    }

    private void Chat(IChatMessage message)
    {
        if (_messages==null || message.LogKind!=XivChatType.SystemMessage || !message.OriginalSender.IsEmpty) return;
        try
        {
            var signal=_messages.Chat(true,true,message.OriginalMessage.ToString());
            if (signal.Kind!=ActivityKind.Unknown) _events.Enqueue((signal,"system",Environment.TickCount64));
        }
        catch { /* A malformed chat payload is not evidence. */ }
    }

    private bool Owned(long id)
    {
        var who=CreatedSaveProof.Current();
        return Service.ClientState.IsLoggedIn && _owner.Matches(id,who.Actor,who.Job);
    }

    private bool Live() => context.EntryReadyForDuty && !context.Duty.StateReadFailed &&
        context.Duty.IsInDuty && !context.Duty.IsTransitioning && !DutyState.IsClientTransitioning &&
        context.Duty.DungeonId==_owner.Dungeon && context.Duty.Floor>0 &&
        Service.ClientState.TerritoryType==_owner.Territory &&
        DeepDungeonFloorClassifier.Classify(_owner.Dungeon,context.Duty.Floor)
            is DeepDungeonFloorKind.Mob or DeepDungeonFloorKind.Boss;

    private bool Eligible(FarmingScenario farming, bool leaving) => new ActivityScope(
        Active: !farming.IsComplete && !context.Token.IsCancellationRequested && context.FarmingPlan == _plan,
        Entered: context.EntryReadyForDuty && context.Duty.IsInDuty,
        Enabled: context.Configuration.PreventDutyInactivity,
        Leaving: leaving || farming.IsLeavingDuty || farming.IsDeletingSave || farming.IsVerifyingEntry,
        Stopped: context.StatusIsError || context.DutyFailureObserved || context.DutyCompletionObserved || context.AttemptAborted,
        Reward: context.TerminalRoomObserved || context.TerminalReviewRequested || context.TerminalStayRequested || context.TerminalRewardVerified,
        Alive: Service.LocalPlayer is { IsDead:false, CurrentHp:>0 }).Allowed;

    // Run before any scenario/cleanup decision. A delayed expulsion may only
    // stop this attempt, never start a new action during teardown.
    internal bool Before(FarmingScenario farming, long id, bool leaving)
    {
        if (_plan==null || _clock.Closed) return false;
        long now=Environment.TickCount64;
        bool identity=Owned(id);
        if (!identity && (!Service.ClientState.IsLoggedIn ||
            Service.PlayerState.ContentId!=0 && Service.PlayerState.ContentId!=_owner.Character))
        {
            Record("owner-lost");
            Dispose();
            return false;
        }
        bool live=identity && Live();
        if (live) _floor=context.Duty.Floor;
        bool armed=_clock.Armed;
        bool exit=Ending(farming,leaving);
        _clock.Sample(now,live,live && Eligible(farming,leaving),context.DutyCompletionObserved,exit);
        if (armed!=_clock.Armed)
        {
            _key=_tries=_tried=0;
            _blocked=null;
            Record(_clock.Armed?"armed":"suspended");
        }
        while (_events.TryPeek(out var peek))
        {
            if (!identity && now-peek.time<=DutyActivityClock.ExitWindow) break;
            if (!_events.TryDequeue(out var item)) break;
            var signal=item.signal;
            // An observation captured before the latest frame is compared with
            // the last live frame on exit, not with a different duty.
            bool valid=identity && now-item.time<=DutyActivityClock.ExitWindow &&
                (live || _clock.Correlated(item.time)) && (!context.Duty.IsInDuty ||
                 context.Duty.DungeonId==_owner.Dungeon || context.Duty.IsTransitioning);
            bool accepted=valid && !_clock.Finished && !context.DutyCompletionObserved && !exit &&
                _clock.Receive(signal,now);
            bool duplicate=!accepted && valid && (signal.Kind==ActivityKind.Expulsion && Expelled ||
                signal.Kind==ActivityKind.Warning && _clock.Armed);
            if (!duplicate || _lastDuplicate<0 || now-_lastDuplicate>1000)
            {
                Record("message",new { item.source, signal.Id, kind=signal.Kind.ToString(),signal.Elapsed,signal.Limit,
                    accepted, correlated=valid, duplicate, armed=_clock.Armed,
                    completed=context.DutyCompletionObserved,leaving=exit,ignoredAfterFinish=_clock.Finished, sinceRequestMs=_clock.LastRequest<0 ? -1 : now-_clock.LastRequest });
                if (duplicate) _lastDuplicate=now;
            }
            if (!accepted) continue;
            string message=Describe(_owner.Dungeon,_floor,signal);
            if (Expelled)
            {
                StopMessage=message;
                Record("expelled",new { preserveSave=true, repeat=false, passedExit=!live });
            }
            bool local=false;
            string delivery="unavailable";
            try { Service.Chat.Print("[DDH] "+message); local=true; } catch { }
            try { delivery=remote?.Invoke(message) ?? "unavailable"; } catch { }
            Record("notice",new { local, remote=delivery, stop=Expelled });
        }
        if (Expelled) return false;
        // Unknown exits can otherwise finalize before the system message is
        // delivered. Don't delay a normal clear or an independently proven wipe.
        return !context.Duty.IsInDuty && !context.DutyCompletionObserved && !context.DutyFailureObserved &&
            !context.StatusIsError && _clock.Correlated(now);
    }

    // Last priority, after all ordinary movement, combat, item and party updates.
    internal void After(FarmingScenario farming, long id, bool leaving, FloorPhaseController floor)
    {
        if (!_clock.Armed) return;
        long now=Environment.TickCount64;
        if (_key!=0)
        {
            var sample=DutyActivityInput.Observe(_key);
            _feedback.Observe(sample);
            if (!_feedback.Manual && !_feedback.TimerDropped && now<_observeUntil) return;
            bool retry=_feedback.Retry && _tries<3;
            Record("input-observation",new { key=_key, seen=_feedback.Seen, userInput=_feedback.Manual,
                before=_feedback.Before,after=sample.Timer,clientTimerDropped=_feedback.TimerDropped,
                retry,resetConfirmed=false });
            _key=0;
            if (retry) _clock.RetryUnobserved(now);
            else _tries=_tried=0;
        }
        if (!_clock.Due(now)) return;
        TrySend(now, farming, id, leaving, floor);
    }

    private void TrySend(long now, FarmingScenario farming,long id,bool leaving,FloorPhaseController floor)
    {
        int key=0, excluded=0;
        ActivitySample start=default;
        string? Dispatch()
        {
            if (!Eligible(farming,leaving) || !Owned(id) || !Live() ||
                !DeepDungeonScope.TryReadLive(out var state,out _) ||
                !_owner.Allows(in state,Service.ClientState.TerritoryType,context.Duty.DungeonId,context.Duty.Floor))
                return "live-scope";
            if (floor.ForceMovementInteractionProtected || floor.SprintPriority(DateTime.UtcNow).BlocksAutoSprint ||
                Coord.FixedPartyRuntimeBridge.BlocksFloorExploration) return "interaction";
            return DutyActivityInput.Dispatch(_tried | DutyActivityInput.Exclude(0,context.Configuration.SightPriorityHotkey),
                out key,out start,out excluded);
        }
        if (!_clock.TryDispatch(now, Dispatch, out var block))
        {
            if (_lastDeferred<0 || now-_lastDeferred>=15000 || _blocked!=block && now-_lastDeferred>=5000)
            {
                Record("deferred",new { reason=block,excluded,tried=_tried });
                _lastDeferred=now;
            }
            if (block=="keys-bound" && _tried!=0)
            {
                _tries=_tried=0;
                _clock.WaitForNextInterval(now);
            }
            _blocked=block;
            return;
        }
        _blocked=null;
        _key=key;
        _feedback.Start(start);
        _tried=DutyActivityInput.Exclude(_tried,key);
        _tries++;
        _observeUntil=now+750;
        Record("requested",new { key, attempt=_tries, excluded, window="game", before=start.Timer,
            casting=Service.LocalPlayer?.IsCasting,resetConfirmed=false });
    }

    internal static string Describe(uint dungeon,int floor,ActivitySignal signal)
    {
        string place=FsdEngine.ResolveActivityDungeonName(dungeon) ?? $"DD {dungeon}";
        if (signal.Kind==ActivityKind.Expulsion)
            return L10n.Text($"{place}第 {floor} 层因长时间无操作被系统强制退出。已停止循环并保留存档。",
                $"{place} F{floor}: removed for inactivity. Run stopped. Save preserved.");
        string left=signal.Remaining is int n ? L10n.Text($"，距强退约 {n} 分钟",$" (about {n} min left)") : "";
        return L10n.Text($"{place}第 {floor} 层收到系统无操作预警{left}。请立即手动接管。",
            $"{place} F{floor}: inactivity warning{left}. Take over now.");
    }

    internal void Record(string stage, object? detail=null)
    {
        try { context.RecordDiagnostic?.Invoke("duty-inactivity",new { stage,generation,region=Region,
            dungeon=_owner.Dungeon,floor=_floor,mode=_plan?.Mode.ToString(),rush=_plan?.SummitRush,detail }); }
        catch { /* A recorder failure must not alter save disposition. */ }
    }

    public void Dispose()
    {
        _clock.Close();
        if (_attached)
        {
            _attached=false;
            native.MessageReceived-=Native;
            ChatEvents.Message-=Chat;
        }
        _messages=null;
        _events.Clear();
    }
}
