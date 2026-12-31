#nullable enable
using System;
using System.Collections.Generic;
using System.Text.Json;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime.Helpers;
using DeepDungeon.Fsd.Runtime;
using Xunit;

namespace FsdInteractionChecks;

public sealed class DutyActivityTests
{
    [Fact]
    public void Legacy_default_and_explicit_opt_out_do_not_touch_travel_or_manual_assist()
    {
        Assert.True(new FsdSettings().PreventDutyInactivity);
        var config=JsonSerializer.Deserialize<FsdSettings>("""{"AutoTravelToEntrance":false,"ManualBossMovement":true}""")!;
        Assert.True(config.PreventDutyInactivity);
        config.PreventDutyInactivity=false;
        var copy=JsonSerializer.Deserialize<FsdSettings>(JsonSerializer.Serialize(config))!;
        Assert.False(copy.PreventDutyInactivity);
        Assert.False(copy.AutoTravelToEntrance);
        Assert.True(copy.ManualBossMovement);
    }

    [Fact]
    public void Automatic_attempts_only_no_special_case_for_team_rush_or_takeover()
    {
        foreach(var dungeon in DungeonCatalog.All)
        {
            var seen=new HashSet<FarmingMode>();
            foreach(var mode in Enum.GetValues<FarmingMode>())
            foreach(var use in Enum.GetValues<SaveUse>())
            foreach(bool rush in new[]{false,true})
            for (int start=1; start<= (dungeon.DungeonId==1?191:91);start+=10)
            {
                var t=FarmingTargetPolicy.Constrain(mode,new FarmingTargets(true,true,true,true));
                if(!FarmingPlan.TryCreateForRun(mode,use,start,1,false,t.Hoard,t.Gold,t.Silver,t.Bronze,
                    out var plan,out _,dungeon.DungeonId,rush)) continue;
                seen.Add(mode);
                Check(plan!);
                if (mode is FarmingMode.Hoard or FarmingMode.DeepProgression or FarmingMode.SpeedLeveling)
                {
                    Check(plan! with { FixedParty=new(true,FixedPartyRole.Member) });
                    Check(plan! with { FixedParty=new(true,FixedPartyRole.Leader) });
                }
                if(mode==FarmingMode.DeepProgression)
                {
                    Check(plan! with {EmergencyTakeover=true});
                    if(!rush) Check(plan! with {SaveUse=SaveUse.SavedClimb});
                }
            }
            Assert.Equal(Enum.GetValues<FarmingMode>().Length,seen.Count);
            foreach (var (zone,range) in dungeon.TerritoryFloorRanges)
            {
                var owner=new ActivityOwner(21,35,25,dungeon.DutyDungeonId,zone);
                for (int i=range.startFloor;i<=range.endFloor;i++)
                {
                    var kind=DeepDungeonFloorClassifier.Classify(dungeon.DutyDungeonId,i);
                    var state=new DeepDungeonStateSnapshot(true,true,true,dungeon.DutyDungeonId,(byte)i,kind,false,8);
                    Assert.Equal(kind is DeepDungeonFloorKind.Mob or DeepDungeonFloorKind.Boss,owner.Allows(state,zone,state.DungeonId,i));
                    Assert.False(owner.Allows(state with {IsTransitioning=true},zone,state.DungeonId,i));
                    Assert.False(owner.Allows(state with {IsInDuty=false},zone,state.DungeonId,i));
                    Assert.False(owner.Allows(state,zone,state.DungeonId,i+1));
                    Assert.False(owner.Allows(state,156,state.DungeonId,i));
                }
            }
        }

        static void Check(FarmingPlan plan)
        {
            var removed=new FarmingAttemptResult(1,true,true,true,true) { InactivityExpelled=true };
            var decision=FarmingSessionPolicy.Decide(plan,removed,0);
            Assert.False(decision.CountCycle || decision.DeleteOwnedSave || decision.RecoverFailure);
            Assert.False(FarmingSessionPolicy.ReachedStopBoundary(plan,removed));
            Assert.Equal(1,FarmingSessionPolicy.AdvanceConsecutiveFailures(1,removed));
            Assert.Contains("无操作",decision.Error);
        }
    }

    [Fact]
    public void Fresh_entry_runs_unattended_without_warning_notifications_or_manual_input()
    {
        var attempts=0;
        for(int loop=0;loop<2;loop++)
        {
            var clock=new DutyActivityClock();
            long last=-1;
            for(long now=0;now<=2_400_000;now+=250)
            {
                // Between floors. No automatic request in a transition.
                bool loading=now%180000>=177000;
                clock.Sample(now,!loading,true);
                // Simulate a caster in a long battle with short safe windows.
                bool busy=now%2500<2000;
                bool fired=clock.TryDispatch(now,()=> {
                    if (busy) return "cast";
                    attempts++;
                    Assert.False(loading);
                    return null;
                },out _);
                if(!fired) continue;
                if(last>=0) Assert.InRange(now-last,120000L,128000L);
                last=now;
                Assert.False(clock.TryDispatch(now,()=>throw new Exception(),out _));
            }
            Assert.True(last>2_200_000);
            clock.Close();
            Assert.False(clock.Due(5_000_000));
        }
        Assert.InRange(attempts,38,40);
    }

    [Fact]
    public void Scope_requires_every_gate_and_no_stale_identity_or_late_work()
    {
        var good=new ActivityScope(true,true,true,false,false,false,true);
        Assert.True(good.Allowed);
        var owner=new ActivityOwner(1,23,25,2,770);
        Assert.True(owner.Matches(1,23,25));
        Assert.False(owner.Matches(2,23,25));
        Assert.False(owner.Matches(1,99,25));
        Assert.False(owner.Matches(1,23,44));
        foreach (var scope in new[]{good with {Active=false},good with {Entered=false},good with {Enabled=false},
            good with {Leaving=true},good with {Stopped=true},good with {Reward=true},good with {Alive=false}})
        {
            var clock=new DutyActivityClock();
            clock.Sample(0,true,true);
            clock.Sample(2000,true,scope.Allowed);
            Assert.False(clock.Due(2000));
            clock.Sample(4000,true,true);
            Assert.False(clock.Due(4000));
            Assert.True(clock.Due(5500));
            clock.Close();
            clock.Sample(9000,true,true);
            Assert.False(clock.Due(100000));
        }
    }

    [Fact]
    public void Blocked_clock_never_banks_inputs_and_never_touches_unrelated_windows()
    {
        var clock=new DutyActivityClock();
        clock.Sample(0,true,true);
        Assert.False(clock.TryDispatch(2000,()=>"user-input",out var why));
        Assert.Equal("user-input",why);
        Assert.False(clock.Due(2001));
        Assert.False(clock.TryDispatch(3000,()=>throw new InvalidOperationException(),out _));
        Assert.True(clock.TryDispatch(9_000_000,()=>null,out _));
        Assert.False(clock.Due(9_000_100));
        Assert.True(DutyActivityInput.LocalWindow(10,11,13,11,13));
        Assert.False(DutyActivityInput.LocalWindow(0,11,13,11,13));
        Assert.False(DutyActivityInput.LocalWindow(10,15,13,11,13));
        Assert.False(DutyActivityInput.LocalWindow(10,11,15,11,13));
        int used=0;
        for(int k=0x87;k>=0x84;--k)
        {
            Assert.Equal(k,DutyActivityInput.ChooseKey(used));
            used=DutyActivityInput.Exclude(used,k);
        }
        Assert.Equal(0,DutyActivityInput.ChooseKey(used));
    }
}
