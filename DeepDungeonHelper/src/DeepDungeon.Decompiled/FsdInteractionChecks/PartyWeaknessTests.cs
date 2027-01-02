#nullable enable
using System;
using System.Collections.Generic;
using System.Numerics;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using DeepDungeon.Fsd.Dalamud.Coord;
using Xunit;

namespace FsdInteractionChecks;

[Collection("Language")]
public sealed class PartyWeaknessTests
{
    private static FarmingPlan Group(uint area,FarmingMode mode,FixedPartyRole role) =>
        new(mode,SaveUse.Create,1,1,false,true,true,true,false)
        {
            DungeonId=area,FixedParty=new(true,role),MemberCount=2,MemberIndex=role==FixedPartyRole.Leader?-1:0
        };

    private static RevivalWindow Revived(uint area=2,int floor=73)
    {
        var w=new RevivalWindow();
        Assert.True(w.Death(area,floor));
        w.ObserveParty(area,floor,43,100);
        Assert.True(w.Hold(0,42,100,false,false,false,false,true));
        Assert.False(w.Traveling);
        Assert.True(w.Hold(2000,90,100,false,false,false,false,true));
        Assert.True(w.Traveling);
        return w;
    }

    [Theory,InlineData(1u,16172u),InlineData(2u,23225u),InlineData(3u,38947u),InlineData(4u,47106u)]
    public void Each_party_and_both_roles_include_leveling_and_both_targeted_legs_only_when_enabled(uint area,uint item)
    {
        foreach(var role in new[]{FixedPartyRole.Member,FixedPartyRole.Leader})
        {
            var climb=Group(area,FarmingMode.DeepProgression,role);
            var target=TargetHoardTests.Plan(area,item,2) with
            { FixedParty=climb.FixedParty, MemberCount=2, MemberIndex=climb.MemberIndex };
            var fast=target.ForSet(1,new(false,true,true,false));
            Assert.Equal(FarmingMode.SpeedLeveling,fast.Mode);
            foreach(var plan in new[]{climb,climb with { SummitRush=true },climb with { SaveUse=SaveUse.SavedClimb },
                Group(area,FarmingMode.Hoard,role),Group(area,FarmingMode.SpeedLeveling,role),target,fast})
            {
                Assert.True(RevivalWindow.Party(plan));
                Assert.False(RevivalWindow.Party(plan with {FixedParty=FixedPartyOptions.Disabled}));
            }
            Assert.False(RevivalWindow.Party(climb with {Mode=FarmingMode.HoardDiscovery}));
            Assert.False(RevivalWindow.Party(climb with {Mode=FarmingMode.Aetherpool}));
        }
        Assert.False(RevivalWindow.Party(null));
    }

    [Theory,InlineData(1u),InlineData(2u),InlineData(3u),InlineData(4u)]
    public void Party_recovery_does_not_grant_extra_loot_or_clear_assignments(uint area)
    {
        var p=Group(area,FarmingMode.Hoard,FixedPartyRole.Member);
        var options=new RunOptions{ OpenGold=true,OpenSilver=true,OpenBronze=true };
        var collector=FloorWorkPolicyBuilder.Build(p,options);
        Assert.True(collector.HarvestChests && collector.OpenGold && collector.OpenSilver && collector.OpenBronze);
        Assert.False(collector.SearchHoard);
        Assert.True(ObjectiveSiteDriver.ClearBeforeLoot(collector,false,false,false));
        Assert.False(ObjectiveSiteDriver.ClearBeforeLoot(collector,true,false,false));
        Assert.True(TeamPolicy.OwnsRoom(0,6,collector.MemberIndex,collector.MemberCount));
        Assert.False(TeamPolicy.OwnsRoom(5,6,collector.MemberIndex,collector.MemberCount));
        var leader=FloorWorkPolicyBuilder.Build(Group(area,FarmingMode.Hoard,FixedPartyRole.Leader),options);
        Assert.True(leader.SearchHoard && leader.TreasureLeader);
        Assert.False(leader.HarvestChests || leader.OpenGold || leader.OpenBronze || leader.OpenSilver);
        Assert.False(ObjectiveSiteDriver.CanHunt(true,false,false,leader.LeaderCanClear(true,false)));
        Assert.False(ObjectiveSiteDriver.CanScoutWhileWeak(true,collector,false,false));
        Assert.False(ObjectiveSiteDriver.CanScoutWhileWeak(true,leader,false,false));
        var member=FloorWorkPolicyBuilder.Build(Group(area,FarmingMode.DeepProgression,FixedPartyRole.Member),options);
        Assert.False(member.OpenGold || member.OpenSilver || member.OpenBronze);
        Assert.True(ObjectiveSiteDriver.CanScoutWhileWeak(true,member,false,false));
        Assert.False(ObjectiveSiteDriver.CanScoutWhileWeak(true,member,true,false));
        Assert.False(ObjectiveSiteDriver.CanScoutWhileWeak(true,member,false,true));
        Assert.False(ObjectiveSiteDriver.CanScoutWhileWeak(false,member,false,false));
    }

    [Theory,InlineData(1u,171),InlineData(2u,73),InlineData(3u,84),InlineData(4u,93)]
    public void Across_multiple_floors_the_first_frame_is_protected_even_before_status_reappears(uint area,int floor)
    {
        var w=Revived(area,floor);
        for(int i=1;i<=2;i++)
        {
            var next=floor+i;
            long now=i*16000;
            w.EnterFloor(area,next,true);
            Assert.True(w.Applies(area,next));
            Assert.False(w.Applies(area,next-1));
            Assert.True(w.PauseOutput);
            Assert.False(w.Traveling);
            Assert.True(w.Hold(now,100,100,false,false,false,false,false));
            w.ObserveParty(area,next,44,80-i*16);
            Assert.True(w.Hold(now+2500,100,100,false,false,false,false,true));
            Assert.True(w.Traveling);
            Assert.True(w.PauseOutput);
            Assert.False(ObjectiveSiteDriver.CanHunt(w.InParty,false,true,true));
            Assert.True(ObjectiveSiteDriver.PassageSearchAllowedAfterHoardAbandon(true,false,true,true));
            Assert.False(ObjectiveSiteDriver.PassageSearchAllowedAfterHoardAbandon(true,false,false,true));
            Assert.False(ObjectiveSiteDriver.PassageSearchAllowedAfterHoardAbandon(true,false,true,false));
        }
        Assert.True(w.Hold(101000,95,100,false,false,false,false));
        Assert.True(w.Hold(101549,95,100,false,false,false,false));
        Assert.False(w.Hold(101550,95,100,false,false,false,false));
        Assert.False(w.Active || w.InParty || w.Traveling || w.PauseOutput);
        Assert.True(ObjectiveSiteDriver.CanHunt(w.InParty,false,true,false));
    }

    [Theory,InlineData(1u),InlineData(2u),InlineData(3u),InlineData(4u)]
    public void Solo_remains_chest_only_and_never_carries_a_party_gate(uint area)
    {
        var w=new RevivalWindow();
        Assert.True(w.Death(area,11));
        Assert.True(w.Hold(0,100,100,false,false,false,false,true));
        Assert.True(w.Hold(90000,100,100,false,false,false,false,true));
        Assert.True(w.CanLoot);
        Assert.False(w.Traveling);
        Assert.False(w.AllowPartyRoute(false,false,false,false,false,true));
        w.EnterFloor(area,12,false);
        Assert.False(w.Active);
        var group=Revived(area,11);
        group.EnterFloor(area,12,false);
        Assert.False(group.PauseOutput);
        Assert.True(ObjectiveSiteDriver.CanHunt(false,false,true,false));
    }

    [Fact]
    public void A_new_handoff_detects_real_weakness_without_a_death_event()
    {
        var w=new RevivalWindow();
        w.ObserveParty(2,74,50,70);
        Assert.False(w.Active);
        w.ObserveParty(2,74,44,31);
        Assert.True(w.PauseOutput);
        Assert.True(w.Hold(0,100,100,false,false,false,true,true));
        Assert.True(w.Hold(3199,100,100,false,false,false,true,true));
        Assert.False(w.Traveling);
        Assert.True(w.Hold(3200,100,100,false,false,false,true,true));
        Assert.True(w.Traveling);
        Assert.True(w.Hold(3300,100,100,false,false,true,true,true));
        Assert.True(w.Traveling);
        w.EnterFloor(4,75,true);
        Assert.False(w.Active);
        w.ObserveParty(3,99,43,10);
        Assert.False(w.Active);
    }

    [Fact]
    public void Active_weakness_blocks_new_pulls_but_never_an_attacker_or_escape()
    {
        var w=Revived();
        Assert.True(w.Hold(4100,100,100,true,false,false,true,true));
        Assert.True(w.Defending);
        Assert.True(w.BlockRotation(false,1));
        Assert.True(w.BlockRotation(true,0));
        Assert.False(w.BlockRotation(true,1));
        Assert.True(ObjectiveSiteDriver.CanHunt(true,true,false,false));
        Assert.False(w.Traveling);
        w.DuringEscape(true);
        Assert.False(w.PauseOutput);
        w.DuringEscape(false);
        Assert.True(w.PauseOutput);
        Assert.True(w.Hold(5000,50,100,false,false,false,true,true));
        Assert.True(w.Hold(6500,74,100,false,false,false,true,true));
        Assert.False(w.Traveling);
        Assert.True(w.Hold(7000,75,100,false,false,false,true,true));
        Assert.True(w.Traveling);
        Assert.True(w.BlockRotation(false,0));
        Assert.True(w.Death(2,73));
        Assert.True(w.WaitingForLife);
        Assert.False(w.Traveling || w.Defending);
    }

    [Fact]
    public void Real_status_and_dropouts_not_displayed_seconds_control_the_wait()
    {
        var w=Revived();
        Assert.Equal(1,RevivalWindow.DisplaySeconds(.1f));
        Assert.Equal(0,RevivalWindow.DisplaySeconds(float.NaN));
        Assert.Equal(0,RevivalWindow.DisplaySeconds(float.NegativeInfinity));
        Assert.Equal(0,RevivalWindow.DisplaySeconds(-10));
        w.ObserveParty(2,73,43,0);
        Assert.True(w.Hold(166000,100,100,false,false,false,false,true));
        Assert.True(w.Hold(166300,100,100,false,false,false,false));
        w.ObserveParty(2,73,44,90);
        Assert.True(w.Hold(166500,100,100,false,false,false,false,true));
        Assert.True(w.Traveling && w.PauseOutput);
        Assert.Equal(90,w.Seconds);
    }

    [Fact]
    public void Only_a_stable_live_floor_allows_party_work()
    {
        var w=Revived();
        Assert.True(w.AllowPartyRoute(false,false,false,false,false,true));
        Assert.False(w.AllowPartyRoute(true,false,false,false,false,true));
        Assert.False(w.AllowPartyRoute(false,true,false,false,false,true));
        Assert.False(w.AllowPartyRoute(false,false,true,false,false,true));
        Assert.False(w.AllowPartyRoute(false,false,false,true,false,true));
        Assert.False(w.AllowPartyRoute(false,false,false,false,true,true));
        Assert.False(w.AllowPartyRoute(false,false,false,false,false,false));
        Assert.True(ObjectiveSiteDriver.RiskOnApproach(Vector3.Zero,new(35,0,0),new(19,-7,2),16));
        Assert.False(ObjectiveSiteDriver.RiskOnApproach(Vector3.Zero,new(35,0,0),new(-2,0,0),16));
        Assert.True(ObjectiveSiteDriver.RiskOnApproach(Vector3.Zero,new(35,0,0),new(39,0,0),16));
        Assert.False(ObjectiveSiteDriver.RiskOnApproach(Vector3.Zero,new(35,0,0),new(20,0,26),25));
    }

    [Theory,InlineData(1u,190),InlineData(2u,90),InlineData(3u,99),InlineData(4u,99)]
    public void Boss_pull_requires_stable_clear_samples_after_any_party_weakness(uint area,int floor)
    {
        var w=Revived(area,floor-1);
        w.EnterFloor(area,floor,true);
        Assert.False(w.Active);
        var gate=new PartyBossWait();
        var weak=new PartyBossReading(true,false,true,78);
        var clean=new PartyBossReading(true,false,false,0);
        Assert.True(gate.Decide(area,floor,0,weak));
        Assert.Equal(78,gate.Seconds);
        Assert.True(gate.Decide(area,floor,10000,default));
        Assert.True(gate.Decide(area,floor,28000,default));
        Assert.True(gate.Decide(area,floor,58000,clean));
        Assert.True(gate.Decide(area,floor,58500,weak with {Seconds=20}));
        Assert.True(gate.Decide(area,floor,79000,weak with {Seconds=0}));
        Assert.True(gate.Decide(area,floor,79100,clean));
        Assert.True(gate.Decide(area,floor,79649,clean));
        Assert.False(gate.Decide(area,floor,79650,clean));
        Assert.False(gate.Holding || gate.ObservedWeak);
        gate.Reset();
        Assert.False(gate.Applies(area,floor));
    }

    [Theory,InlineData(1u,180),InlineData(2u,50),InlineData(3u,40),InlineData(4u,70)]
    public void Fight_overrides_party_wait_and_no_flapping_on_one_lost_sample(uint area,int floor)
    {
        var g=new PartyBossWait();
        var r=new PartyBossReading(true,false,true,89);
        Assert.True(g.Decide(area,floor,0,r));
        Assert.False(g.Decide(area,floor,223,r with {Fighting=true,Complete=false}));
        Assert.True(g.Fighting);
        Assert.False(g.Decide(area,floor,224,r));
        Assert.False(g.Decide(area,floor,1050,r));
        Assert.True(g.Decide(area,floor,1423,r));
        Assert.False(g.Decide(area,floor,1600,r with {Fighting=true}));
        Assert.False(g.Holding);
    }

    [Fact]
    public void Unknown_roster_never_invents_an_unbounded_weakness()
    {
        var guard=new PartyBossWait();
        Assert.True(guard.Decide(2,80,0,default));
        Assert.False(guard.Decide(2,80,4000,default));
        Assert.False(guard.ObservedWeak);
        Assert.True(guard.Decide(2,90,5000,new(true,false,true,7)));
        Assert.True(guard.Decide(2,90,9800,default));
        Assert.True(guard.Decide(3,90,10000,new(true,false,false,0)));
        Assert.False(guard.ObservedWeak);
        Assert.False(guard.Decide(3,90,10600,new(true,false,false,0)));
    }

    [Theory,InlineData(2),InlineData(3),InlineData(4)]
    public void Everyone_weakened_can_wait_past_idle_deadline_and_normal_detection_returns(int n)
    {
        var now=DateTime.UnixEpoch;
        for (int j=0;j<n;j++)
        {
            var w=Revived();
            var watch=new FloorNoProgressWatchdog();
            var idle=new FloorNoProgressConditions(true,true,true,false,true,false,false,false,false,true,9);
            Assert.Equal(FloorNoProgressAction.None,watch.Observe(idle,now.AddSeconds(-59)));
            for (int sec=0;sec<=120;++sec)
            {
                Assert.True(w.Hold(sec*1000+2500,100,100,false,false,false,false,true));
                Assert.True(w.PauseOutput && w.Traveling);
                Assert.False(ObjectiveSiteDriver.CanHunt(w.InParty,false,true,j==0));
                Assert.Equal(FloorNoProgressAction.None,watch.Observe(
                    idle with {Recovering=w.Applies(2,73)},now.AddSeconds(sec)));
                Assert.Equal(0,watch.IdleSeconds(now.AddSeconds(sec)));
            }
            Assert.True(w.Hold(123000,100,100,false,false,false,false));
            Assert.False(w.Hold(123550,100,100,false,false,false,false));
            Assert.True(ObjectiveSiteDriver.CanHunt(w.InParty,false,true,false));
            Assert.Equal(FloorNoProgressAction.None,watch.Observe(idle,now.AddSeconds(124)));
            Assert.Equal(FloorNoProgressAction.Recalculate,watch.Observe(idle,now.AddSeconds(139)));
            Assert.Equal(FloorNoProgressAction.Stop,watch.Observe(idle,now.AddSeconds(184)));
        }
    }

    [Fact]
    public void A_second_casualty_does_not_authorize_an_extra_pull_or_duplicate_device_click()
    {
        var w=Revived();
        var turn=PartyReturnPolicy.Elect([new(42,true,false),new(13,false,false)],0);
        var rescue=new PartyReturn();
        rescue.ApplyTurn(turn,42,0);
        rescue.ApplyTurn(turn,42,1200);
        Assert.True(rescue.Mine);
        Assert.True(PartyReturnPolicy.WaitForRecovery(w.InParty,false,false));
        Assert.True(PartyReturnPolicy.WaitForRecovery(w.InParty,true,true));
        Assert.False(PartyReturnPolicy.WaitForRecovery(w.InParty,true,false));
        Assert.True(PartyReturnPolicy.CanTouch(rescue.CanUse(1200),true,true,false,1,0,0,600));
        Assert.False(PartyReturnPolicy.CanTouch(rescue.CanUse(1200),true,true,false,1,0,-7,600));
        rescue.Sent(1200);
        Assert.False(rescue.CanUse(4500));
        Assert.False(rescue.AllowFeather(4500,true));
        rescue.ApplyTurn(PartyReturnPolicy.Elect([new(42,true,false),new(13,true,false)],0),42,7500);
        Assert.False(rescue.Active);
        Assert.True(w.Traveling);
    }

    [Fact]
    public void Rotation_remains_paused_during_transfer_then_restarts_when_combat_begins()
    {
        var calls=new List<bool>();
        var rotation=new FsdRotationController(_=>FsdRotationState.On,(_,enabled,_)=>{calls.Add(enabled);return true;});
        var config=new FsdRotationSettings{Provider=FsdRotationProvider.AEAssist4};
        var floor=new DeepDungeonStateSnapshot(true,true,true,2,73,DeepDungeonFloorKind.Mob,false,1);
        rotation.Update(true,FarmingMode.DeepProgression,floor,true,config);
        var w=Revived();
        for (int i=0;i<120;++i)
        {
            int next=73+i/40;
            w.EnterFloor(2,next,true);
            w.ObserveParty(2,next,43,120-i);
            w.Hold(3500+i*850,99,100,false,false,false,false,true);
            var state=new DeepDungeonStateSnapshot(true,true,true,2,(byte)next,DeepDungeonFloorKind.Mob,false,1);
            rotation.UpdateWithGaze(true,FarmingMode.DeepProgression,state,false,config,
                preparationSequence:i+1,playerAvailable:true,revivalPause:w.BlockRotation(false,0));
        }
        Assert.Equal(new[]{true,false},calls);
        var boss=new DeepDungeonStateSnapshot(true,true,true,2,80,DeepDungeonFloorKind.Boss,false,1);
        var gate=new PartyBossWait();
        for(int i=0;i<15;i++)
            rotation.UpdateWithGaze(true,FarmingMode.DeepProgression,boss,false,config,
                preparationSequence:130+i,revivalPause:gate.Decide(2,80,i*100,new(true,false,true,25)));
        Assert.Equal(new[]{true,false},calls);
        rotation.UpdateWithGaze(true,FarmingMode.DeepProgression,boss,true,config,
            preparationSequence:166,revivalPause:gate.Decide(2,80,1700,new(true,true,true,24)));
        Assert.Equal(new[]{true,false,true},calls);
    }


    [Fact]
    public void A_temporary_missing_row_does_not_interrupt_an_authorized_approach()
    {
        var guard=new PartyBossWait();
        var clear=new PartyBossReading(true,false,false,0);
        Assert.True(guard.Decide(4,90,100,clear));
        Assert.False(guard.Decide(4,90,800,clear));
        Assert.False(guard.Decide(4,90,810,default));
        Assert.False(guard.Decide(4,90,820,clear));
        Assert.True(guard.Decide(4,90,850,new(false,false,true,33)));
        Assert.True(guard.Decide(4,90,7000,default));
        Assert.True(guard.Decide(4,90,34000,clear));
        Assert.False(guard.Decide(4,90,34550,clear));
    }

    [Theory,InlineData(1u),InlineData(2u),InlineData(3u),InlineData(4u)]
    public void Driver_rejects_stale_kill_quota_but_keeps_chest_scout_and_transfer(uint area)
    {
        var knowledge=new RunKnowledge();
        knowledge.BeginFloor(1,area,22,0,0);
        using var driver=new ObjectiveSiteDriver();
        driver.ConfigureWork(null!,knowledge,()=>default,(_,_)=>{},_=>true);
        var commit=typeof(ObjectiveSiteDriver).GetMethod("CommitHead",
            System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!;
        var quota=new ObjectiveSite(1,ObjectiveSiteKind.Quota,9,Vector3.One,1,1,ObjectiveSiteStatus.Open,Key:"quota");
        commit.Invoke(driver,[quota]);
        Assert.Equal(ObjectiveSiteKind.Quota,driver.Head?.Kind);
        driver.CommitProtected=true;
        driver.SetPartyRecovery(true);
        Assert.Null(driver.Head);
        Assert.False(driver.CommitProtected);
        commit.Invoke(driver,[quota]);
        Assert.Null(driver.Head);
        foreach (var kind in new[]{ObjectiveSiteKind.ConfirmedChest,ObjectiveSiteKind.RoomProbe,
            ObjectiveSiteKind.Hoard,ObjectiveSiteKind.PassageSearch,ObjectiveSiteKind.Passage})
        {
            var work=new ObjectiveSite(2,kind,4,Vector3.Zero,1,1,ObjectiveSiteStatus.Open,Key:"work"+kind);
            commit.Invoke(driver,[work]);
            Assert.Equal(kind,driver.Head?.Kind);
        }
        driver.CommitProtected=true;
        var token=driver.HeadToken;
        driver.SetPartyRecovery(false);
        Assert.Equal(ObjectiveSiteKind.Passage,driver.Head?.Kind);
        Assert.Equal(token,driver.HeadToken);
        Assert.True(driver.CommitProtected);
        driver.ClearCommit();
        commit.Invoke(driver,[quota]);
        Assert.Equal(ObjectiveSiteKind.Quota,driver.Head?.Kind);
    }


    [Theory,InlineData(1UL),InlineData(2UL)]
    public void Weak_rescue_operator_pauses_only_the_intentional_wait_on_both_clients(ulong viewer)
    {
        var turn=PartyReturnPolicy.Elect([new(1,true,false),new(2,true,false),new(3,false,false)],7);
        var state=new PartyReturn();
        state.ApplyTurn(turn,viewer,0);
        state.ApplyTurn(turn,viewer,1500);
        var watch=new RescueWatch();
        bool Due(long now,bool charged=false) => watch.Due(now,23,1,5,2,0,0,
            state.RecoveryWait(charged,false,now));
        Assert.False(Due(1500));
        Assert.False(Due(21000));
        state.ApplyTurn(turn with {OperatorWeak=true},viewer,21500);
        Assert.Equal(viewer==turn.Operator,state.Mine);
        Assert.True(state.RecoveryWait(false,false,21500));
        Assert.False(state.RecoveryWait(true,false,21500));
        Assert.False(Due(21500));
        for(int i=0;i<120;i++) Assert.False(Due(21500+1000*i));
        state.ApplyTurn(turn,viewer,141500);
        Assert.False(Due(141500));
        Assert.False(Due(211499));
        Assert.True(Due(211500));
        Assert.False(watch.Due(211501,23,0,0,0,0,0));
    }

    [Fact]
    public void Recovery_wait_never_hides_progress_or_restarts_a_failed_rescue()
    {
        var w=new RescueWatch();
        Assert.False(w.Due(0,21,2,1,3,0,0));
        Assert.False(w.Due(40000,21,2,1,3,0,0,true));
        Assert.False(w.Due(90000,21,1,7,3,0,0,true));
        Assert.False(w.Due(120000,21,1,7,3,0,0));
        Assert.False(w.Due(209999,21,1,7,3,0,0));
        Assert.True(w.Due(210000,21,1,7,3,0,0));
        Assert.False(w.Due(210001,22,1,7,3,0,0));
        var r=new PartyReturn();
        r.ApplyTurn(new(1,0,false,false){OperatorWeak=true},1,10);
        Assert.False(r.RecoveryWait(false,true,10));
        var turn=new ReturnTurn(1,1,true,true){OperatorWeak=true};
        r.ApplyTurn(turn,1,20);
        r.ApplyTurn(turn,1,2020);
        r.Sent(2020);
        Assert.False(r.RecoveryWait(false,true,2021));
        Assert.False(r.CanUse(2021));
        Assert.True(r.RecoveryWait(false,true,10020));
        r.Reset();
        Assert.False(r.RecoveryWait(false,true,15000));
    }

}
