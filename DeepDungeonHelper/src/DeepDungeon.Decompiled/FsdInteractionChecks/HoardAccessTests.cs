#nullable enable
using System;
using System.Collections;
using System.Collections.Generic;
using System.Numerics;
using System.Reflection;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Dalamud.Coord;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;
using DeepDungeon.Fsd.Runtime;
using MasterPlayer.MechanicRuntime;
using Xunit;

namespace FsdInteractionChecks;

// Extracted from the five local EO incidents on 2027-01-02. The server
// did not log a collision map. Keep unknown rays blocked in factual replay.
// Alternate positions, additional mobs and successful lifts are separate probes.
public sealed partial class FlexibleDynamicOffsetTests
{
    private sealed record Miss(string At,byte Floor,Vector3 Chest,Vector3 Player,float Distance,
        int[] FailedAt,int AbandonedAt,Vector3[] Blockers);
    private static readonly Miss[] Misses=[
        new("17:05:16.919",22,new(-358.8419f,0.00999999f,361.6587f),new(-358.99094f,0.00999999f,361.7279f),0.16433448f,
            [0,2482,7103,13613],59173,[new(-364.61438f,0.0099999895f,356.80164f)]),
        new("17:38:01.968",25,new(298.3541f,0.009999705f,-355.4762f),new(298.52557f,0.009999752f,-355.4724f),0.17152002f,
            [0,2249,6510,12797],56656,[new(298.8479f,0.009999789f,-367.8188f)]),
        new("18:00:47.545",22,new(173.67891f,0.00999999f,-236.85269f),new(173.84427f,0.00999999f,-236.87498f),0.16685545f,
            [0,2902,7229,13565],67623,[new(173.52266f,0.00999999f,-238.74602f),new(174.73096f,0.0099999895f,-228.53436f)]),
        new("18:35:06.042",22,new(173.67891f,0.00999999f,-236.85269f),new(173.8572f,0.00999999f,-236.84317f),0.17853777f,
            [0,2504,6998,14166],85861,[new(170.09229f,0.00999999f,-241.47406f),new(164.5781f,0.0099999895f,-240.4267f)]),
        new("19:01:45.326",22,new(367.91458f,2.3039405f,-361.3743f),new(367.375f,2.4709623f,-361.875f),0.75481564f,
            [0,3983,9351,15820],122745,[new(367.20825f,2.3039405f,-360.28082f),new(374.45978f,0.0099999895f,-369.1548f),new(360.09766f,2.1590955f,-368.42914f)]),
    ];

    private sealed class Field : IHoardField
    {
        public List<HoardThreat> Enemies {get;}=new();
        public float Range {get;set;}=25;
        public float Height {get;set;}=-7;
        internal bool Safe=true, Map=true, Sync=true;
        internal ulong Cast;
        public bool CastingOn(ulong target)=>Cast!=0 && Cast==target;
        internal int Raised,Released,Probes;
        internal Func<Vector3,float,bool> Ray=(_,offset)=>offset>=-3.6f;
        public bool Observe(Vector3 player,Vector3 chest,ulong locked)=>Safe;
        public bool Ground(Vector3 player,Vector3 seed,out Vector3 point)
        {
            point=seed;
            return Map;
        }
        public bool Clear(Vector3 point,Vector3 target,float height)
        {
            ++Probes;
            return HoardAccess.Distance2(point,target)<=Range*Range && Ray(point,height);
        }
        public bool Lift(float height)
        {
            ++Raised;
            if(Sync) Height=height;
            return true;
        }
        public void Release() { ++Released; Height=-7; }
    }

    private static (OpenChestOp Op, FakeBoundary Native, FloorFacts Facts, HoardChestRetryEntry Entry)
        BlockedStart(Miss incident,Field field,bool open=true,Func<ChestOffsetRaiseGateResult>? gate=null)
    {
        var player=incident.Player;
        var chest=incident.Chest;
        const ulong objectId=0x10000ACDF;
        var obj=new FloorObjectEvidence(0,objectId,51,HoardChestRetryEntry.BandedChestBaseId,chest,true,"Treasure",0);
        var banded=new FloorChestEvidence(obj,FloorChestKind.Banded,true,NativeTreasureCompletionKind.TreasureState,0,0);
        var facts=MakeFacts(player) with {Floor=incident.Floor,PassageOpen=open,
            Evidence=new FloorObjectEvidenceSnapshot(true,1,1,Start,player,1,[banded],[],[],[])};
        var entry=new HoardChestRetryEntry(incident.Floor,chest,51);
        var fake=new FakeBoundary{HoardField=field,
            Obs=new(true,false,true,true,objectId,chest,new NavigationRange(2),CombatSight.Clear,CombatSight.Blocked,true),
            NearbyChase=new EnemyChaseTarget(666,chest+Vector3.UnitX)};
        var op=new OpenChestOp(new ChestInteractionTarget(chest,FloorChestKind.Banded),
            hoardChest:entry, hoardMode:()=>true,hoardTarget:()=>true,
            evaluateChestOffsetRaise:(_,_)=>gate?.Invoke()??ChestOffsetRaiseGateResult.BlockedByHostile);
        Assert.Equal(OpStatus.Running,op.Tick(facts,fake,Start,MakeAuth()));
        Assert.True(op.OnNavUnreachable(CreateExhaustion(chest),Start.AddMilliseconds(100),fake,false,false));
        return (op,fake,facts,entry);
    }

    [Theory,InlineData(0),InlineData(1),InlineData(2),InlineData(3),InlineData(4)]
    public void Replay_real_failures_no_safe_evidence_no_blind_interaction_or_immediate_retry(int index)
    {
        var log=Misses[index];
        // The recorded endDistance is 3D; interaction range uses XZ.
        Assert.InRange(MathF.Abs(Vector3.Distance(log.Player,log.Chest)-log.Distance),0,.002f);
        var range=new NavigationRange(2);
        Assert.True(range.Contains(log.Player,log.Chest));
        Assert.Equal(range.DistanceSquared(log.Player,log.Chest),HoardAccess.Distance2(log.Player,log.Chest));
        var old=new HoardChestRetryEntry(log.Floor,log.Chest,51);
        foreach(var ms in log.FailedAt)
        {
            old.BeginAttemptIfReady(Start.AddMilliseconds(ms));
            old.RecordFailure(true,false,"Unreachable",Start.AddMilliseconds(ms));
        }
        Assert.Equal("observation-retries-exhausted",old.LastFailureReason);
        Assert.Equal(4,old.ObservationFailures);
        Assert.Equal(0,old.InteractionFailures);

        // Each recorded blocker was seen on its own attempt, not necessarily together.
        foreach(var pos in log.Blockers)
        {
            var env=new Field {Map=false};
            env.Enemies.Add(new(1,pos,120000,true,true,false));
            var (op,b,frame,entry)=BlockedStart(log,env);
            Assert.Equal(OpStatus.Failed,op.Tick(frame,b,Start.AddMilliseconds(200),MakeAuth()));
            op.OnRetired();
            entry.RecordFailure(true,false,"Unreachable",Start.AddMilliseconds(200));
            Assert.True(entry.Parked);
            Assert.True(entry.IsBlockingPending);
            foreach(var ms in log.FailedAt)
            {
                var t=Start.AddMilliseconds(200+ms);
                entry.BeginAttemptIfReady(t);
                Assert.False(entry.Recheck(t,false,true,default));
                Assert.True(entry.Parked);
            }
            Assert.Equal(1,entry.ObservationFailures);
            Assert.Equal(0,env.Raised);
            Assert.Equal(0,b.Interactions);
            Assert.Equal(0,b.BlockerQueries);
            Assert.Null(op.Claim.Verb);
            var idle=Start.AddMilliseconds(200+log.AbandonedAt-3200);
            Assert.False(entry.Recheck(idle,true,true,default));
            Assert.True(entry.Recheck(idle.AddSeconds(9),true,true,default));
            Assert.True(entry.IsExhausted);
            Assert.False(entry.Returned);
        }
    }

    [Theory,InlineData(0),InlineData(1),InlineData(2),InlineData(3),InlineData(4)]
    public void Log_positions_only_a_verified_remote_stand_may_lift_and_pull_once(int index)
    {
        var log=Misses[index];
        foreach(var pos in log.Blockers)
        {
            var env=new Field();
            env.Enemies.Add(new(77,pos,100,true,true,false));
            var (op,b,f,entry)=BlockedStart(log,env,open:false);
            Assert.Equal(OpStatus.Running,op.Tick(f,b,Start.AddMilliseconds(210),MakeAuth()));
            if (op.Claim.Verb is GoToVerb go)
            {
                Assert.Equal(0,env.Raised);
                Assert.True(HoardAccess.Distance2(go.Dest,pos)>=121);
                f=f with {PlayerPosition=go.Dest};
                b.Obs=b.Obs with {InRange=false};
                Assert.Equal(OpStatus.Running,op.Tick(f,b,Start.AddMilliseconds(500),MakeAuth()));
            }
            var at=Start.AddSeconds(1);
            Assert.Equal(OpStatus.Running,op.Tick(f,b,at,MakeAuth()));
            Assert.Equal(1,env.Raised);
            Assert.InRange(env.Height,-3.41f,-3.19f);
            Assert.Equal(OpStatus.Running,op.Tick(f,b,at.AddMilliseconds(180),MakeAuth()));
            var shot=Assert.IsType<AttackTargetVerb>(op.Claim.Verb);
            Assert.Equal(77UL,shot.TargetId);
            Assert.True(shot.IsHoardBlocker);
            Assert.False(shot.AllowUnaggroedRaise);
            Assert.Equal(0,b.Interactions);
            Assert.Equal(OpStatus.Running,op.Tick(f with {InCombat=true},b,at.AddMilliseconds(230),MakeAuth()));
            Assert.Equal(1,env.Released);
            Assert.Equal(-7f,env.Height);
            op.OnRetired();
            Assert.Equal(1,env.Released);
        }
    }

    [Theory,InlineData(1u,16170u),InlineData(2u,23223u),InlineData(3u,38945u),InlineData(4u,47104u)]
    public void Only_the_designated_looter_in_a_hunting_leg_can_request_clearance(uint area,uint item)
    {
        var plan=TargetHoardTests.Plan(area,item,2);
        Assert.True(FloorExplorationController.OwnsHoard(plan));
        var leader=plan with {FixedParty=new(true,FixedPartyRole.Leader),MemberIndex=-1,MemberCount=2};
        Assert.True(FloorExplorationController.OwnsHoard(leader));
        var member=leader with {FixedParty=new(true,FixedPartyRole.Member),MemberIndex=0};
        Assert.False(FloorExplorationController.OwnsHoard(member));
        Assert.False(FloorExplorationController.OwnsHoard(leader with {Mode=FarmingMode.SpeedLeveling}));
        Assert.False(FloorExplorationController.OwnsHoard(plan with {Mode=FarmingMode.HoardDiscovery}));
        var regular=new FarmingPlan(FarmingMode.Hoard,SaveUse.Create,1,4,false,true,false,false,false) {DungeonId=area};
        Assert.True(FloorExplorationController.OwnsHoard(regular));
        Assert.False(FloorExplorationController.OwnsHoard(regular with {FixedParty=new(true,FixedPartyRole.Member)}));
        Assert.True(FloorExplorationController.OwnsHoard(regular with {FixedParty=new(true,FixedPartyRole.Leader)}));
    }

    [Fact]
    public void Underground_point_outranks_any_lift_no_heights_written_while_probing()
    {
        var p=Misses[0];
        var env=new Field {Ray=(v,h)=>HoardAccess.Distance2(v,p.Player)>3||h==0};
        env.Enemies.Add(new(7,p.Blockers[0],77,true,true,false));
        var pick=HoardAccess.Plan(env,p.Player,p.Chest);
        Assert.True(pick.HasValue);
        Assert.False(pick.Value.Lift);
        Assert.Equal(-7,pick.Value.Height);
        Assert.Equal(0,env.Raised);
        Assert.InRange(env.Probes,1,140);
        var current=p.Player;
        for(int i=0;i<HoardAccess.ChestSeeds;i++)
        {
            var candidate=HoardAccess.Seed(p.Chest,1.9f,i);
            Assert.True(new NavigationRange(2).CanStandAt(candidate,p.Chest));
        }
        Assert.True(HoardAccess.StandCost(current,current,p.Chest,true,[])<
            HoardAccess.StandCost(current,current,p.Chest,false,[]));
    }

    [Theory,InlineData("late"),InlineData("near-target"),InlineData("mimic"),InlineData("sight"),
        InlineData("switch"),InlineData("hp"),InlineData("disabled"),InlineData("timeout"),InlineData("unloaded")]
    public void Revocation_closes_only_the_lift_it_owned_and_never_switches_target(string change)
    {
        var f=new Field();
        var target=new HoardThreat(5,Vector3.Zero,100,true,true,false);
        f.Enemies.Add(target);
        var stand=new Vector3(12,0,0);
        var job=new HoardPull(f,Vector3.Zero,new(5,stand,-3.4f,true),Start);
        Assert.Equal(HoardStep.Wait,job.Step(stand,Start,false));
        Assert.Equal(HoardStep.Wait,job.Step(stand,Start.AddMilliseconds(190),false));
        Assert.Equal(1,f.Raised);
        int elapsed=470;
        switch(change)
        {
            case "late":f.Enemies.Add(new(7,new(19,0,0),100,false,false,false));break;
            case "near-target":f.Enemies.Add(new(9,new(-6,0,0),10,true,true,false));break;
            case "mimic":f.Enemies.Add(new(10,new(-12,0,0),10,true,false,true));break;
            case "sight":f.Ray=(_,_)=>false;break;
            case "switch":f.Enemies[0]=target with {Id=6}; break;
            case "hp":f.Enemies[0]=target with {Hp=90};break;
            case "disabled":f.Safe=false;break;
            case "timeout":elapsed=9400;break;
            case "unloaded":f.Enemies.Clear();break;
        }
        Assert.NotEqual(HoardStep.Fire,job.Step(stand,Start.AddMilliseconds(elapsed),false));
        Assert.Equal(-7,f.Height);
        Assert.Equal(1,f.Released);
        job.Dispose();
        Assert.Equal(1,f.Released);
    }

    [Fact]
    public void Same_location_requires_real_change_and_has_exactly_one_return()
    {
        var tracker=new HoardChestRetryTracker(22);
        var entry=tracker.GetOrCreate(Vector3.One);
        Assert.True(entry.Park(Start,3));
        Assert.True(tracker.ShouldSuppressSite(Vector3.One));
        Assert.True(tracker.HasBlockingPending);
        var noChange=new HoardOpportunity(Blockers:3, Isolated:true);
        var changed=new HoardOpportunity(Blockers:1, Isolated:true);
        Assert.False(entry.Recheck(Start.AddSeconds(5),true,true,noChange));
        Assert.False(entry.Recheck(Start.AddSeconds(6),true,true,changed));
        Assert.False(entry.Recheck(Start.AddSeconds(7),true,false,changed));
        Assert.False(entry.Recheck(Start.AddSeconds(8),true,true,changed));
        Assert.True(entry.Recheck(Start.AddSeconds(9),true,true,changed));
        Assert.True(entry.Returned);
        Assert.False(tracker.ShouldSuppressSite(Vector3.One));
        Assert.False(entry.Park(Start.AddSeconds(10),1));
        Assert.True(entry.IsExhausted);
        for(int i=11;i<500;i++)Assert.False(entry.Recheck(Start.AddSeconds(i),true,true,new(Clear:true)));
        Assert.True(tracker.ShouldSuppressSite(Vector3.One));
        Assert.False(tracker.HasBlockingPending);
    }

    [Fact]
    public void Unloaded_room_requires_other_completed_work_and_completion_cancels_the_return()
    {
        var tracker=new HoardChestRetryTracker(22);
        var entry=tracker.GetOrCreate(Vector3.One);
        var distant=new HoardOpportunity(Distant:true);
        entry.Park(Start,2);
        Assert.False(entry.Recheck(Start.AddSeconds(5),true,true,distant));
        Assert.False(entry.Recheck(Start.AddSeconds(6),true,true,distant));
        entry.OtherWorkCompleted();
        Assert.False(entry.Recheck(Start.AddSeconds(7),true,true,distant));
        Assert.True(entry.Recheck(Start.AddSeconds(8),true,true,distant));
        entry.MarkExternallyCompleted(1,"teammate",Start.AddSeconds(9));
        Assert.False(entry.Recheck(Start.AddSeconds(15),true,true,new(Clear:true)));
        Assert.True(tracker.ShouldSuppressSite(Vector3.One));
        Assert.False(tracker.HasBlockingPending);
        Assert.False(new HoardChestRetryTracker(23).ShouldSuppressSite(Vector3.One));
    }

    [Fact]
    public void Latest_coffer_in_range_after_a_real_change_may_open_without_any_pull()
    {
        var env=new Field();
        var log=Misses[4];
        var (op,b,frame,entry)=BlockedStart(log,env);
        var candidate=log.Chest+new Vector3(1.2f,0,0);
        b.Stand=candidate;
        Assert.Equal(OpStatus.Running,op.Tick(frame,b,Start.AddMilliseconds(200),MakeAuth()));
        Assert.Equal(0,b.Interactions);
        b.Obs=b.Obs with {SightBlocked=false,OffsetSight=CombatSight.Clear};
        op.Tick(frame with { PlayerPosition=candidate },b,Start.AddMilliseconds(600),MakeAuth());
        Assert.Equal(1,b.Interactions);
        Assert.Equal(0,env.Raised);
        Assert.False(entry.Parked);
        Assert.Equal(0,b.BlockerQueries);
        op.OnRetired();
    }

    [Fact]
    public void A_verified_same_chest_may_resume_once_after_a_real_loot_task()
    {
        var log=Misses[4];
        var knowledge=new RunKnowledge();
        var floor=knowledge.BeginFloor(32,3,22,0,0);
        floor.SealFloor(8,0);
        var entry=floor.HoardChestRetry.GetOrCreate(log.Chest);
        var driver=new ObjectiveSiteDriver();
        driver.ConfigureWork(null!,knowledge,()=>default,(_,_)=>{},_=>true);
        var attempts=(Dictionary<string,long>)typeof(ObjectiveSiteDriver).GetField("_attempts",
            BindingFlags.Instance|BindingFlags.NonPublic)!.GetValue(driver)!;
        var pos=log.Chest;
        var site=new ObjectiveSite(5,ObjectiveSiteKind.ConfirmedChest,8,pos,1,3,
            ObjectiveSiteStatus.Open,null,FloorChestKind.Banded,"chest:51",51);
        attempts[site.Key]=4;
        Assert.True(entry.Park(Start,1));
        driver.ReportWorkOutcome(new(32,site.Key,4),site,SiteWorkOutcome.Failed,FailureKind.Unreachable,null,null,null);
        Assert.Equal(1,entry.ObservationFailures);
        Assert.DoesNotContain(site.Key,attempts.Keys);
        Assert.True(ObjectiveSiteDriver.SkipForFloor(floor,site));
        // A delayed callback for the old attempt is not a completion receipt.
        driver.ReportWorkOutcome(new(32,site.Key,4),site,SiteWorkOutcome.Completed,null,null,null,null);
        Assert.False(floor.HoardAcquired);
        Assert.True(entry.Parked);
        var other=site with {Key="chest:52",ActorId=52,Chest=FloorChestKind.Bronze,Position=Vector3.Zero};
        attempts[other.Key]=5;
        driver.ReportWorkOutcome(new(32,other.Key,5),other,SiteWorkOutcome.Completed,null,null,null,null);
        Assert.False(entry.Recheck(Start.AddSeconds(6),true,true,new(Distant:true)));
        Assert.True(entry.Recheck(Start.AddSeconds(7),true,true,new(Distant:true)));
        Assert.False(ObjectiveSiteDriver.SkipForFloor(floor,site));
        Assert.True(entry.Returned);
        Assert.False(floor.HoardAcquired);
        Assert.True(floor.ObserveHoardCount(1));
        Assert.True(floor.HoardAcquired);
        Assert.False(floor.MarkHoardAbandonedUnreachable());
        Assert.True(ObjectiveSiteDriver.SkipForFloor(floor,site));
        driver.Dispose();
    }

    [Theory,InlineData("movement"),InlineData("death"),InlineData("actor"),InlineData("floor"),
        InlineData("manual"),InlineData("stale"),InlineData("hp"),InlineData("mob-nearby")]
    public void An_interrupted_live_coffer_releases_height_and_cannot_click_or_change_enemies(string reason)
    {
        var log=Misses[0];
        var env=new Field();
        env.Enemies.Add(new(1,log.Blockers[0],100,true,true,false));
        var (op,b,f,entry)=BlockedStart(log,env);
        op.Tick(f,b,Start.AddMilliseconds(200),MakeAuth());
        var point=Assert.IsType<GoToVerb>(op.Claim.Verb).Dest;
        f=f with {PlayerPosition=point};
        b.Obs=b.Obs with {InRange=false};
        op.Tick(f,b,Start.AddSeconds(1),MakeAuth());
        op.Tick(f,b,Start.AddSeconds(1.3),MakeAuth());
        Assert.True(op.HoldsHoardLift);
        switch(reason)
        {
            case "manual":op.OnSuspended();break;
            case "movement":op.OnPreempted();break;
            case "floor":op.OnPermanentRetire();break;
            case "actor":b.Obs=b.Obs with {GameObjectId=52};break;
            case "stale":b.Obs=default;break;
            case "hp":env.Enemies[0]=env.Enemies[0] with {Hp=80};break;
            case "death":f=f with {PlayerDead=true};break;
            case "mob-nearby":env.Enemies.Add(new(9,point,100,false,true,false));break;
        }
        if (reason is not ("manual" or "movement" or "floor"))
            op.Tick(f,b,Start.AddSeconds(1.5),MakeAuth());
        Assert.False(op.HoldsHoardLift);
        Assert.IsNotType<AttackTargetVerb>(op.Claim.Verb);
        Assert.Equal(0,b.Interactions);
        Assert.Equal(1,env.Released);
        op.OnRetired();
        Assert.Equal(1,env.Released);
    }

    [Fact]
    public void No_hazardous_or_second_pull_even_with_a_direct_shot()
    {
        var env=new Field {Ray=(_,_)=>true};
        var a=new HoardThreat(1,Vector3.Zero,100,true,true,false);
        env.Enemies.Add(a);
        foreach(var unsafeTarget in new[]{a with {Eligible=false},a with {Dangerous=true},
            a with {Blocks=false},a with {Hp=0},a with {Id=0}})
        {
            env.Enemies[0]=unsafeTarget;
            Assert.Null(HoardAccess.Plan(env,Vector3.One,Vector3.Zero));
        }
        env.Enemies[0]=a;
        env.Enemies.Add(new(3,new(1,0,2),100,true,true,false));
        Assert.Null(HoardAccess.Plan(env,Vector3.One,Vector3.Zero));
        env.Enemies[1]=env.Enemies[1] with {Position=new(12,0,0),Dangerous=true};
        Assert.Null(HoardAccess.Plan(env,Vector3.One,Vector3.Zero));
        env.Enemies.RemoveAt(1);
        env.Range=3;
        env.Ray=(_,h)=>h==0;
        Assert.Null(HoardAccess.Plan(env,Vector3.One,Vector3.Zero));
        env.Range=25;
        env.Height=0;
        Assert.Null(HoardAccess.Plan(env,Vector3.One,Vector3.Zero));
        Assert.Equal(0,env.Raised);
    }

    [Fact]
    public void Sloped_room_and_trap_segment_are_checked_separately_from_interaction_radius()
    {
        var r=Misses[4];
        var sight=new FloorObjectEvidence(1,55,55,1,r.Chest+Vector3.UnitX*4,true,"EventObj",0);
        var frame=new FloorObjectEvidenceSnapshot(true,1,1,Start,r.Player,1,[],[],[sight],[]);
        Assert.False(HoardAccess.TrapFree(frame,r.Chest,r.Chest+Vector3.UnitX*8));
        Assert.False(HoardAccess.TrapFree(frame,sight.Position,sight.Position));
        Assert.True(HoardAccess.TrapFree(frame,r.Chest,r.Chest-Vector3.UnitX*8));
        Assert.False(HoardAccess.TrapFree(null,r.Player,r.Chest));
    }

    [Fact]
    public void Repeated_scheduling_and_late_completion_cannot_reset_the_limits()
    {
        var t=new HoardChestRetryTracker(22);
        var e=t.GetOrCreate(Vector3.One);
        e.AddActiveTime(35,Start);
        Assert.True(e.Park(Start,1));
        Assert.False(e.Park(Start.AddSeconds(3),1));
        Assert.False(e.Recheck(Start.AddSeconds(149),false,false,default));
        Assert.True(e.Recheck(Start.AddSeconds(150),false,false,default));
        Assert.Equal(35d,e.ActiveSeconds);
        Assert.True(e.IsExhausted);
        var receipt=t.GetOrCreate(Vector3.One*10);
        Assert.True(receipt.Park(Start,1));
        Assert.True(t.MarkCompletedByHoardCount(1,2,Start.AddSeconds(1),receipt.Position));
        Assert.Null(t.ParkedChest);
        Assert.False(receipt.Recheck(Start.AddSeconds(7),true,true,new(Clear:true)));
        Assert.Equal(HoardChestLifecycleState.ExternallyCompleted,receipt.State);
    }


    // Last completed probe/coffer after the four failed attempts on each floor.
    // Distant map evidence is not proof the coffer is now safe.
    [Theory]
    [InlineData(0,37423,-373.9f,415.9f)]
    [InlineData(1,17902,361.7f,-363.7f)]
    [InlineData(2,19935,224.9f,-245.4f)]
    [InlineData(3,66972,300.3f,-297.7f)]
    [InlineData(4,119714,220.9f,-369.4f)]
    public void Five_routes_allow_one_final_inspection_after_progress_even_out_of_load_range(int index,int lastWork,float x,float z)
    {
        var r=Misses[index];
        var entry=new HoardChestRetryEntry(r.Floor,r.Chest,51);
        Assert.True(entry.Park(Start,1));
        bool remote=HoardAccess.Distance2(new(x,0,z),r.Chest)>24*24;
        Assert.True(remote);
        for(int ms=0;ms<lastWork;ms+=250)
            Assert.False(entry.Recheck(Start.AddMilliseconds(ms),false,true,new(Distant:remote)));
        entry.OtherWorkCompleted();
        var time=Start.AddMilliseconds(lastWork);
        Assert.False(entry.Recheck(time,true,true,new(Distant:remote)));
        Assert.False(entry.Recheck(time.AddMilliseconds(500),true,true,new(Distant:remote)));
        Assert.True(entry.Recheck(time.AddMilliseconds(1000),true,true,new(Distant:remote)));
        Assert.True(entry.Returned);
        Assert.False(entry.IsExhausted);
        Assert.Equal(0,entry.InteractionFailures);
        Assert.True(lastWork+1000<r.AbandonedAt);
        Assert.False(entry.Park(time.AddSeconds(2),1));
        Assert.True(entry.IsExhausted);
        Assert.False(entry.Recheck(time.AddMinutes(9),true,true,new(Clear:true)));
    }

    [Fact]
    public void Counterfactual_three_hostiles_use_an_isolated_position_or_no_lift()
    {
        var r=Misses[4];
        var env=new Field();
        for(int i=0;i<3;i++) env.Enemies.Add(new((ulong)i+1,r.Blockers[i],100,true,true,false));
        var stand=HoardAccess.Plan(env,r.Player,r.Chest);
        Assert.True(stand.HasValue);
        Assert.True(stand.Value.Lift);
        foreach (var m in env.Enemies)
            Assert.True(HoardAccess.Distance2(m.Position,stand.Value.Point) >=
                (m.Id==stand.Value.Target?121:289));
        Assert.Equal(0,env.Raised);
        Assert.InRange(env.Probes,1,400);
        env.Map=false;
        Assert.Null(HoardAccess.Plan(env,r.Player,r.Chest));
        Assert.Equal(0,env.Raised);
    }

    [Fact]
    public void During_recovery_only_the_verified_claim_passes_even_when_passage_is_open()
    {
        var r=Misses[4];var env=new Field();
        env.Enemies.Add(new(7,r.Blockers[0],14000,true,true,false));
        var gate=ChestOffsetRaiseGateResult.BlockedByHostile;
        var (op,b,f,entry)=BlockedStart(r,env,true,()=>gate);
        op.Tick(f,b,Start.AddMilliseconds(200),MakeAuth());
        var away=Assert.IsType<GoToVerb>(op.Claim.Verb).Dest;
        var travel=f with {PlayerPosition=away};
        b.Obs=b.Obs with {InRange=false};
        op.Tick(travel,b,Start.AddSeconds(1),MakeAuth());
        op.Tick(travel,b,Start.AddSeconds(1.2),MakeAuth());
        op.Tick(travel,b,Start.AddSeconds(1.4),MakeAuth());
        var shot=Assert.IsType<AttackTargetVerb>(op.Claim.Verb);
        var pulls=new FloorPullGuard();
        pulls.Observe(op,op.Objective,shot.TargetId,Start.AddSeconds(1.4));
        Assert.Equal(PullDecision.Allow,pulls.Decide(7,Start.AddSeconds(1.4)));
        Assert.NotEqual(PullDecision.Allow,pulls.Decide(8,Start.AddSeconds(1.4)));
        Assert.Equal(OpStatus.Running,op.Tick(travel with { InCombat=true },b,Start.AddSeconds(1.5),MakeAuth()));
        Assert.Equal(-7,env.Height);
        env.Enemies.Clear();
        gate=ChestOffsetRaiseGateResult.Allowed;
        b.Obs=b.Obs with {SightBlocked=false,OffsetSight=CombatSight.Clear};
        op.Tick(travel,b,Start.AddSeconds(5),MakeAuth());
        Assert.Equal(0,b.Interactions);
        Assert.IsType<ChestTargetVerb>(op.Claim.Verb);
        op.OnNavArrived();
        b.Obs=b.Obs with {InRange=true};
        op.Tick(f,b,Start.AddSeconds(7),MakeAuth());
        Assert.Equal(1,b.Interactions);
        Assert.False(entry.IsExhausted);
        Assert.Equal(1,env.Raised);
        Assert.Equal(1,env.Released);
        op.OnRetired();
    }


    [Theory,InlineData(23f),InlineData(25f),InlineData(-25f)]
    public void Mimic_protection_uses_the_full_radius_at_the_coffer_and_the_attack_stand(float x)
    {
        var t=new HoardThreat(9,Vector3.Zero,100,true,true,false);
        var m=new HoardThreat(10,new(x,35,0),100,false,false,true,true);
        Assert.True(HoardAccess.ProtectedArea([t,m],Vector3.Zero,Vector3.Zero));
        var p=new Vector3(12,0,0);
        var close=m with {Position=p+new Vector3(25,0,0)};
        Assert.False(HoardAccess.ProtectedArea([t,close],Vector3.Zero,Vector3.Zero));
        Assert.False(HoardAccess.Isolated([t,close],t,p,true));
    }

    [Theory,InlineData(false),InlineData(true)]
    public void Only_a_cast_on_the_chosen_target_can_extend_first_contact_once(bool correct)
    {
        var field=new Field{Cast=correct?5UL:13UL};
        field.Enemies.Add(new(5,Vector3.Zero,99,true,true,false));
        var p=new Vector3(12,0,0);
        using var job=new HoardPull(field,Vector3.Zero,new(5,p,-3.4f,true),Start);
        Assert.Equal(HoardStep.Wait,job.Step(p,Start,false));
        Assert.Equal(HoardStep.Wait,job.Step(p,Start.AddSeconds(.2),false));
        Assert.Equal(HoardStep.Fire,job.Step(p,Start.AddSeconds(.4),false));
        Assert.Equal(correct?HoardStep.Fire:HoardStep.Defer,job.Step(p,Start.AddSeconds(3),false));
        Assert.Equal(HoardStep.Defer,job.Step(p,Start.AddSeconds(5),false));
        Assert.Equal(1,field.Released);
        Assert.Equal(-7,field.Height);
    }

    [Fact]
    public void A_delayed_height_update_cannot_authorize_an_attack()
    {
        var field=new Field{Sync=false};
        field.Enemies.Add(new(5,Vector3.Zero,99,true,true,false));
        var p=new Vector3(12,0,0);
        using var job=new HoardPull(field,Vector3.Zero,new(5,p,-3.4f,true),Start);
        Assert.Equal(HoardStep.Wait,job.Step(p,Start,false));
        Assert.Equal(HoardStep.Wait,job.Step(p,Start.AddSeconds(.2),false));
        Assert.Equal(HoardStep.Wait,job.Step(p,Start.AddSeconds(.4),false));
        Assert.Equal(HoardStep.Defer,job.Step(p,Start.AddSeconds(.9),false));
        Assert.Equal("lift-unconfirmed",job.Reason);
        Assert.Equal(1,field.Released);
    }

    [Theory,InlineData("entity"),InlineData("object"),InlineData("kind"),InlineData("position")]
    public void The_recovery_does_not_inherit_a_different_chest(string difference)
    {
        var r=Misses[0]; var field=new Field();
        field.Enemies.Add(new(7,r.Blockers[0],10000,true,true,false));
        var (op,b,f,entry)=BlockedStart(r,field);
        var e=f.Evidence!;
        var obj=e.Chests[0];
        var changed=difference switch
        {
            "entity"=>obj with {Object=obj.Object with {EntityId=52}},
            "object"=>obj with {Object=obj.Object with {GameObjectId=obj.Object.GameObjectId+(1UL<<32)}},
            "kind"=>obj with {Kind=FloorChestKind.Gold},
            _=>obj with {Object=obj.Object with {Position=obj.Object.Position+Vector3.UnitX}}
        };
        f=f with {Evidence=e with {Chests=[changed]}};
        Assert.Equal(OpStatus.Failed,op.Tick(f,b,Start.AddSeconds(.2),MakeAuth()));
        Assert.True(entry.Parked);
        Assert.Null(op.Claim.Verb);
        Assert.Equal(0,field.Raised);
        Assert.Equal(0,b.Interactions);
        Assert.False(entry.Observe(changed,Start.AddSeconds(.3),0));
        Assert.Equal(51UL,entry.EntityId);
        Assert.Equal(r.Chest,entry.Position);
        op.OnRetired();
    }

}
