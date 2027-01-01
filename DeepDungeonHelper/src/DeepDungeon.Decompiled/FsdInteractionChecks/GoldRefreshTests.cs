#nullable enable
using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Linq;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using DeepDungeon.Fsd.Runtime;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
using Xunit;

namespace FsdInteractionChecks;

[Collection("Language")]
public sealed unsafe class GoldRefreshTests
{
    private static ItemRule Gold(int dungeon=0,int slot=2) =>
        new(dungeon,StrategyBook.AllClimbs,1,dungeon is 0 or 1 ? 199 : 99,slot,2,ItemTrigger.GoldOverflow,5);

    [Fact]
    public void Fourth_item_is_an_event_not_an_inventory_poll()
    {
        Assert.Equal(21,(int)ItemTrigger.AtCapacity);
        Assert.Equal(22,(int)ItemTrigger.GoldOverflow);
        for(int dungeon=1;dungeon<=4;dungeon++)
        for(int slot=0;slot<16;slot++)
        {
            bool eligible=slot is 2 or 3 || dungeon==4 && slot==11;
            var rule=Gold(dungeon,slot);
            Assert.Equal(eligible,StrategyBook.Valid(rule));
            if(!eligible) continue;
            var b=new StrategyBook{ Smart=false,Rules=[rule] };
            foreach (int mode in new[]{4,6,8})
            foreach (int count in new[]{-1,0,1,2,3,4})
            foreach (bool open in new[]{false,true})
            {
                Assert.False(rule.Allows(count,false,false,false,0,open));
                Assert.False(rule.Allows(count,true,true,false,8,open));
                Assert.Same(StrategyBook.Blocked,b.SelectInScope(rule,false,true,false,open,default,inventory:_=>count));
                Assert.Equal(count==3,ReferenceEquals(rule,b.GoldRule((uint)dungeon,mode,1,(uint)slot,open,0,_=>count)));
                Assert.Same(StrategyBook.Blocked,b.GoldRule((uint)dungeon,mode,10,(uint)slot,open,0,_=>count));
            }
            Assert.Null(b.GoldRule((uint)dungeon,1,1,(uint)slot,false,0,_=>3));
        }
        Assert.False(StrategyBook.Valid(Gold(0,11)));
        Assert.False(StrategyBook.Valid(Gold(4,101)));
        Assert.False(StrategyBook.Valid(Gold() with {Mode=2}));
        Assert.False(StrategyBook.Valid(Gold() with {Mode=3}));
    }

    [Fact]
    public void Gold_scope_leaves_ordinary_selection_unchanged_and_respects_all_vetoes()
    {
        var gold=Gold(3) with {First=21,Last=29};
        var combat=Gold() with {Trigger=ItemTrigger.Combat,Reserve=1};
        var b=new StrategyBook { Smart=false,Rules=[combat,gold] };
        Assert.Same(combat,b.Find(3,4,21,2,out bool many));
        Assert.False(many);
        Assert.Equal(2,b.ScopedRuleCount(3,4,21));
        Assert.Same(combat,b.SelectInScope(combat,false,true,false,false,default));
        Assert.Null(b.GoldRule(3,4,31,2,true,0,_=>3));
        Assert.Same(gold,b.GoldRule(3,4,21,2,true,0,_=>3));
        var narrow=gold with {Mode=4,Priority=7,Reserve=3};
        b.Rules.Add(narrow);
        Assert.Same(StrategyBook.Blocked,b.GoldRule(3,4,21,2,false,0,_=>3));
        Assert.Same(gold,b.GoldRule(3,8,21,2,false,0,_=>3));
        foreach(var veto in new[] {combat with {Trigger=ItemTrigger.Never},combat with {Reserve=3},combat with {UseGroup=2}})
        {
            b.Rules=[veto,gold];
            Assert.Same(StrategyBook.Blocked,b.GoldRule(3,4,21,2,false,1<<2,_=>3));
        }
        var gated=gold with {Stock=new(3,1,3),UseGroup=1,Situation=RunGate.PassageClosed};
        b.Rules=[gated];
        Assert.Same(StrategyBook.Blocked,b.GoldRule(3,4,21,2,true,0,_=>3));
        Assert.Same(StrategyBook.Blocked,b.GoldRule(3,4,21,2,false,1<<1,_=>3));
        Assert.Same(StrategyBook.Blocked,b.GoldRule(3,4,21,2,false,0,i=>i==3?0:3));
        Assert.Same(gated,b.GoldRule(3,4,21,2,false,0,_=>3));
        b.Rules=[gold with {Priority=0}];
        Assert.Same(StrategyBook.Blocked,b.GoldRule(3,4,21,2,false,0,_=>3));
        b.Rules=[gold with {Threat=new(ThreatKind.Nearby,true){MinimumNearby=2}}];
        Assert.Same(StrategyBook.Blocked,b.GoldRule(3,4,21,2,false,0,_=>3));
    }

    [Theory]
    [InlineData(1,2)]
    [InlineData(1,3)]
    [InlineData(2,2)]
    [InlineData(2,3)]
    [InlineData(3,2)]
    [InlineData(3,3)]
    [InlineData(4,2)]
    [InlineData(4,3)]
    [InlineData(4,11)]
    public void Live_dispatch_ignores_buff_and_normal_floor_quota_only_for_a_valid_event(int area,int slot)
    {
        const BindingFlags hidden=BindingFlags.Instance|BindingFlags.NonPublic;
        var ctx=(RunContext)RuntimeHelpers.GetUninitializedObject(typeof(RunContext));
        ctx.FarmingPlan=new FarmingPlan(FarmingMode.DeepProgression,SaveUse.Create,1,1,false,true,true,true,false)
            {DungeonId=(uint)area};
        var duty=new DutyState();
        typeof(DutyState).GetProperty("Floor")!.SetValue(duty,(byte)1);
        typeof(DutyState).GetProperty("DungeonId")!.SetValue(duty,(uint)area);
        var cfg=new FsdSettings();
        typeof(RunContext).GetField("Configuration")!.SetValue(ctx,cfg);
        typeof(RunContext).GetField("Duty")!.SetValue(ctx,duty);
        using var ex=new FloorItemExecutor(ctx,null!,null,()=>default,(_,_)=>{},(_,_)=>{});
        InstanceContentDeepDungeon dd=default;
        dd.DeepDungeonId=(byte)area;
        dd.Floor=1;
        dd.Items[slot].Count=3;
        ItemInfoCompat.SetUsable(ref dd.Items[slot],true);
        typeof(FloorItemExecutor).GetField("_readInventory",hidden)!.SetValue(ex,new Func<int,int>(i=>i==slot?3:0));
        typeof(FloorItemExecutor).GetField("_customUsed",hidden)!.SetValue(ex,1<<slot);
        bool? Check(InstanceContentDeepDungeon* p)=>ex.GoldRefreshAllowed(p,(uint)slot,false,out _);
        var rule=Gold(area,slot) with {UseGroup=3};
        cfg.Strategies.Rules=[rule];
        foreach(bool active in new[]{true,false})
        foreach(bool smart in new[]{true,false})
        foreach(bool open in new[]{false,true})
        {
            cfg.Strategies.Smart=smart;
            ItemInfoCompat.SetActive(ref dd.Items[slot],active);
            typeof(DutyState).GetProperty("PassageOpen")!.SetValue(duty,open);
            Assert.True(Check(&dd));
            dd.Items[slot].Count=2;
            Assert.False(Check(&dd));
            dd.Items[slot].Count=3;
            dd.DeepDungeonBanId=1;
            Assert.False(Check(&dd));
            dd.DeepDungeonBanId=0;
            ItemInfoCompat.SetUsable(ref dd.Items[slot],false);
            Assert.False(Check(&dd));
            ItemInfoCompat.SetUsable(ref dd.Items[slot],true);
            dd.Floor=2;
            Assert.False(Check(&dd));
            dd.Floor=1;
        }
        typeof(FloorItemExecutor).GetField("_usedGroups",hidden)!.SetValue(ex,1<<3);
        Assert.False(Check(&dd));
        cfg.Strategies.Rules=[rule with {Trigger=ItemTrigger.AtCapacity}];
        Assert.Null(Check(&dd));
        Assert.False(ClimbCapacity.Fresh((uint)area,slot,true,false,false,false));
        Assert.False(ClimbCapacity.Fresh((uint)area,slot,false,true,false,false));
        ex.RecordChestSpend(8,(uint)slot);
        Assert.True(ex.HasSpentOnChest(8,(uint)slot));
        Assert.False(ex.HasSpentOnChest(9,(uint)slot));
    }

    [Fact]
    public void Receipt_does_not_follow_a_different_chest_or_an_unissued_attempt()
    {
        var a=new ChestInteractionAttempt(new(default,FloorChestKind.Gold)) { EntityId=8, PendingGoldOvercapSlotIndex=2 };
        Assert.False(a.OwnsGold(2,8));
        a.NativeDispatchCount=1;
        Assert.True(a.OwnsGold(2,8));
        Assert.False(a.OwnsGold(3,8));
        Assert.False(a.OwnsGold(2,9));
        a.GoldSource=8;
        a.EntityId=0;
        Assert.True(a.OwnsGold(2,8));
        a.EntityId=9;
        Assert.False(a.OwnsGold(2,9));
        Assert.False(a.OwnsGold(2,8));
        a.EntityId=8;
        a.AcceptanceRecorded=true;
        Assert.False(a.OwnsGold(2,8));
        a.AcceptanceRecorded=false;
        a.GoldCapacityDeferred=true;
        Assert.False(a.OwnsGold(2,8));
    }

    [Fact]
    public void Refresh_cannot_expand_party_permissions_or_use_protected_items()
    {
        foreach(var mode in Enum.GetValues<FarmingMode>())
        foreach(var pair in new[]{FixedPartyOptions.Disabled,new FixedPartyOptions(true,FixedPartyRole.Leader),new FixedPartyOptions(true,FixedPartyRole.Member)})
        {
            bool expected=pair.Role==FixedPartyRole.Leader &&
                mode is FarmingMode.DeepProgression or FarmingMode.Hoard or FarmingMode.SpeedLeveling;
            Assert.Equal(expected,ClimbCapacity.CanRefresh(4,98,11,mode,pair,3,true,0,2));
            Assert.False(ClimbCapacity.CanRefresh(4,99,11,mode,pair,3,true,0,2));
            Assert.False(ClimbCapacity.CanRefresh(3,97,11,mode,pair,3,true,0,2));
            Assert.False(ClimbCapacity.CanRefresh(4,91,2,mode,pair,3,true,0,3));
            Assert.False(ClimbCapacity.CanRefresh(2,98,15,mode,pair,3,true,0,0));
            Assert.False(ClimbCapacity.CanRefresh(2,98,14,mode,pair,3,true,0,0));
        }
    }

    [Fact]
    public void V9_roundtrip_preserves_all_earlier_formats_and_never_upgrades_plain_V8()
    {
        var c=new FsdSettings();c.Strategies.Smart=false;
        c.Strategies.Rules=[Gold() with {Trigger=ItemTrigger.AtCapacity}];
        var old=StrategyBook.Capture(c,"v8",null);
        Assert.Equal(8,old.Version);
        c.Strategies.Rules.Add(Gold());
        var next=StrategyBook.Capture(c,"v9","refresh",new(2,3,4));
        Assert.Equal(9,next.WithDetails("copy","edited").Version);
        Assert.True(StrategyBook.TryReadPreset(StrategyBook.Export(next),out var imported));
        Assert.Equal(next.Rules,imported!.Rules);
        Assert.False(StrategyBook.Valid(next with {Version=8}));
        Assert.True(StrategyBook.Valid(old));
        for(int n=1;n<=8;n++)Assert.True(StrategyBook.Valid(new StrategyPreset(n,"prior",75,50,false,[])));
        Assert.Equal(8,old.WithDetails("old","").Version);
    }

    [Fact]
    public void Adding_a_gold_rule_never_changes_selection_on_any_boss_or_terminal_floor()
    {
        for(uint dungeon=1;dungeon<=4;++dungeon)
        foreach(int mode in new[]{1,4,5,6,7,8,9})
        foreach(int slot in new[]{2,3,11})
        {
            if(!StrategyBook.GoldBuff((int)dungeon,slot)) continue;
            var r=Gold((int)dungeon,slot) with {Mode=0,Last=dungeon==1?200:100};
            var b=new StrategyBook { Smart=false,Rules=[r] };
            var normal=r with { Trigger=ItemTrigger.Boss,Reserve=0 };
            for(int f=1;f<=r.Last;++f)
            {
                if (DeepDungeonFloorClassifier.Classify(dungeon,f)==DeepDungeonFloorKind.Mob)continue;
                Assert.Null(b.Find(dungeon,mode,f,(uint)slot));
                Assert.Equal(0,b.ScopedRuleCount(dungeon,mode,f));
                Assert.Same(StrategyBook.Blocked,b.GoldRule(dungeon,mode,f,(uint)slot,false,0,_=>3));
                b.Rules.Add(normal);
                Assert.Same(normal,b.Find(dungeon,mode,f,(uint)slot,out bool multiple));
                Assert.False(multiple);
                Assert.Equal(1,b.ScopedRuleCount(dungeon,mode,f));
                b.Rules.Remove(normal);
            }
        }
    }

    [Fact]
    public void Each_builtin_has_only_its_intended_refresh_slots_and_keeps_the_floor_rules()
    {
        var styles=PresetCatalog.Create();
        int[][] slots=[[2,3,11],[3],[2,3,11],[2,3],[2,3]];
        for(int i=0;i<styles.Length;i++)
        {
            var p=styles[i].Template;
            var b=new StrategyBook{Smart=false,Rules=p.Rules.ToList()};
            foreach(var g in p.Rules.Where(a=>a.Trigger==ItemTrigger.GoldOverflow).GroupBy(a=>a.Mode))
            {
                Assert.Equal(slots[i],g.Select(a=>a.Slot).OrderBy(v=>v));
                foreach(var r in g)
                {
                    uint dungeon=(uint)(r.Dungeon==0?3:r.Dungeon);
                    Assert.Equal(2,r.Reserve);
                    Assert.Same(r,b.GoldRule(dungeon,r.Mode,23,(uint)r.Slot,true,0,_=>3));
                    Assert.Same(StrategyBook.Blocked,b.GoldRule(dungeon,r.Mode,23,(uint)r.Slot,false,0,_=>2));
                }
            }
        }
        var summons=new StrategyBook{Smart=false,Rules=styles[4].Template.Rules.ToList()};
        Assert.Equal(ItemTrigger.Boss,summons.Find(2,4,90,2)!.Trigger);
        Assert.Equal(ItemTrigger.Default,summons.Find(2,4,80,2)!.Trigger);
        Assert.Null(summons.Find(3,4,1,2));
    }

}
