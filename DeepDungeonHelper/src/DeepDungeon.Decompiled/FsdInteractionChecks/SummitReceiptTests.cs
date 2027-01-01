#nullable enable
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using DeepDungeon.Fsd.Dalamud.Runtime.Helpers;
using Xunit;

namespace FsdInteractionChecks;

public sealed class SummitReceiptTests
{
    private static readonly (ulong,uint) Owner=(55,25);
    private static SummitReceipt Create(uint? initial=0,int count=2,long prior=0) =>
        new(4,100,2014754,1073770466,46187,count,initial,Owner,prior,0);

    private static bool Tick(SummitReceipt r,long time,SummitSignal signal=SummitSignal.Discovery,
        uint? bonus=0,bool proof=true,bool consumed=true,bool failed=false,long sequence=1,
        bool room=true,int? count=2) =>
        r.Observe(time,r.Dungeon,r.Floor,consumed ? r.Target : 0,Owner,sequence,failed,proof,bonus,
            signal,count,count,room);

    private static SummitReceipt Registered()
    {
        var r=Create();
        Assert.False(Tick(r,504));
        Assert.True(Tick(r,1504));
        return r;
    }

    [Fact]
    public void Pt_1700_discovery_is_not_payment_and_only_exit_delta_finishes()
    {
        // PT 17:00:08.368, fresh completion +47 ms. At +60 ms system
        // discovery, not a loot notice. Both inventory samples stayed at 2.
        var r=Registered();
        Assert.Equal(SummitSignal.Discovery,r.Evidence);
        Assert.False(Tick(r,4000));
        Assert.Equal(SummitPayment.Waiting,r.Settle(2100000,Owner,true,2,2));
        Assert.Equal(SummitPayment.Waiting,r.Settle(2101024,Owner,true,3,3));
        Assert.Equal(SummitPayment.Received,r.Settle(2101300,Owner,true,3,3));
        Assert.Equal(SummitPayment.Rejected,r.Settle(2102000,Owner,true,3,3));
    }

    [Theory]
    [InlineData(1u,200,2007544u,16168u)]
    [InlineData(1u,200,2007545u,16169u)]
    [InlineData(2u,100,2009505u,23177u)]
    [InlineData(3u,100,2013285u,38942u)]
    [InlineData(4u,100,2014754u,46187u)]
    public void Each_final_object_requires_fresh_specific_reward_and_a_separate_increment(
        uint dungeon,int floor,uint objectBase,uint item)
    {
        var r=new SummitReceipt(dungeon,floor,objectBase,42,item,2,0,Owner,0,0);
        Assert.False(Tick(r,500,SummitSignal.None,item));
        Assert.False(Tick(r,1500,SummitSignal.None,item,false));
        Assert.False(Tick(r,2000,SummitSignal.None,item));
        Assert.True(Tick(r,2500,SummitSignal.None,item));
        Assert.Equal(SummitSignal.BonusItem,r.Evidence);
        Assert.Equal(SummitPayment.Waiting,r.Settle(3000,Owner,true,3,2));
        Assert.Equal(SummitPayment.Waiting,r.Settle(4000,Owner,true,3,3));
        Assert.Equal(SummitPayment.Received,r.Settle(4250,Owner,true,3,3));
        Assert.False(AltarBagEvidence.ValidTarget(dungeon,floor,objectBase,item+1));
    }

    [Fact]
    public void Exit_and_completed_duty_without_new_item_are_not_a_discovery()
    {
        var stale=Create(46187,3);
        foreach (int t in new[]{500,1500,90000})
            Assert.False(Tick(stale,t,SummitSignal.None,46187,count:3));
        Assert.Equal(SummitPayment.Rejected,stale.Settle(92000,Owner,true,4,4));
        var wrong=Create();
        Assert.False(Tick(wrong,500,bonus:38942));
        Assert.False(Tick(wrong,2000,bonus:46187));
        var late=Create();
        Assert.False(Tick(late,89900));
        Assert.False(Tick(late,90200));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(9)]
    public void No_handoff_on_weak_or_conflicting_evidence(int variant)
    {
        var r=Create(prior:variant==9 ? 1 : 0);
        foreach (int t in new[]{500,1500,2600})
        {
            Assert.False(r.Observe(t,4,100,variant==0 ? 0 : variant==1 ? 100u : r.Target,
                variant==2 ? (88ul,25u) : Owner,variant==3 ? 0 : variant==9 ? 2 : 1,variant==4,
                variant!=5,0,variant==6 ? SummitSignal.Conflict : SummitSignal.Discovery,2,
                variant==7?null:2,variant!=8));
        }
        Assert.False(r.Registered);
    }

    [Fact]
    public void No_cleanup_on_changed_owner_ambiguous_or_stale_inventory()
    {
        var r=Registered();
        Assert.Equal(SummitPayment.Rejected,r.Settle(2000,(66,25),true,3,3));
        Assert.Equal(SummitPayment.Rejected,Registered().Settle(2000,(55,31),true,3,3));
        Assert.Equal(SummitPayment.Rejected,Registered().Settle(2000,Owner,false,3,3));
        r=Registered();
        Assert.Equal(SummitPayment.Waiting,r.Settle(2000,Owner,true,null,null));
        Assert.Equal(SummitPayment.Waiting,r.Settle(3000,Owner,true,3,3));
        Assert.Equal(SummitPayment.Waiting,r.Settle(3300,Owner,true,2,2));
        Assert.Equal(SummitPayment.Waiting,r.Settle(4000,Owner,true,4,4));
        Assert.Equal(SummitPayment.Waiting,r.Settle(4400,Owner,true,4,4));
        Assert.Equal(SummitPayment.TimedOut,r.Settle(47000,Owner,true,2,2));
        Assert.Equal(SummitPayment.Rejected,r.Settle(48000,Owner,true,3,3));
    }

    [Fact]
    public void Slots_may_outlive_stale_aggregate_but_require_stable_increase()
    {
        var r=Registered();
        Assert.Equal(SummitPayment.Waiting,r.Settle(3000,Owner,true,2,3));
        Assert.Equal(SummitPayment.Waiting,r.Settle(3350,Owner,true,2,3));
        Assert.Equal(SummitPayment.Received,r.Settle(5000,Owner,true,2,3));
    }

    [Theory]
    [InlineData(7279u,46187u,false,SummitSignal.Discovery)]
    [InlineData(7280u,46187u,true,SummitSignal.Discovery)]
    [InlineData(7280u,46187u,false,SummitSignal.None)]
    [InlineData(7279u,38942u,false,SummitSignal.Conflict)]
    [InlineData(7274u,46187u,false,SummitSignal.None)]
    [InlineData(1827u,46187u,false,SummitSignal.None)]
    public void Native_messages_match_item_parameter_and_type(uint id,uint item,bool team,SummitSignal expected)
    {
        var m=new NativeDeepDungeonLogMessage(id,item,0,1);
        Assert.Equal(expected,SummitRewardObserver.Discovery(m,46187,team,true,true));
        Assert.Equal(SummitSignal.None,SummitRewardObserver.Discovery(m,46187,team,false,false));
        Assert.Equal(SummitSignal.None,SummitRewardObserver.Discovery(m with {HasString=true},46187,team,true,true));
    }

    [Theory]
    [InlineData(1u)]
    [InlineData(2u)]
    [InlineData(3u)]
    [InlineData(4u)]
    public void Normal_repeating_climbs_do_not_stop_in_room_but_manual_holds_survive(uint area)
    {
        var p=new FarmingPlan(FarmingMode.DeepProgression,SaveUse.Create,1,1,true,true,true,true,false){DungeonId=area};
        Assert.False(SummitReceipt.StayAfterReward(p,area));
        Assert.False(SummitReceipt.StayAfterReward(p with { Infinite=false,TargetCycles=2,SummitRush=true },area));
        Assert.True(SummitReceipt.StayAfterReward(p with {HoldAfterClear=true},area));
        Assert.True(SummitReceipt.StayAfterReward(p with {StopAfterFloor=p.MaxFloor},area));
        Assert.Equal(area is 1 or 2,SummitReceipt.StayAfterReward(p with {Infinite=false},area));
        var result=new FarmingAttemptResult(p.TerminalEntryFloor,true,false,false,false);
        var saved=p with { Infinite=false,SaveUse=SaveUse.SavedClimb };
        Assert.False(FarmingSessionPolicy.Decide(saved,result).DeleteOwnedSave);
        Assert.False(FarmingSessionPolicy.Decide(p with {EmergencyTakeover=true},result).DeleteOwnedSave);
    }
    [Fact]
    public void Loading_identity_cannot_authorize_payment_and_does_not_consume_a_receipt()
    {
        var r=Registered();
        Assert.Equal(SummitPayment.Waiting,r.Settle(2300,default,true,3,3));
        Assert.Equal(SummitPayment.Waiting,r.Settle(3050,Owner,true,3,3));
        Assert.Equal(SummitPayment.Waiting,r.Settle(3300,default,true,3,3));
        Assert.Equal(SummitPayment.Waiting,r.Settle(3500,Owner,true,3,3));
        Assert.Equal(SummitPayment.Received,r.Settle(3800,Owner,true,3,3));
    }

    [Fact]
    public void Loop_toggle_applies_but_does_not_override_manual_modes()
    {
        var p=new FarmingPlan(FarmingMode.DeepProgression,SaveUse.Create,1,1,false,true,true,true,false){DungeonId=2};
        Assert.False(SummitReceipt.StayAfterReward(p,2,true));
        Assert.True(SummitReceipt.StayAfterReward(p with {Infinite=true},2,false));
        Assert.True(SummitReceipt.StayAfterReward(p with {HoldAfterClear=true},2,true));
        Assert.True(SummitReceipt.StayAfterReward(p with {SaveUse=SaveUse.SavedClimb},2,true));
    }

    [Fact]
    public void Own_linked_notice_requires_the_actual_actor_and_a_discovery()
    {
        Assert.True(SummitRewardObserver.SelfNotice("角色发现了光耀圣典！","角色"));
        Assert.True(SummitRewardObserver.SelfNotice("角色發現了天之聖遺物！","角色"));
        Assert.True(SummitRewardObserver.SelfNotice("You discover an item!","Demo Player"));
        Assert.False(SummitRewardObserver.SelfNotice("队友发现了光耀圣典！","角色"));
        Assert.False(SummitRewardObserver.SelfNotice("角色获得了光耀圣典！","角色"));
        Assert.False(SummitRewardObserver.SelfNotice("发现了光耀圣典！",""));
    }

    [Fact]
    public void Palace_200_timeout_trace_needs_more_than_consumption_and_completion()
    {
        var r=new SummitReceipt(1,200,2007544,1073787533,16168,0,0,Owner,0,0);
        Assert.False(Tick(r,501,SummitSignal.None,count:0));
        Assert.False(Tick(r,89900,SummitSignal.None,count:0));
        Assert.False(r.Registered);
        r=new(1,200,2007544,1073787533,16168,0,null,Owner,0,0);
        Assert.False(Tick(r,501,SummitSignal.LinkedItem,null,count:0));
        Assert.True(Tick(r,1600,SummitSignal.LinkedItem,null,count:0));
        Assert.Equal(SummitPayment.Waiting,r.Settle(14500,Owner,true,1,1));
        Assert.Equal(SummitPayment.Received,r.Settle(14750,Owner,true,1,1));
    }

}
