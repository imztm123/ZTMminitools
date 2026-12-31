#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;
using DeepDungeon.Fsd.Runtime;
using Xunit;

namespace FsdInteractionChecks;

public sealed class TargetHoardTests
{
    internal static FarmingPlan Plan(uint dungeon, uint item,int quantity=0,int rounds=0)
    {
        Assert.True(FarmingPlan.TryTarget(dungeon,new(item,quantity,rounds),new(true,true,true,false),out var plan));
        return plan!;
    }

    [Theory]
    [InlineData(1,16170,1,50,1)]
    [InlineData(1,16171,51,100,51)]
    [InlineData(1,16172,101,150,51)]
    [InlineData(1,16173,151,200,51)]
    [InlineData(2,23223,1,30,21)]
    [InlineData(2,23224,31,70,21)]
    [InlineData(2,23225,71,100,21)]
    [InlineData(3,38945,1,30,21)]
    [InlineData(3,38946,31,70,21)]
    [InlineData(3,38947,71,100,21)]
    [InlineData(4,47104,1,30,21)]
    [InlineData(4,47105,31,70,51)]
    [InlineData(4,47106,71,100,71)]
    public void Four_dungeons_stage_boundaries_and_each_eligible_entrance(uint area,uint item,int first,int last,int highest)
    {
        var plan=Plan(area,item,0,3);
        var band=plan.TargetBand!;
        Assert.Equal((first,last,highest),(band.First,band.Last,band.FirstEntry));
        Assert.Equal(highest,plan.StartFloor);
        Assert.False(plan.Infinite);
        Assert.False(plan.ShowsDetailedMap);
        Assert.Equal(0,band.Highest(0));
        for(int subset=0;subset<256;subset++)
        {
            var start=SpeedLevelingPolicy.GetEntryFloors(area)
                .Where(f=>f<=last && (subset & (1 << (f/10)))!=0).DefaultIfEmpty().Max();
            Assert.Equal(start,band.Highest(subset));
        }
        foreach(var start in SpeedLevelingPolicy.GetEntryFloors(area).Where(f=>f<=last))
        {
            var session=new FarmingSession(plan);
            Assert.True(session.SelectEntrance(start));
            Assert.True(session.BindCreatedSave(1));
            Assert.False(session.SelectEntrance(start));
            int cycles=0;
            for(int floor=start;floor<=last;floor+=10)
            {
                Assert.Equal(floor,session.NextFloor);
                var active=plan.ForSet(floor,new(false,true,false,true));
                bool hunting=floor>=first;
                Assert.Equal(hunting?FarmingMode.Hoard:FarmingMode.SpeedLeveling,active.Mode);
                Assert.Equal(hunting,active.BandedEnabled);
                Assert.Equal(hunting?1:5,StrategyBook.ModeKey(active.Mode,false,false));
                var work=FloorWorkPolicyBuilder.Build(active,new RunOptions
                {
                    BandedEnabled=active.BandedEnabled,OpenGold=active.OpenGold,OpenSilver=active.OpenSilver,OpenBronze=active.OpenBronze
                });
                Assert.Equal(hunting,work.SearchHoard);
                Assert.Equal(1,session.OwnedSlot);
                var clear=new FarmingAttemptResult(floor,true,false,false,false);
                var decision=FarmingSessionPolicy.Decide(session.Plan,clear);
                Assert.Empty(decision.Error);
                bool done=floor+9==last;
                Assert.Equal(done,decision.DeleteOwnedSave);
                Assert.Equal(done,decision.CountCycle);
                Assert.Equal(done?highest:floor+10,decision.NextFloor);
                if(done){ session.ConfirmOwnedSaveDeleted(); cycles++; }
                session.CompleteAttempt(clear,decision,0);
            }
            Assert.Equal(1,cycles);
            Assert.Equal(1,session.DirectedRounds);
            Assert.Equal(-1,session.OwnedSlot);
            Assert.Equal(highest,session.NextFloor);
        }
    }

    [Fact]
    public void No_consumption_or_deletion_on_unknown_failure_or_foreign_save()
    {
        foreach(var band in Enumerable.Range(1,4).SelectMany(d=>HoardBand.For((uint)d)))
        {
            var plan=Plan(band.Dungeon,band.Item);
            int end=band.Last-9;
            var good=new FarmingAttemptResult(end,true,false,false,false);
            foreach(var fact in new[]{good with {DutyCompleted=false},good with {Aborted=true},good with {DutyFailed=true},
                good with {InactivityExpelled=true},good with {EntryFloor=end+1},good with {EntryFloor=end+10}})
            {
                var d=FarmingSessionPolicy.Decide(plan,fact);
                Assert.False(d.CountCycle||d.DeleteOwnedSave||d.RecoverFailure);
                Assert.NotEmpty(d.Error);
            }
            foreach(var invalid in new[]{plan with {SaveUse=SaveUse.Prepared},plan with {SaveUse=SaveUse.SavedClimb},
                plan with { EmergencyTakeover=true },plan with {HoldAfterClear=true},plan with{StopAfterFloor=band.Last}})
                Assert.False(FarmingSessionPolicy.Decide(invalid,good).DeleteOwnedSave);
        }
    }

    [Fact]
    public void Fixed_modes_and_separate_entrance_preferences_are_unchanged()
    {
        var cfg=JsonSerializer.Deserialize<FarmingSettings>("""{"DungeonId":4,"HoardStartFloor":31,"FinishSelectedHoardCoffers":true}""")!;
        Assert.False(cfg.DirectedHoard);
        Assert.Null(cfg.Goal());
        cfg.DirectedHoard=true;
        cfg.TargetHoardStop=2;
        cfg.TargetHoardQuantity=53;
        cfg.TargetSacks[4]=47105;
        cfg.TargetSacks[2]=23225;
        var copy=JsonSerializer.Deserialize<FarmingSettings>(JsonSerializer.Serialize(cfg))!;
        Assert.Equal(new TargetHoard(47105,53,0),copy.Goal());
        copy.DungeonId=2;
        Assert.Equal(new TargetHoard(23225,53,0),copy.Goal());
        copy.Mode=FarmingMode.SpeedLeveling;
        Assert.Null(copy.Goal());
        Assert.True(copy.FinishSelectedHoardCoffers);
        Assert.Equal(31,copy.HoardStartFloor);
        Assert.False(HoardEntryPolicy.IsValidEntry(4,51));
        foreach(uint d in new uint[]{1,2,3,4})
        foreach(int entry in HoardEntryPolicy.GetEntryFloors(d))
        {
            Assert.True(FarmingPlan.TryCreate(FarmingMode.Hoard,SaveUse.Create,entry,1,false,true,true,false,false,out var plan,out _,d));
            var clear=FarmingSessionPolicy.Decide(plan!,new(entry,true,false,false,false));
            Assert.True(clear.CountCycle && clear.DeleteOwnedSave);
            Assert.Equal(entry,clear.NextFloor);
        }
    }

    [Fact]
    public void Do_not_silently_change_an_invalid_item_or_count()
    {
        foreach(var goal in new TargetHoard[]{new(0,0,0),new(47742,0,0),new(16172,0,0),new(47104,5,1),
            new(47104,-1,0),new(47104,0,100000)}) Assert.False(FarmingPlan.TryTarget(4,goal,default,out _));
        Assert.Equal(13,Enumerable.Range(1,4).Sum(i=>HoardBand.For((uint)i).Count));
    }

    [Fact]
    public void Quantity_tracks_only_verified_deltas_across_sets_pause_and_a_new_route()
    {
        var run=new FarmingSession(Plan(2,23224,5));
        Assert.True(run.Plan.Infinite);
        bool paused=false;
        run.PauseHoard=(i,_,_)=>paused=i==0;
        var cleared=new FarmingAttemptResult(21,true,false,false,false);
        run.CompleteAttempt(cleared,FarmingSessionPolicy.Decide(run.Plan,cleared),27);
        Assert.True(run.TryPauseHoard(false,false,0,1,true));
        Assert.True(paused);
        Assert.Equal(31,run.NextFloor);
        Assert.Equal(0,run.SacksReceived);
        foreach(var (floor,start,diff) in new[]{(31,157,2),(41,159,1),(51,160,3)})
        {
            var m=new TargetHoardMeter();
            Assert.True(m.Bind(23224,start));
            Assert.False(m.Bind(23225,start));
            m.Observe(diff);
            Assert.Equal(SackCheck.Pending,m.Sample(23224,null,0));
            Assert.Equal(SackCheck.Pending,m.Sample(23224,start,100));
            Assert.Equal(SackCheck.Pending,m.Sample(23224,start,3000));
            Assert.Equal(SackCheck.Pending,m.Sample(23224,start+diff,3510));
            Assert.Equal(SackCheck.Confirmed,m.Sample(23224,start+diff,4720));
            Assert.True(run.Credit(floor,m));
            Assert.True(run.Credit(floor,m));
            Assert.Equal(floor==51,run.ReachedSacks);
            if (!run.ReachedSacks)
            {
                var result=cleared with {EntryFloor=floor};
                run.CompleteAttempt(result,FarmingSessionPolicy.Decide(run.Plan,result),200);
            }
        }
        Assert.Equal(6,run.SacksReceived);
        Assert.Equal(0,run.DirectedRounds);
    }

    [Fact]
    public void Missing_unloaded_decreasing_wrong_and_unconfirmed_inventory_never_credit()
    {
        var run=new FarmingSession(Plan(4,47105,10));
        foreach(int? after in new int?[]{null,5,4,6,10})
        {
            var m=new TargetHoardMeter();
            Assert.False(m.Bind(47105,null));
            Assert.True(m.Bind(47105,5));
            m.Observe(2);
            Assert.Equal(SackCheck.Unsafe,m.Sample(47104,8,1));
            m.Sample(47105,after,100);
            Assert.NotEqual(SackCheck.Confirmed,m.Sample(47105,after,1900));
            Assert.Equal(SackCheck.Unsafe,m.Sample(47105,after,21100));
            Assert.False(run.Credit(51,m));
        }
        Assert.False(run.ReachedSacks);
        var none=new TargetHoardMeter();
        none.Bind(47105,11);
        none.Sample(47105,11,0);
        Assert.Equal(SackCheck.Confirmed,none.Sample(47105,11,5001));
        Assert.Equal(0,none.Delta);
    }
}
