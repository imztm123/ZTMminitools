#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Dalamud.Coord;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using DeepDungeon.Fsd.Dalamud.Runtime.Helpers;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;
using DeepDungeon.Fsd.Runtime;
using Xunit;

namespace FsdInteractionChecks;

[Collection("Batch5StatefulControllers")]
public sealed class SprintStabilityTests
{
    private static readonly DateTime T = DateTime.UnixEpoch;

    private sealed class Chests : INativeBoundary
    {
        public ChestPositionObservation View;
        public bool Accept = true;
        public int Calls;
        public void Locate(float distance, bool reply=false, bool blocked=false)
        {
            View = new(true,reply,distance<=2,blocked,42,new Vector3(distance,0,0),new NavigationRange(2),
                CombatSight.Clear,blocked?CombatSight.Blocked:CombatSight.Clear,blocked);
        }
        public SiteSearchBoundary? Search => null;
        public NavResult Execute(IClaimVerb? verb) => new(NavOutcome.Pending);
        public NavOutcome Navigate(Vector3 point, float radius) => NavOutcome.Pending;
        public void CancelMovement() { }
        public bool IsChestAccepted(ChestInteractionAttempt a, FloorObjectEvidenceSnapshot? e,out ChestLifecycleSnapshot s)
        { s = default; return false; }
        public bool IsChestTargetMissing(ChestInteractionAttempt a, FloorObjectEvidenceSnapshot? e) => false;
        public float ChestOpenTimeoutSeconds(ChestInteractionTarget target) => 30;
        public bool CanStartChest(ChestInteractionAttempt a) => Accept;
        public ChestPositionObservation ObserveChestPosition(ChestInteractionAttempt a, FloorObjectEvidenceSnapshot? e) => View;
        public EnemyChaseTarget? ChaseTarget(Vector3 p, bool allowNewTargets) => null;
        public bool TryChestInteract(ChestInteractionAttempt a, FloorObjectEvidenceSnapshot e,
            out ChestLifecycleSnapshot snapshot, out bool retry)
        {
            Calls++;
            a.NativeDispatchCount++;
            a.EntityId = 42;
            a.InteractionStartedAtUtc = T;
            a.NextInteractAt = T.AddSeconds(1);
            snapshot = default;
            retry = false;
            return true;
        }
    }

    private static OpStatus Tick(OpenChestOp op, Chests native, int ms=0, bool combat=false, bool dead=false)
    {
        var e = new FloorObjectEvidenceSnapshot(true,1,ms,T.AddMilliseconds(ms),Vector3.Zero,0,[],[],[],[]);
        var facts = new FloorFacts(82, 1, new Observation<int>(1,T,1), Vector3.Zero,
            ActorPose.Ordinary(Vector3.Zero,dead,combat),combat,dead,false,e);
        return op.Tick(facts,native,T.AddMilliseconds(ms),new OpAuthority(true,.1f,0));
    }

    private static SprintFloorPriority Priority(OpenChestOp? op=null,int ms=0,HoardChestRetryTracker? retry=null,bool frame=false)
        => SprintPriorityEvaluator.Observe(new(),new(),retry,op,frame,82,false,T.AddMilliseconds(ms), op?.GetType().Name);

    private static OpenChestOp Chest(float distance, FloorChestKind kind=FloorChestKind.Gold)
        => new(new ChestInteractionTarget(new(distance,0,0),kind));

    [Fact]
    public void Heaven82And89_DistantNavigationCombatResumeAndActualInteraction()
    {
        var native = new Chests();
        foreach (float distance in new[] {109.7f,106.2f,81.4f,44.4f})
        {
            var op = Chest(distance);
            var attempt = op.ActiveChestAttempt;
            native.Locate(distance);
            Assert.Equal(OpStatus.Running,Tick(op,native));
            var path=Priority(op);
            Assert.False(path.BlocksAutoSprint);
            Assert.Equal(distance,path.Distance);
            Assert.Equal(ChestSprintStage.Approach,path.Chest);
            Tick(op,native,100,true);
            Assert.Equal(ChestSprintStage.Interrupted, Priority(op,100).Chest);
            Assert.False(Priority(op,100).BlocksAutoSprint);
            Tick(op,native,200);
            Assert.False(Priority(op,200).BlocksAutoSprint);
            Assert.Same(attempt,op.ActiveChestAttempt);
            native.Locate(1.9f);
            native.Accept=false;
            Tick(op,native,300);
            op.OnNavArrived();
            Assert.Equal(ChestSprintStage.Preparing,Priority(op,300).Chest);
            Tick(op,native,400);
            Assert.True(Priority(op,400).BlocksAutoSprint);
            Assert.True(op.ProtectsCommit);
            op.OnNavArrived();
            native.Accept=true;
            Tick(op,native,500);
            Assert.True(Priority(op,500).BlocksAutoSprint);
            native.Locate(6,true);
            Tick(op,native,600);
            Assert.Equal(ChestSprintStage.WaitingReply,Priority(op,600).Chest);
            Tick(op,native,1200,true);
            Assert.False(Priority(op,1200).BlocksAutoSprint);
            native.Locate(8);
            Tick(op,native,1800);
            Assert.Equal(ChestSprintStage.Reapproach,Priority(op,1800).Chest);
            Assert.False(Priority(op,1800).BlocksAutoSprint);
            Assert.True(Priority(null,1800,frame:true).BlocksAutoSprint);
        }
        Assert.Equal(4,native.Calls);
    }

    [Fact]
    public void CapacityReopenAndSyncStepsRetainExclusiveAction()
    {
        var gold=Chest(2);
        var a=gold.ActiveChestAttempt!;
        var receipt=new GoldReceipt();
        receipt.BindFloor(2,1,1);
        receipt.Begin(a,42,100);receipt.End(a,true);
        a.EntityId=42; a.NativeDispatchCount=1;
        Assert.Equal("recorded",receipt.Observe(a,2,1,1,new(7222,4,0,1){Sequence=1},200));
        Assert.True(Priority(gold).BlocksAutoSprint);
        receipt.MarkSpent();
        Assert.Equal(ChestSprintStage.Capacity,Priority(gold).Chest);
        receipt.PrepareReopen(a);
        Assert.True(Priority(gold).BlocksAutoSprint);
        var silver=Chest(1,FloorChestKind.Silver);
        var b=silver.ActiveChestAttempt!;
        b.EntityId=42;b.NativeDispatchCount=1;
        Assert.True(b.ObserveSilver(5));
        Assert.True(Priority(silver).BlocksAutoSprint);
        b.SilverReliefIssued=true;
        b.PrepareSilverReopen();
        Assert.True(Priority(silver).BlocksAutoSprint);

        var adjust=Chest(2);
        var fields=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
        typeof(OpenChestOp).GetField("_temporaryZeroOffsetRequested",fields)!.SetValue(adjust,true);
        Assert.Equal(ChestSprintStage.Adjusting,Priority(adjust).Chest);
        typeof(OpenChestOp).GetField("_temporaryZeroOffsetRequested",fields)!.SetValue(adjust,false);
        typeof(OpenChestOp).GetField("_postVerifyMicroStepNav",fields)!.SetValue(adjust,new NavigateOp(Vector3.One));
        Assert.True(Priority(adjust).BlocksAutoSprint);
    }

    [Fact]
    public void ExpiredBackoffReleasesSprintButCannotSpendOrResolveTreasure()
    {
        var tracker=new HoardChestRetryTracker(82);
        var a=tracker.GetOrCreate(Vector3.Zero);
        var b=tracker.GetOrCreate(new(8,0,0));
        a.RecordFailure(true,false,"nav",T);
        b.RecordFailure(false,false,"interact",T.AddMilliseconds(700));
        var all=Priority(null,1000,tracker);
        Assert.Equal(2,all.RetryWaiting);
        Assert.Equal(1700,all.RetryMs);
        Assert.Equal(1,Priority(null,2000,tracker).RetryWaiting);
        Assert.True(Priority(null,2699,tracker).BlocksAutoSprint);
        var expired=Priority(null,2700,tracker);
        Assert.Equal(0,expired.RetryMs);
        Assert.False(expired.BlocksAutoSprint);
        Assert.Equal(2,expired.RetryPending);
        Assert.True(tracker.HasRetryPending && tracker.HasPending);
        Assert.Equal(1,a.ObservationFailures);
        Assert.Equal(1,b.InteractionFailures);
        Assert.False(Priority(Chest(84),60000,tracker).BlocksAutoSprint);
        a.MarkCancelled("suspended",T.AddSeconds(3));
        b.MarkExternallyCompleted(1,"other",T.AddSeconds(3));
        Assert.False(Priority(null,3100,tracker).BlocksAutoSprint);
        Assert.Equal(HoardChestLifecycleState.ExternallyCompleted,b.State);
        Assert.Equal(HoardChestLifecycleState.Cancelled,a.State);
        Assert.True(tracker.HasPending);
    }

    [Fact]
    public void CurrentFrameItemAndIntuitionPreserveTheWholeWindow()
    {
        var use=new FloorItemUseSession();
        var pending=use.Begin(new(FloorItemUseKind.Pomander,13),FloorItemUsePurpose.Automatic,2,T,"test",false,0,0,1);
        var intuition=new PendingIntuitionState();
        intuition.MarkUsed(82,T,1);
        bool Block(int ms)=>SprintPriorityEvaluator.HasFloorPriority(use,intuition,null,Chest(109.7f),false,82,false,T.AddMilliseconds(ms));
        Assert.True(Block(5000));
        use.Confirm(pending);
        Assert.True(Block(5000));
        use.BeginUpdate();
        Assert.True(Block(1499));
        Assert.False(Block(1500));
    }

    private static AutoSprintDispatchLedger NewLedger() => new(new(),new());

    private static AutoSprintDispatchLedger Stopped(bool combat=true,bool prior=true)
    {
        var d=NewLedger();
        if (prior)
        {
            d.CompleteAttempt(0,true);
            d.ObserveSprintStatus(.2,true);
            d.RefreshConfirmation(.2,true,out _);
            d.ObserveSprintStatus(2,false);
        }
        for (int i=1;i<=3;i++)
        {
            Assert.True(d.TryBeginAutoAttempt(i*10));
            d.CompleteAttempt(i*10,true);
            Assert.False(d.RefreshConfirmation(i*10+3,false,out var timeout));
            Assert.True(timeout);
            d.RecordStatusTimeout(i*10+3,combat);
        }
        Assert.Equal("status-timeout-streak",d.AutoStoppedReason);
        return d;
    }
    private static bool Probe(AutoSprintDispatchLedger d,double t,bool combat=false,bool safe=true,bool? ready=true)
    {
        d.ObserveSkillReadiness(t,ready);
        return d.TryBeginTimeoutRecovery(t,combat,safe);
    }

    [Fact]
    public void RealConfirmationIsRequiredAfterOneBoundedPostCombatProbe()
    {
        var d=Stopped();
        Assert.False(Probe(d,92.99));
        for(int i=0;i<20;i++)Assert.False(Probe(d,93+i*.25,true));
        for(int i=0;i<8;i++)Assert.False(Probe(d,100+i*.25));
        Assert.False(Probe(d,102,safe:false)); // active item, cast or mechanic
        for(int i=0;i<8;i++)Assert.False(Probe(d,103+i*.25));
        Assert.False(Probe(d,105,ready:null));
        for(int i=0;i<8;i++)Assert.False(Probe(d,106+i*.25));
        Assert.True(Probe(d,108));
        Assert.Equal(3,d.ConsecutiveStatusTimeouts);
        Assert.False(d.TryBeginAutoAttempt(110));
        d.CompleteAttempt(108,true);
        Assert.Equal("probe-pending",d.RecoveryResult);
        Assert.Equal("status-timeout-streak",d.AutoStoppedReason);
        d.ObserveSprintStatus(108.2,true);
        Assert.Equal(2,d.ConfirmedSubmissionCount);
        Assert.Equal("probe-confirmed",d.RecoveryResult);
        Assert.Equal("",d.AutoStoppedReason);
        Assert.Equal(0,d.ConsecutiveStatusTimeouts);
        d.RefreshConfirmation(108.2,true,out _);
        d.ObserveSprintStatus(127,false);
        Assert.True(d.TryBeginAutoAttempt(128));
    }

    [Theory]
    [InlineData("timeout")]
    [InlineData("rejected")]
    [InlineData("unknown")]
    public void FailedProbeCannotStartPeriodicReplays(string result)
    {
        var d=Stopped();
        for(int i=0;i<8;i++)Assert.False(Probe(d,100+i*.25));
        Assert.True(Probe(d,102));
        if (result=="unknown")d.MarkSubmissionUncertain(102,"native");
        else d.CompleteAttempt(102,result!="rejected");
        if (result=="timeout")
        {
            Assert.False(d.RefreshConfirmation(105,false,out bool timeout));
            Assert.True(timeout);
            d.RecordStatusTimeout(105,false);
        }
        for(int i=0;i<16000;i++)
        {
            double t=106+i*.25;
            Assert.False(d.TryBeginAutoAttempt(t));
            Assert.False(Probe(d,t));
        }
        Assert.NotEmpty(d.AutoStoppedReason);
        Assert.Equal(result=="unknown",d.SubmissionUncertain);
    }

    [Fact]
    public void ReadyOrElapsedTimeAloneCannotRearmAStop()
    {
        foreach(var d in new[]{Stopped(combat:false),Stopped(prior:false),Stopped()})
        {
            if (d.RecoveryEligible) d.MarkSubmissionUncertain(50,"uncertain");
            for(int i=0;i<120;i++)Assert.False(Probe(d,100+i*.25));
            Assert.False(d.TryBeginAutoAttempt(4000));
        }
        var ledger=Stopped();
        Assert.False(Probe(ledger,100));
        Assert.False(Probe(ledger,103)); // long frame resets progress
        ledger.ObserveActionQueue(103,true);
        for(int i=0;i<16;i++)Assert.False(Probe(ledger,103+i*.25));
        ledger.ObserveActionQueue(107,false);
        ledger.ObserveAnimationLock(107,true);
        for(int i=0;i<16;i++)Assert.False(Probe(ledger,107+i*.25));
        ledger.ObserveAnimationLock(111,false);
        ledger.ObservePriority(111,true);
        for(int i=0;i<16;i++)Assert.False(Probe(ledger,111+i*.25));
        ledger.ObservePriority(115,false);
        for(int i=0;i<8;i++)Assert.False(Probe(ledger,115+i*.25));
        ledger.InterruptRecovery();
        Assert.False(Probe(ledger,117));
        ledger.ResetSession();
        Assert.False(ledger.RecoveryEligible);
        Assert.Empty(ledger.AutoStoppedReason);
        Assert.Empty(ledger.RecoveryResult);
    }

    [Fact]
    public void NativeUnavailableHasItsOwnStopAndNoTimeoutProbe()
    {
        var d=NewLedger();
        for(int i=0;i<3;i++)
        {
            Assert.True(d.TryBeginAutoAttempt(i*3));
            d.RecordNativeUnavailable(i*3);
        }
        Assert.Equal("native-unavailable",d.AutoStoppedReason);
        Assert.Equal(0,d.ConsecutiveStatusTimeouts);
        Assert.False(Probe(d,100));
        Assert.False(d.TryBeginAutoAttempt(200));
        d.ResetSession();
        Assert.Equal(0,d.ConsecutiveNativeFailures);
    }

    [Theory]
    [InlineData("pre")]
    [InlineData("invoke")]
    [InlineData("unsent")]
    [InlineData("accepted")]
    public void EveryAttemptReleasesExecutionOwnershipOnError(string stage)
    {
        var guard=new SprintAttemptGuard();
        var ledger=NewLedger();
        Assert.Throws<InvalidOperationException>(()=>guard.Run(ledger,10,t=>
        {
            Assert.True(guard.InProgress);
            guard.Run(ledger,10,_=>Assert.Fail("reentrant call"));
            if(stage!="pre")guard.EnterCall();
            if(stage=="unsent")guard.NotSent();
            if(stage=="accepted"){ledger.CompleteAttempt(t,true);guard.Accounted();}
            throw new InvalidOperationException("simulated");
        }));
        Assert.False(guard.InProgress);
        Assert.Equal(stage=="invoke",ledger.SubmissionUncertain);
        Assert.Equal(stage=="accepted",ledger.ConfirmationPending);
        Assert.False(ledger.TryBeginAutoAttempt(11));
        Assert.Equal(stage is "pre" or "unsent",ledger.TryBeginAutoAttempt(12));
    }

    private sealed class FakePotion : IRecoveryProbe
    {
        public bool Throw, Started, Used;
        public int Calls;
        public bool Update(in DeepDungeonStateSnapshot state,ref bool useStarted)
        {
            Calls++;
            useStarted=Started;
            if (Throw) throw new InvalidOperationException();
            return Used;
        }
    }

    [Fact]
    public void PreflightErrorsBackOffAndDoNotImpersonateDispatch()
    {
        var gate=new RecoveryPriorityGuard();
        var potion=new FakePotion{Throw=true};
        for(int i=0;i<600;i++)Assert.False(gate.Poll(potion,default,10000+i*10));
        Assert.Equal(3,potion.Calls);
        Assert.NotNull(gate.Error);
        potion.Throw=false;potion.Used=potion.Started=true;
        Assert.True(gate.Poll(potion,default,16000));
        Assert.Null(gate.Error);
        potion.Throw=true;
        Assert.True(gate.Poll(potion,default,18000));
        Assert.True(gate.Poll(potion,default,18999));
        Assert.False(gate.Poll(potion,default,19000));
        Assert.False(gate.Uncertain(19000));
        Assert.Equal(5,potion.Calls);
    }

    [Fact]
    public void DiagnosticsAreRateLimitedAndStopsAreLocalizedOnce()
    {
        var gate=new SprintReportGate();
        Assert.True(gate.Write(1000,"chest",1,1));
        for(int i=1;i<=600;i++)Assert.False(gate.Write(1000+i*16,"chest",1,1));
        Assert.Equal(9600,gate.Duration(10600));
        Assert.True(gate.Write(31000,"chest",1,1));
        Assert.True(gate.Write(31001,"submitted",2,2));
        Assert.True(gate.Write(31020,"confirmed",3,3));
        Assert.True(gate.Notify("status-timeout-streak"));
        Assert.False(gate.Notify("status-timeout-streak"));
        Assert.False(gate.Notify(""));
        Assert.True(gate.Notify("status-timeout-streak"));
        foreach(var reason in new[]{"status-timeout-streak","submission-uncertain","native-unavailable","native-disabled"})
        {
            Assert.Contains("冲刺",AutoSprintController.Notice(reason,false,false));
            Assert.Contains("衝刺",AutoSprintController.Notice(reason,false,true));
            Assert.Contains("sprint",AutoSprintController.Notice(reason,true,false));
        }
    }

    [Fact]
    public void RunDiagnosticCapturesAOneFramePotionAndCoalescesUnchangedNavigation()
    {
        var settings=new FsdSettings { AutoSprint=true };
        settings.SelectMovementScope(2,false);
        using var controller=new AutoSprintController(settings,null);
        var ctx=(RunContext)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(RunContext));
        ctx.FarmingPlan=new FarmingPlan(FarmingMode.DeepProgression,SaveUse.Create,1,1,false,false,true,true,false)
            { DungeonId=2,FixedParty=new(true,FixedPartyRole.Member) };
        var data=new List<System.Text.Json.JsonElement>();
        ctx.RecordDiagnostic=(s,o)=>{if(s=="sprint-state")data.Add(System.Text.Json.JsonSerializer.SerializeToElement(o));};
        var state=new DeepDungeonStateSnapshot(true,true,true,2,82,DeepDungeonFloorKind.Mob,false,1);
        var op=Chest(109.7f);
        var chest=new Chests();
        chest.Locate(109.7f);
        Tick(op,chest);
        var summary=new SprintOperations(Priority(op),false,false,null,null,false,false,false,false,false);
        for (int i=0;i<600;i++)controller.ReportFrame(ctx,state,summary);
        Assert.Single(data);
        Assert.Equal(109.7f,data[0].GetProperty("chestDistance").GetSingle());
        Assert.Equal("Approach",data[0].GetProperty("chest").GetString());
        Assert.Equal("Member",data[0].GetProperty("role").GetString());
        controller.ReportFrame(ctx,state,summary with {Potion=true});
        Assert.True(data[1].GetProperty("potion").GetBoolean());
        controller.ReportFrame(ctx,state,summary with {Food=true});
        Assert.True(data[2].GetProperty("food").GetBoolean());
        Assert.Equal(3,data.Count);
    }

    public static IEnumerable<object[]> Plans()
    {
        for(uint area=1;area<=4;area++)
        foreach(var mode in Enum.GetValues<FarmingMode>())
        {
            yield return [area,mode,-1,false];
            if (mode==FarmingMode.DeepProgression)yield return [area,mode,-1,true];
            if (mode is FarmingMode.Hoard or FarmingMode.SpeedLeveling or FarmingMode.DeepProgression)
            {
                yield return [area,mode,0,false];
                yield return [area,mode,1,false];
            }
        }
    }

    [Theory, MemberData(nameof(Plans))]
    public void AllModesYieldForActionsNotMovingTowardSites(uint area,FarmingMode mode,int role,bool summit)
    {
        var targets=FarmingTargetPolicy.Constrain(mode,new FarmingTargets(true,true,true,false));
        var use=mode is FarmingMode.Aetherpool or FarmingMode.HoardDiscovery?SaveUse.Prepared:SaveUse.Create;
        int floor=summit?FarmingPlan.SummitEntry(area):mode==FarmingMode.Hoard?HoardEntryPolicy.DefaultEntry(area):1;
        Assert.True(FarmingPlan.TryCreateForRun(mode,use,floor,1,false,targets.Hoard,targets.Gold,targets.Silver,
            targets.Bronze,out var plan,out var why,area,summit),why);
        var run=plan! with {FixedParty=role<0?FixedPartyOptions.Disabled:new(true,(FixedPartyRole)role)};
        if(run.IsTeam)targets=TeamPolicy.Targets(run.Mode,run.FixedParty.Role);
        var kind=targets.Gold?FloorChestKind.Gold:targets.Silver?FloorChestKind.Silver:FloorChestKind.Banded;
        var op=Chest(109.7f,kind);
        var native=new Chests();
        native.Locate(109.7f);
        Tick(op,native);
        var settings=new FsdSettings { AutoSprint=false,SeparateMovement=true };
        settings.MovementFor(area).AutoSprint=true;
        settings.MovementFor(area).AutoSprintCustomSkipStatusIds=[123,123,50];
        settings.SelectMovementScope(run.DungeonId,false);
        var priority=new SprintOperations(Priority(op),false,false,null,null,false,false,false,false,false);
        var snapshot=new AutoSprintSnapshot(settings.ActiveMovement().AutoSprint,true,true,false,false,false,
            AutoSprintSkipStatuses.Merge(settings.ActiveMovement().AutoSprintCustomSkipStatusIds).Contains(456),
            priority.Priority,.5,.5);
        Assert.True(AutoSprintPolicy.ShouldSprint(snapshot));
        foreach(var busy in new[]{priority with {Food=true},priority with {Potion=true},
            priority with {PotionUncertain=true},priority with {Leaving=true},priority with {Bridge=true},
            priority with {Floor=Priority(op,frame:true)}})
            Assert.False(AutoSprintPolicy.ShouldSprint(snapshot with {PriorityOperationActive=busy.Priority}));
        Assert.False(AutoSprintPolicy.ShouldSprint(snapshot with {PlayerDead=true}));
        Assert.False(AutoSprintPolicy.ShouldSprint(snapshot with {InDeepDungeon=false}));
        Assert.False(AutoSprintPolicy.ShouldSprint(snapshot with {ZoneBlocked=true}));
        Assert.False(AutoSprintPolicy.ShouldSprint(snapshot with {ActionBlocked=true}));
        Assert.False(AutoSprintPolicy.ShouldSprint(snapshot with {SecondsSinceActionUnblocked=.499}));
        Assert.False(AutoSprintPolicy.ShouldSprint(snapshot with {HasSprintBlockingStatus=
            AutoSprintSkipStatuses.Merge(settings.ActiveMovement().AutoSprintCustomSkipStatusIds).Contains(123)}));
        settings.SelectMovementScope(area==4?1:area+1,false);
        Assert.False(AutoSprintPolicy.ShouldSprint(snapshot with {Enabled=settings.ActiveMovement().AutoSprint}));
        settings.SelectMovementScope(run.DungeonId,false);
        settings.SeparateMovement=false;
        Assert.False(settings.ActiveMovement().AutoSprint);
    }

    [Theory]
    [InlineData(1u,200)]
    [InlineData(2u,100)]
    [InlineData(3u,100)]
    [InlineData(4u,100)]
    public void BossPauseResultAndExitPreserveScope(uint dungeon,byte result)
    {
        var state=new DeepDungeonStateSnapshot(true,true,true,dungeon,80,DeepDungeonFloorKind.Boss,false,1);
        bool orbit=dungeon is 1 or 2;
        Assert.Equal(orbit,BossKiteSpeedPauseBridge.SuppressOrbitSpeed(state,true,orbit));
        state=state with {Floor=result,FloorKind=DeepDungeonFloorKind.Result};
        Assert.False(BossKiteSpeedPauseBridge.SuppressOrbitSpeed(state,true,orbit));
        Assert.Equal(0f,DeepDungeonFloorClassifier.AutomaticYOffset(state));
        var timing=new AutoSprintTiming();
        var d=new AutoSprintDispatchLedger(timing.Attempts,new());
        Assert.True(timing.BeginFrame(10,dungeon,80));
        d.MarkSubmissionUncertain(10,"unknown");
        timing.ResetContext(12);
        Assert.False(timing.BeginFrame(15,dungeon,80));
        Assert.False(d.TryBeginAutoAttempt(20));
        Assert.True(timing.BeginFrame(21,dungeon,result));
        d.ResetSession();
        Assert.True(d.TryBeginAutoAttempt(22));
        Assert.False(d.ConfirmationPending);
    }
}
