#nullable enable
using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Actions;
using DeepDungeon.Fsd.Runtime;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace DeepDungeon.Fsd.Dalamud
{
    internal static class TwMovement
    {
        // The public report must not contain exception messages, scan patterns or provider-supplied text.
        internal static string Reason(string? raw)
        {
            if(string.IsNullOrWhiteSpace(raw))return "none";
            var colon=raw.IndexOf(':');
            var code=colon<0?raw:raw[..colon];
            if(code.Length>56 || code.Length==0 || !code.All(c=>char.IsAsciiLetterOrDigit(c)||c=='-'))return "other";
            return code;
        }
    }
}

namespace DeepDungeon.Fsd.Dalamud.Actions
{
    internal sealed partial class ForceMovementHook
    {
        private long _calls,_eligible,_applied;
        private int _lastEligible=-1, _lastOther=-1;
        internal (int EligibleId,int OtherId) LastIds =>
            (Volatile.Read(ref _lastEligible), Volatile.Read(ref _lastOther));
        internal (long Calls,long Eligible,long Applied) Observed =>
            (Interlocked.Read(ref _calls),Interlocked.Read(ref _eligible),Interlocked.Read(ref _applied));

        partial void ObservePermission(bool applied,uint action)
        {
            if (!_diagnosticsEnabled)return;
            Interlocked.Increment(ref _calls);
            if(AllowedIds.Contains(action))
            {
                Interlocked.Increment(ref _eligible);
                Volatile.Write(ref _lastEligible,(int)action);
            }
            else if(action<=4096)Volatile.Write(ref _lastOther,(int)action);
            if(applied)Interlocked.Increment(ref _applied);
        }
    }
}

namespace DeepDungeon.Fsd.Dalamud.Runtime.Helpers
{
    internal sealed partial class ForceMovementController
    {
        private long _nextForceReport;
        private string? _lastCheck;
        // This callback may run on the native input path. No logging, allocations
        // or game reads here. Export only from the framework thread.
        partial void TraceCheck(bool safe,string reason) =>
            Volatile.Write(ref _lastCheck,safe ? "permitted" : reason);
        internal (long Calls,long Eligible,long Applied) ForceCounts =>
            (_hook as ForceMovementHook)?.Observed ?? default;
        internal string LastPermission => TwMovement.Reason(Volatile.Read(ref _lastCheck));
        internal string LastGuard => TwMovement.Reason(_lastDetail);
        internal (int EligibleId,int OtherId) RecentIds =>
            (_hook as ForceMovementHook)?.LastIds ?? (-1,-1);
        private string? _firstProblem;
        private (string Stage,string Detail,uint Area,bool Separate,bool Requested,bool Override,bool Owner,bool Ready,bool Safe) _lastForceKey;
        private (long Calls,long Eligible,long Applied) _lastCounters;

        partial void ObserveForce(string stage,string reason)
        {
            try
            {
                var (area,forced,settings)=_configuration.InspectMovement();
                var key=(stage,reason,area,_configuration.SeparateMovement,settings.ForceMovementEnabled,forced,IsOperationalOwner,IsReady,_safetyAllowed);
                long now=Environment.TickCount64;
                if(_lastForceKey==key && now<_nextForceReport)return;
                var counts=(_hook as ForceMovementHook)?.Observed ?? default;
                _nextForceReport=now+3000;
                if(_lastForceKey==key && counts==_lastCounters)return;
                _lastCounters=counts;
                _lastForceKey=key;
                string code=TwMovement.Reason(reason);
                if(stage=="unavailable" && _firstProblem==null)
                {
                    _firstProblem=code;
                    TwTrace.Emit("tw-force-state",new {stage="first-failure",reason=code,area,forced},
                        "force-first",code,true);
                }
                TwTrace.Emit("tw-force-state",new {
                    stage,reason=code,area,separate=_configuration.SeparateMovement,
                    shared=_configuration.ForceMovementEnabled,requested=settings.ForceMovementEnabled,temporary=forced,
                    effective=settings.ForceMovementEnabled||forced,owner=IsOperationalOwner,
                    initialized=_hook!=null,ready=IsReady,scope=_scopeAllowed,safe=_safetyAllowed,
                    unavailable=IsUnavailable,firstFailure=_firstProblem,
                    calls=counts.Calls,eligible=counts.Eligible,applied=counts.Applied,
                    protectedCalls=counts.Eligible-counts.Applied,
                    lastCheck=LastPermission, recentAction=RecentIds.EligibleId, lastOther=RecentIds.OtherId,
                    permitted=IsOperationalOwner && !IsUnavailable && IsReady && _scopeAllowed && _safetyAllowed,
                    observedApplication=counts.Applied>0
                },"force-"+(stage=="safety-paused"?"protection":"state"),
                $"{stage}/{code}/{area}/{forced}/{settings.ForceMovementEnabled}/{counts.Applied}/{counts.Calls}",true);
            }
            catch(Exception ex){TwTrace.Emit("tw-force-state",new {stage="probe-error",error=ex.GetType().Name},"force-error","probe");}
        }
    }

    internal sealed partial class AutoSprintController
    {
        private long _nextSprintReport;
        internal string CurrentSprintStage { get; private set; } = "not-sampled";
        private (string Stage,uint Area,bool Separate,bool Configured,uint? Status,bool Active,bool Pending,string Stop,int Skips) _sprintKey;
        private uint? _actionStatus;
        private long _sentAt;
        private int _attemptNumber;
        private bool _lastManual;

        partial void SampleSprint(uint? actionStatus) => _actionStatus=actionStatus;

        partial void TraceSprint(string stage,HashSet<uint>? blocked)
        {
            try
            {
                var (area,_,settings)=_configuration.InspectMovement();
                int skipFingerprint=0;
                if(blocked!=null)foreach(uint id in blocked)skipFingerprint^=id.GetHashCode();
                var key=(stage,area,_configuration.SeparateMovement,settings.AutoSprint,_actionStatus,_dispatch.SprintStatusActive,
                    _dispatch.ConfirmationPending,_dispatch.AutoStoppedReason,skipFingerprint);
                long now=Environment.TickCount64;
                if(_sprintKey==key && now<_nextSprintReport)return;
                _nextSprintReport=now+30000;
                _sprintKey=key;
                var skip=blocked?.Order().Take(16).ToArray();
                var code=TwMovement.Reason(stage);
                CurrentSprintStage=code;
                TwTrace.Emit("tw-sprint-state",new {
                    stage=code,area,separate=_configuration.SeparateMovement,shared=_configuration.AutoSprint,
                    configured=settings.AutoSprint,owner=IsOperationalOwner,disabled=_permanentlyDisabled,
                    status50=blocked==null ? (bool?)null : _dispatch.SprintStatusActive,skippedBy=skip,actionStatus=blocked==null?null:_actionStatus,
                    pending=_dispatch.ConfirmationPending,stop=TwMovement.Reason(_dispatch.AutoStoppedReason),
                    last=TwMovement.Reason(_dispatch.LastOutcome),blocked=TwMovement.Reason(_dispatch.LastBlockedReason),
                    attempts=_attemptNumber,confirmed=_dispatch.ConfirmedSubmissionCount,
                    independent=_dispatch.IndependentBuffGainCount,timeouts=_dispatch.ConsecutiveStatusTimeouts,
                    uncertain=_dispatch.SubmissionUncertain
                },"sprint-state",$"{code}/{area}/{settings.AutoSprint}/{_configuration.SeparateMovement}/{_actionStatus}/{_dispatch.SprintStatusActive}/{_attemptNumber}/{skipFingerprint}",true);
            }
            catch (Exception ex){TwTrace.Emit("tw-sprint-state",new {stage="probe-error",error=ex.GetType().Name},"sprint-error","probe");}
        }

        partial void TraceSprintResult(string step,bool manual,string? problem)
        {
            long now=Environment.TickCount64;
            if(!manual && step=="attempt"){_attemptNumber++;_sentAt=0;}
            if(step=="submitted"){_sentAt=now;_lastManual=manual;}
            if(step is "status-confirmed" or "status-timeout")manual=_lastManual;
            var code=TwMovement.Reason(problem);
            var movement=_configuration.InspectMovement();
            TwTrace.Emit("tw-sprint-state",new
            {
                stage=step,manual,attempt=_attemptNumber,reason=code,actionStatus=_actionStatus,
                area=movement.Area, configured=movement.Selected.AutoSprint,
                status50=_dispatch.SprintStatusActive,pending=step!="status-confirmed" && _dispatch.ConfirmationPending,
                sinceSubmissionMs=_sentAt>0 && now>=_sentAt ? (long?)(now-_sentAt) : null,
                withinWallWindow=step=="status-confirmed" && _sentAt>0 && now>=_sentAt ?
                    (bool?)(now-_sentAt<=AutoSprintConfirmationWindow.TimeoutSeconds*1000) : null,
                stop=TwMovement.Reason(_dispatch.AutoStoppedReason),timeouts=_dispatch.ConsecutiveStatusTimeouts,
                confirmed=_dispatch.ConfirmedSubmissionCount,independent=_dispatch.IndependentBuffGainCount
            },"sprint-"+step,$"{code}/{_attemptNumber}/{_dispatch.ConfirmedSubmissionCount}");
        }

        partial void TraceRecast(int group,RecastDetail? before,RecastDetail? after,string? error)
        {
            static object? View(RecastDetail? detail) => detail is { } d ?
                new { active=d.IsActive,action=d.ActionId,
                    elapsed=float.IsFinite(d.Elapsed)?(float?)d.Elapsed:null,total=float.IsFinite(d.Total)?(float?)d.Total:null } : null;
            var failure=TwMovement.Reason(error);
            TwTrace.Emit("tw-sprint-state",new { stage="recast",group,attempt=_attemptNumber,detail=before.HasValue,
                before=View(before),after=View(after),failure },"sprint-recast",$"{group}/{_attemptNumber}/{failure}");
        }
    }
}
