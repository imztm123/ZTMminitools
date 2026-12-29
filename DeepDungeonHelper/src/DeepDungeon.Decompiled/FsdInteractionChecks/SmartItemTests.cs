using System.Reflection;
using System.Runtime.CompilerServices;
using System.Numerics;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using DeepDungeon.Fsd.Runtime;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
using Xunit;

namespace FsdInteractionChecks;

public sealed unsafe class SmartItemTests
{
    private static SmartItemPolicy Plan(uint area,int floor,int nearby=0,byte status=0,byte ban=0,byte danger=0) =>
        new(area,floor,FarmingMode.DeepProgression,new(status,ban,danger),
            new RangedThreat(nearby>0,nearby>0,false,false,true){ ExtraNearby=Math.Max(0,nearby-1) },0,100,true);

    private static (RunContext,FloorItemExecutor) Create(byte area,byte floor,FarmingMode mode,
        FixedPartyOptions party=default,bool rush=false)
    {
        var ctx=(RunContext)RuntimeHelpers.GetUninitializedObject(typeof(RunContext));
        ctx.FarmingPlan=new FarmingPlan(mode,mode is FarmingMode.HoardDiscovery or FarmingMode.Aetherpool ?
            SaveUse.Prepared:SaveUse.Create,1,1,false,true,true,true,false) { DungeonId=area, FixedParty=party, SummitRush=rush };
        var duty=new DutyState();
        typeof(DutyState).GetProperty("Floor")!.SetValue(duty,floor);
        typeof(DutyState).GetProperty("DungeonId")!.SetValue(duty,(uint)area);
        typeof(DutyState).GetProperty("IsBossFloor")!.SetValue(duty,
            DeepDungeonFloorClassifier.Classify(area,floor)==DeepDungeonFloorKind.Boss);
        typeof(DutyState).GetProperty("FloorEffects",BindingFlags.Instance|BindingFlags.NonPublic)!
            .SetValue(duty,new FloorEffectIds(0,1,0));
        typeof(RunContext).GetField("Configuration")!.SetValue(ctx,new FsdSettings());
        typeof(RunContext).GetField("Duty")!.SetValue(ctx,duty);
        return (ctx,new FloorItemExecutor(ctx,null!,null,()=>default,(_,_)=>{},(_,_)=>{}));
    }

    public static IEnumerable<object[]> Modes()
    {
        for (int d=1;d<=4;d++)
        for (int m=1;m<=9;m++) yield return new object[] { d,m };
    }

    [Theory,MemberData(nameof(Modes))]
    public void Sealed_floor_checks_native_usable_stock_mode_passage_and_role(int d,int key)
    {
        var mode=key switch {6 or 8=>FarmingMode.DeepProgression,7=>FarmingMode.Hoard,
            9=>FarmingMode.SpeedLeveling,_=>(FarmingMode)(key-1)};
        var team=new FixedPartyOptions(key>=7,FixedPartyRole.Leader);
        var floor=(byte)(key is 1 or 7 or 5 or 9 ? (d==4 ? 71 : 1) : 91);
        var (ctx,executor)=Create((byte)d,floor,mode,team,key==6);
        using var ex=executor;
        Assert.Equal(key,StrategyBook.ModeKey(mode,key>=7,key==6));
        InstanceContentDeepDungeon dd=default;
        dd.Floor=floor;dd.DeepDungeonId=(byte)d;dd.DeepDungeonBanId=1;
        bool Gate(InstanceContentDeepDungeon* state,uint slot,FixedPartyOptions role) =>
            ex.CanDispatchPomander(slot,state,mode,FloorItemUsePurpose.Automatic,false,role,0,()=>0);
        dd.Items[10].Count=1;dd.Items[2].Count=1;
        ItemInfoCompat.SetUsable(ref dd.Items[2],true);
        Assert.False(Gate(&dd,10,team));
        ItemInfoCompat.SetUsable(ref dd.Items[10],true);
        Assert.True(Gate(&dd,10,team));
        Assert.False(Gate(&dd,2,team));
        Assert.False(Gate(&dd,10,new(true,FixedPartyRole.Member)));
        Assert.Equal(mode!=FarmingMode.Aetherpool,ex.CanCleanse(&dd));
        dd.Items[10].Count=0;
        Assert.False(Gate(&dd,10,team));
        dd.Items[10].Count=1;
        dd.PassageProgress=11;
        Assert.False(Gate(&dd,10,team));
        Assert.False(Gate(&dd,1,team));
        Assert.False(Gate(&dd,0,team));
        dd.PassageProgress=0;
        ctx.Configuration.Strategies.Smart=false;
        ctx.Configuration.Strategies.Rules=[new(d,key,1,100,10,1,ItemTrigger.ItemPenalty,9)];
        Assert.False(Gate(&dd,10,team));
        dd.Items[10].Count=2;
        Assert.True(Gate(&dd,10,team));
        ctx.Configuration.Strategies.Rules=[new(d,key,1,100,10,0,ItemTrigger.Never,0)];
        Assert.False(Gate(&dd,10,team));
    }

    [Theory]
    [InlineData(1,150,3,1)]
    [InlineData(1,151,2,1)]
    [InlineData(1,175,1,1)]
    [InlineData(1,180,0,0)]
    [InlineData(1,181,1,1)]
    [InlineData(1,190,0,0)]
    [InlineData(1,191,0,1)]
    [InlineData(1,196,0,0)]
    [InlineData(2,71,2,1)]
    [InlineData(2,90,1,0)]
    [InlineData(2,91,0,0)]
    [InlineData(3,80,3,1)]
    [InlineData(3,81,1,1)]
    [InlineData(3,91,0,1)]
    [InlineData(3,99,0,0)]
    [InlineData(4,90,1,1)]
    [InlineData(4,99,0,0)]
    public void Reserves_follow_the_current_floor_not_entry_floor(int d,int floor,int raising,int attack)
    {
        var p=Plan((uint)d,floor) with {SecondsLeft=25};
        Assert.Equal(raising,p.Reserve(14));
        Assert.Equal(attack,p.Reserve(2));
        Assert.Equal(attack,p.Reserve(3));
        if(d==4) Assert.Equal(attack,p.Reserve(11));
    }

    [Theory]
    [InlineData(1,199,false)]
    [InlineData(2,99,false)]
    [InlineData(3,98,false)]
    [InlineData(4,98,false)]
    [InlineData(2,98,true)]
    [InlineData(4,97,true)]
    public void Next_floor_pomanders_require_an_actual_playable_mob_floor(int d,int f,bool allowed)
    {
        InstanceContentDeepDungeon dd=default;
        dd.DeepDungeonId=(byte)d;dd.Floor=(byte)f;
        foreach(var slot in new uint[]{4,5,6})
        {
            Assert.Equal(allowed,FloorItemExecutor.CanUsePomanderOnFloor(slot,&dd,FarmingMode.Hoard));
            Assert.False(FloorItemExecutor.CanUsePomanderOnFloor(slot,&dd,FarmingMode.Aetherpool));
        }
    }

    [Fact]
    public void Orthos_preserves_the_best_remaining_summon_for_all_three_slot_arrangements()
    {
        foreach (int floor in new[]{1,50,80,89,90,91,98,99})
        {
            var p=Plan(3,floor);
            for (int pattern=0;pattern<64;pattern++)
            {
                int[] stock=new int[4];
                for (int j=0;j<3;j++) stock[(pattern>>(2*j))&3]++;
                int total=3-stock[0];
                bool any=false;
                for (byte id=1;id<=3;id++)
                {
                    int keep=p.StoneKeep(id,stock[id],total,stock[3]);
                    bool reserved=floor<99 && stock[id]==1 &&
                        (id==3 || id==1 && stock[3]==0);
                    int minimum=floor<=90 ? 2 : floor<99 ? 1 : 0;
                    Assert.Equal(total>minimum && !reserved && stock[id]>0,stock[id]>keep);
                    any|=stock[id]>keep;
                }
                Assert.Equal(total>(floor<=90 ? 2 : floor<99 ? 1 : 0),any);
            }
        }
    }

    [Fact]
    public void Early_Orthos_combat_and_an_expiring_clock_do_not_spend_the_final_group_supply()
    {
        foreach (int f in new[]{1,41,79,81,89,90,99})
            Assert.False((Plan(3,f) with { SecondsLeft=3 }).CanSummonOnMobFloor(true));
        foreach (int f in new[]{91,95,98})
        {
            Assert.False(Plan(3,f).CanSummonOnMobFloor(false));
            Assert.True(Plan(3,f).CanSummonOnMobFloor(true));
            Assert.False(Plan(3,f,ban:6).CanSummonOnMobFloor(true));
        }
        Assert.Equal(3,Plan(3,89,2,ban:6).SerenityReserve(3,1));
        Assert.Equal(3,Plan(3,91,2,ban:6).SerenityReserve(1,0));
        Assert.Equal(0,Plan(3,91,2,ban:6).SerenityReserve(2,1));
    }

    [Theory]
    [InlineData(false,false)]
    [InlineData(false,true)]
    [InlineData(true,false)]
    public void Smart_summons_respect_the_live_shared_bar_on_boss_and_regular_floors(bool party,bool rush)
    {
        var group=party ? new FixedPartyOptions(true,FixedPartyRole.Leader) : FixedPartyOptions.Disabled;
        InstanceContentDeepDungeon dd=default;
        dd.DeepDungeonId=3;
        foreach(byte f in new byte[]{10,80,90,91,98,99})
        {
            var (_,exec)=Create(3,f,FarmingMode.DeepProgression,group,rush);
            using var ex=exec;
            dd.Floor=f;
            dd.Magicite[0]=3;dd.Magicite[1]=2;dd.Magicite[2]=0;
            Assert.Equal(f==99?3:f<91?0:2,(int)ex.SmartCompanion(&dd,f<=90||f==99));
            dd.Magicite[2]=1;
            Assert.Equal(f==99?3:2,(int)ex.SmartCompanion(&dd,f<=90||f==99));
            dd.Magicite[0]=1;dd.Magicite[1]=0;dd.Magicite[2]=0;
            Assert.Equal(f==99?1:0,(int)ex.SmartCompanion(&dd,f<=90||f==99));
            dd.Magicite[0]=2;
            Assert.Equal(f==99?2:0,(int)ex.SmartCompanion(&dd,f<=90||f==99));
        }
    }

    [Fact]
    public void Palace_holds_two_sets_until_the_first_late_boss_unless_under_pressure()
    {
        foreach (int slot in new[]{2,3})
        {
            Assert.Equal(2,Plan(1,179).Reserve(slot));
            Assert.Equal(1,(Plan(1,179) with { SecondsLeft=5 }).Reserve(slot));
            Assert.Equal(0,Plan(1,180).Reserve(slot));
            Assert.Equal(1,Plan(1,189).Reserve(slot));
            Assert.Equal(0,Plan(1,190).Reserve(slot));
            Assert.Equal(0,Plan(1,196).Reserve(slot));
        }
    }

    [Fact]
    public void Heaven_preserves_a_clear_for_the_late_floors_without_blocking_emergencies()
    {
        Assert.False(Plan(2,31).Petrify(3));
        Assert.Equal(1,Plan(2,75).Reserve(15));
        Assert.True(Plan(2,81).ClearHoH(2,3));
        Assert.False(Plan(2,81).ClearHoH(1,3));
        var rescue=Plan(2,81,1) with { HpPercent=30,RecoveryReady=false };
        Assert.True(rescue.ClearHoH(1,3));
        Assert.Equal(0,rescue.Reserve(15));
        Assert.Equal(3,Plan(2,94,ban:5).SerenityReserve(1,1));
        Assert.Equal(0,Plan(2,94,ban:5).SerenityReserve(2,2));
        Assert.Equal(0,Plan(2,96).Reserve(15));
        Assert.True(Plan(2,99).ClearHoH(1,0));
    }

    [Fact]
    public void Traverse_keeps_a_jump_until_a_real_emergency_and_uses_the_last_safe_opportunity()
    {
        var risk=Plan(4,88,2,danger:1);
        Assert.Equal(1,risk.JumpReserve(1));
        Assert.Equal(0,risk.JumpReserve(0));
        Assert.Equal(0,Plan(4,88,3,danger:1).JumpReserve(1));
        Assert.Equal(1,Plan(4,88).StoneReserve(1,0));
        Assert.Equal(0,Plan(4,91).StoneReserve(1,0));
        Assert.False(Plan(4,95,3,ban:7).JumpAfterCleanse);
        Assert.True(Plan(4,98,2,ban:7).JumpAfterCleanse);
        Assert.True(Plan(4,98).Jump);
        Assert.False(Plan(4,99).Jump);
        Assert.Equal(1,Plan(4,98).StoneReserve(3,0));
    }

    [Theory]
    [InlineData(FarmingMode.Hoard)]
    [InlineData(FarmingMode.HoardDiscovery)]
    [InlineData(FarmingMode.SpeedLeveling)]
    [InlineData(FarmingMode.Aetherpool)]
    public void Climb_stock_limits_do_not_apply_to_other_modes(FarmingMode mode)
    {
        var p=Plan(3,88) with { Mode=mode };
        Assert.Equal(0,p.CompanionReserve);
        Assert.Equal(0,p.StoneKeep(3,1,1,1));
        Assert.Equal(0,(p with {Dungeon=1}).Reserve(2));
        Assert.Equal(0,(p with {Dungeon=2}).Reserve(15));
        Assert.Equal(0,(p with {Dungeon=4}).JumpReserve(1));
        Assert.False((p with {Dungeon=4,Floor=98}).Jump);
    }

    [Fact]
    public void Sealed_item_decision_is_sensitive_to_offset_and_real_threat()
    {
        var p=Plan(3,96,status:4,ban:1);
        Assert.Equal(3,p.SerenityReserve(0,0));
        Assert.Equal(0,(p with {Threat=p.Threat with {Pull=true}}).SerenityReserve(0,0));
        Assert.Equal(0,(p with {Threat=p.Threat with {Underground=false}}).SerenityReserve(0,0));
        Assert.Equal(0,(p with {PartyThreat=true}).SerenityReserve(0,0));
        Assert.Equal(3,Plan(3,96,2,4,2).SerenityReserve(0,0));
        Assert.Equal(3,Plan(4,93,2,4,7).SerenityReserve(2,0));
        Assert.Equal(0,Plan(4,93,2,4,7).SerenityReserve(2,1));
        Assert.Equal(3,Plan(3,96,2,4,6).SerenityReserve(1,0));
        Assert.Equal(0,Plan(3,96,2,4,6).SerenityReserve(2,1));
        Assert.Equal(3,Plan(2,96,0,4,5).SerenityReserve(0,0));
        Assert.Equal(0,Plan(2,96,0,4,5).SerenityReserve(1,0));
    }

    [Fact]
    public void Pt_jump_requires_both_danger_and_crowd_unless_late_and_out_of_time()
    {
        Assert.False(Plan(4,86,1,ban:1).Jump);
        Assert.True(Plan(4,86,2,ban:1).Jump);
        Assert.False(Plan(4,86,2).Jump);
        Assert.False(Plan(4,95,3,ban:7,danger:1).Jump);
        Assert.True((Plan(4,98) with { SecondsLeft=200 }).Jump);
        Assert.Equal(1,Plan(4,98).StoneReserve(3,0));
        Assert.Equal(0,Plan(4,99).StoneReserve(3,0));
        Assert.False((Plan(4,95,5,ban:1) with { Mode=FarmingMode.Hoard }).Jump);
    }

    [Fact]
    public void HoH_uses_non_elder_first_and_does_not_spend_its_last_elder_early()
    {
        Assert.Equal(1,SmartItemPolicy.Magicite([4,1,3],true,false,_=>false));
        Assert.Equal(4,SmartItemPolicy.Magicite([1,4,3],false,true,_=>false));
        Assert.Equal(0,SmartItemPolicy.Magicite([4],true,false,_=>false));
        Assert.Equal(4,SmartItemPolicy.Magicite([4,4],true,false,_=>false));
        Assert.Equal(0,SmartItemPolicy.Magicite([1,4],true,false,id=>id==1));
        Assert.False(Plan(2,93).ClearHoH(1,0));
        Assert.True(Plan(2,93).ClearHoH(2,0));
        Assert.True(Plan(2,93,1,ban:1).ClearHoH(1,0));
        Assert.True(Plan(2,96).ClearHoH(1,0));
        Assert.False(Plan(2,96,2,ban:5).ClearHoH(3,3));
        Assert.False(HohMagicitePolicy.ShouldUse(91,false,false,FarmingMode.HoardDiscovery));
    }

    [Fact]
    public void Low_hp_without_potions_and_time_pressure_have_separate_limits()
    {
        var low=Plan(3,95,1) with {HpPercent=40, RecoveryReady=false};
        Assert.True(low.Urgent);
        Assert.False((low with { RecoveryReady=true }).Urgent);
        Assert.Equal(0,low.Reserve(12));
        Assert.Equal(1,(low with { RecoveryReady=true }).Reserve(12));
        Assert.Equal(1,low.StoneReserve(3,0));
        Assert.Equal(1,low.StoneReserve(1,0));
        Assert.Equal(0,low.StoneReserve(1,1));
        Assert.Equal(0,Plan(3,99).StoneReserve(3,1));
        Assert.False(Plan(3,91).TimeTight);
        Assert.Equal(8*150+240+45,Plan(3,91).BudgetSeconds);
        Assert.Equal(150+45,Plan(1,199).BudgetSeconds);
        Assert.Equal(150+240,Plan(2,89).BudgetSeconds);
        Assert.True((Plan(2,94) with {SecondsLeft=300}).ClearHoH(1,0));
    }

    [Fact]
    public void Discovery_timeout_and_overcap_attempts_are_bounded()
    {
        var (_,executor)=Create(3,95,FarmingMode.HoardDiscovery);
        using var ex=executor;
        Assert.True(ex.WaitForDiscoveryCleanse(true,20));
        Assert.False(ex.WaitForDiscoveryCleanse(true,12020));
        Assert.False(ex.WaitForDiscoveryCleanse(false,12100));
        Assert.True(SmartItemPolicy.OvercapCanYield(false,true,3,false));
        Assert.False(SmartItemPolicy.OvercapCanYield(true,true,3,true));
        Assert.False(SmartItemPolicy.OvercapCanYield(false,false,0,false));
        ex.RecordChestSpend(10,2);
        ex.RecordChestSpend(10,2);
        Assert.False(ex.MayRetryChest(10,2));
        Assert.True(ex.MayRetryChest(11,2));
        Assert.True(ex.MayRetryChest(10,3));
        foreach(uint d in new uint[]{1,2,3,4})
            Assert.False(EurekaOrthosPolicy.AllowsAutomaticStone(d,1,EurekaOrthosStonePurpose.ConfiguredDemiclone,FarmingMode.HoardDiscovery));
    }

    [Fact]
    public void Known_hoard_evidence_blocks_a_second_intuition()
    {
        var floor=new FloorKnowledge(1,4,71,1,0);
        Assert.False(FloorItemExecutor.HoardAlreadyKnown(floor));
        floor.ObserveIntuitionResult(false);
        Assert.True(FloorItemExecutor.HoardAlreadyKnown(floor));
        var other=new FloorKnowledge(2,4,72,1,0);
        other.ObservedBandedPositions.Add(Vector3.One);
        Assert.True(FloorItemExecutor.HoardAlreadyKnown(other));
    }

    [Fact]
    public void Positive_hoard_chat_still_permits_sight_until_the_exact_location_is_known()
    {
        var floor=new FloorKnowledge(1,4,71,1,0);
        floor.ObserveIntuitionResult(true);
        Assert.True(FloorItemExecutor.HoardAlreadyKnown(floor));
        Assert.False(FloorItemExecutor.HoardAlreadyKnown(floor,sight:true));
        floor.ObservedBandedPositions.Add(Vector3.One);
        Assert.True(FloorItemExecutor.HoardAlreadyKnown(floor,sight:true));
    }

    [Fact]
    public void HoH_clear_and_petrify_share_one_confirmation_not_just_a_request()
    {
        var (_,exec)=Create(2,97,FarmingMode.DeepProgression);
        using var ex=exec;
        var pending=ex.Session.Begin(new(FloorItemUseKind.Stone,1),FloorItemUsePurpose.FloorClear,2,DateTime.UtcNow,
            "clear",false,0,0,0);
        Assert.False(ex.ClearedHoH);
        ex.ConfirmPending(pending,1);
        Assert.True(ex.ClearedHoH);
        var (_,other)=Create(2,98,FarmingMode.DeepProgression);
        using var next=other;
        Assert.False(next.ClearedHoH);
        var stone=next.Session.Begin(new(FloorItemUseKind.Pomander,15),FloorItemUsePurpose.Automatic,2,DateTime.UtcNow,
            "petrify",false,0,0,0);
        next.ConfirmPending(stone,2);
        Assert.True(next.ClearedHoH);
    }

    [Fact]
    public void Revival_reopens_only_raising_never_an_active_buff_or_a_used_group()
    {
        var (ctx,executor)=Create(3,99,FarmingMode.DeepProgression);
        using var ex=executor;
        ctx.Configuration.Strategies.Smart=false;
        ctx.Configuration.Strategies.Rules=[new(3,4,99,99,14,0,ItemTrigger.Boss,9)];
        var flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var used=typeof(FloorItemExecutor).GetField("_customUsed",flags)!;
        var groups=typeof(FloorItemExecutor).GetField("_usedGroups",flags)!;
        used.SetValue(ex,(1<<14)|(1<<3));groups.SetValue(ex,8);
        InstanceContentDeepDungeon dd=default;dd.DeepDungeonId=3;dd.Floor=99;
        ex.ObserveRevival(false);ex.SampleItems(&dd);
        Assert.Equal((1<<14)|(1<<3),used.GetValue(ex));
        ex.ObserveRevival(true);
        ItemInfoCompat.SetActive(ref dd.Items[14],true);
        ex.SampleItems(&dd);
        Assert.Equal((1<<14)|(1<<3),used.GetValue(ex));
        ItemInfoCompat.SetActive(ref dd.Items[14],false);
        ex.SampleItems(&dd);
        Assert.Equal(1<<3,used.GetValue(ex));
        Assert.Equal(8,groups.GetValue(ex));
        Assert.Equal(ItemReason.ReArm,ctx.RecentItemDecisions[0].Reason);
    }

    [Theory]
    [InlineData(-1,false,FloorItemUseConfirmationDecisionKind.PendingConfirmation)]
    [InlineData(-1,true,FloorItemUseConfirmationDecisionKind.Confirmed)]
    [InlineData(0,false,FloorItemUseConfirmationDecisionKind.Confirmed)]
    public void Unknown_stock_is_not_a_confirmation(int count,bool receipt,FloorItemUseConfirmationDecisionKind expected) =>
        Assert.Equal(expected,FloorItemUseConfirmationPolicy.Decide(new(1,count,receipt,50,1)));
}
