#nullable enable
using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using DeepDungeon.Fsd.Runtime;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
using Xunit;

namespace FsdInteractionChecks;

public sealed unsafe class CapacityStrategyTests
{
    private static ItemRule Full(int area, int slot, int reserve = 2) =>
        new(area, StrategyBook.AllClimbs, 1, area == 1 ? 199 : 99, slot, reserve, ItemTrigger.AtCapacity, 5);

    [Fact]
    public void Climb_scope_roundtrips_and_never_leaks_into_leveling_or_hoard()
    {
        var rule = Full(2, 15);
        var preset = new StrategyPreset(8,"surplus",75,50,false,[rule]);
        Assert.True(StrategyBook.Valid(preset));
        Assert.False(StrategyBook.Valid(preset with { Version=7 }));
        var cfg = new FsdSettings();
        Assert.True(cfg.Strategies.Import(StrategyBook.Export(preset)));
        Assert.True(cfg.Strategies.Smart);
        Assert.True(StrategyBook.Apply(cfg, Assert.Single(cfg.Strategies.Saved)));
        var book = cfg.Strategies;
        for (int m = 1; m <= 9; ++m)
        {
            Assert.Equal(m is 4 or 6 or 8, book.Find(2,m,31,15) == rule);
            Assert.Null(book.Find(3,m,31,15));
        }
        Assert.Equal(8, StrategyBook.ModeKey(FarmingMode.DeepProgression,true,true));
        var exact = rule with { Mode=6, Reserve=3, Trigger=ItemTrigger.Never, Priority=0 };
        book.Rules.Add(exact);
        book.Rules.Add(rule with { Mode=0, First=31, Last=31 });
        Assert.Same(exact, book.Find(2,6,31,15));
        Assert.Equal(rule, book.Find(2,8,31,15));
    }

    [Theory]
    [InlineData(1,2)]
    [InlineData(1,14)]
    [InlineData(2,11)]
    [InlineData(2,15)]
    [InlineData(3,11)]
    [InlineData(4,11)]
    public void Full_is_a_single_spare_on_closed_normal_floors(int area, int slot)
    {
        var r = Full(area,slot);
        Assert.True(StrategyBook.Valid(r));
        Assert.False(r.MeetsInventory(null));
        for (int stock = -1; stock <= 4; ++stock)
        {
            Assert.Equal(stock == 3,r.MeetsInventory(i => i == slot ? stock : 3));
            Assert.Equal(stock == 3,r.Allows(stock,false,false,false,0));
            Assert.False(r.Allows(stock,true,true,false,4));
            Assert.False(r.Allows(stock,false,false,false,0,true));
            Assert.False((r with { Reserve=3 }).AllowsStock(stock));
            Assert.False((r with { Priority=0 }).AllowsStock(stock));
        }
        Assert.True(ClimbCapacity.Eligible((uint)area,1,false,3));
        Assert.False(ClimbCapacity.Eligible((uint)area,10,false,3));
        Assert.False(ClimbCapacity.Eligible((uint)area,area==1?200:100,false,3));
        Assert.False(ClimbCapacity.Eligible((uint)area,1,true,3));
        Assert.False(ClimbCapacity.Eligible((uint)area,1,false,2));
    }

    [Fact]
    public void HoH_no_enmity_has_an_opportunity_but_a_pack_keeps_the_emergency_rule()
    {
        var full = Full(2,15) with { UseGroup=1 };
        var pack = full with { Trigger=ItemTrigger.Emergency, Priority=7, Reserve=1 };
        var b = new StrategyBook { Smart=false, Rules=[pack, full] };
        ItemRule Pick(int count,int aggro,bool open=false) =>
            b.SelectInScope(full,false,aggro>0,false,open,default,aggro,inventory:i=>i==15 ? count : -1);
        Assert.False(pack.Allows(3,false,false,false,0));
        Assert.Same(full, Pick(3,0));
        Assert.Same(StrategyBook.Blocked, Pick(2,0));
        Assert.Same(StrategyBook.Blocked, Pick(3,0,true));
        Assert.Same(pack, Pick(2,3));
        Assert.False(Pick(1,3).AllowsStock(1));
        Assert.True(Pick(3,0).GroupUsed(1<<1));
        Assert.False(ClimbCapacity.Fresh(2,15,false,false,true,false));
        Assert.False(ClimbCapacity.Fresh(2,103,false,false,true,false));
        Assert.False(ClimbCapacity.Fresh(4,102,false,false,false,true));
    }

    [Fact]
    public void Full_does_not_force_transformations_cleanses_or_empty_storms()
    {
        foreach(var (area,slot) in new[]{ (1,11), (1,15), (2,12), (2,10), (3,15), (4,12), (0,103) })
            Assert.False(StrategyBook.Valid(Full(area,slot)));
        var storms=Full(3,12);
        Assert.False(StrategyBook.Valid(storms));
        Assert.False(StrategyBook.Valid(storms with { Storms=new(0,30) }));
        storms=storms with { Storms=new(1,30) };
        Assert.True(StrategyBook.Valid(storms));
        Assert.False(storms.Allows(3,false,false,false,0));
        Assert.True(storms.Allows(3,false,true,false,1));
        Assert.False(storms.Allows(2,false,true,false,1));
    }

    [Theory]
    [InlineData(2,104)]
    [InlineData(3,103)]
    [InlineData(4,103)]
    public void Shared_capacity_is_independent_of_the_protected_item_count(int area,int slot)
    {
        var r = Full(area,slot,1);
        Assert.True(StrategyBook.Valid(r));
        for (int total=0; total<=3; ++total)
        for (int own=0; own<=total; ++own)
        {
            Assert.Equal(total==3 && own>1,
                r.MeetsInventory(i => i == 100 ? total : own) && r.AllowsStock(own));
        }
        var linked = Full(3,101,1) with { WhenOwned = new(103,0) };
        Assert.False(linked.AllowsStock(1,0));
        Assert.True(linked.AllowsStock(1,1));
        Assert.False((r with { Stock=new(2,1,2) }).MeetsInventory(i => i == 100 ? 3 : 0));
    }

    [Theory]
    [InlineData(2,15)]
    [InlineData(2,11)]
    [InlineData(3,11)]
    [InlineData(4,11)]
    public void Live_gold_dispatch_revalidates_stock_scope_floor_and_confirmation(int area,int slot)
    {
        const BindingFlags hidden=BindingFlags.Instance|BindingFlags.NonPublic;
        var ctx=(RunContext)RuntimeHelpers.GetUninitializedObject(typeof(RunContext));
        ctx.FarmingPlan=new FarmingPlan(FarmingMode.DeepProgression,SaveUse.Create,1,1,false,true,true,true,false)
            { DungeonId=(uint)area };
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
        bool Check(InstanceContentDeepDungeon* p) => ex.FullGoldAllowed(p,(uint)slot) &&
            ex.CanDispatchPomander((uint)slot,p,FarmingMode.DeepProgression,FloorItemUsePurpose.GoldChestOvercap,
                false,FixedPartyOptions.Disabled,0,()=>0);
        Assert.True(Check(&dd));
        cfg.Strategies.Smart=false;
        Assert.False(Check(&dd));
        cfg.Strategies.Rules.Add(Full(area,slot) with { UseGroup=1 });
        typeof(FloorItemExecutor).GetField("_readInventory",hidden)!.SetValue(ex,new Func<int,int>(i=>i==slot?3:0));
        Assert.True(Check(&dd));
        dd.Items[slot].Count=2;
        Assert.False(Check(&dd));
        dd.Items[slot].Count=3;
        ItemInfoCompat.SetActive(ref dd.Items[slot],true);
        Assert.False(Check(&dd));
        ItemInfoCompat.SetActive(ref dd.Items[slot],false);
        dd.DeepDungeonBanId=1;
        Assert.False(Check(&dd));
        dd.DeepDungeonBanId=0;
        dd.Floor=2;
        Assert.False(Check(&dd));
        dd.Floor=1;
        typeof(DutyState).GetProperty("PassageOpen")!.SetValue(duty,true);
        Assert.False(Check(&dd));
        typeof(DutyState).GetProperty("PassageOpen")!.SetValue(duty,false);
        Assert.True(Check(&dd));
        typeof(FloorItemExecutor).GetField("_usedGroups",hidden)!.SetValue(ex,1<<1);
        Assert.False(Check(&dd));
        typeof(FloorItemExecutor).GetField("_usedGroups",hidden)!.SetValue(ex,0);
        typeof(FloorItemExecutor).GetField("_customUsed",hidden)!.SetValue(ex,1<<slot);
        Assert.False(Check(&dd));
    }

    [Fact]
    public void Smart_minimums_respect_danger_and_destination()
    {
        Assert.True(ClimbCapacity.MixedIncense(1,1,1));
        Assert.False(ClimbCapacity.MixedIncense(0,1,2));
        Assert.False(ClimbCapacity.MixedIncense(1,0,1));
        var p=new SmartItemPolicy(3,21,FarmingMode.DeepProgression,new(5,0,1),
            new RangedThreat(true,true,false,false,true){ ExtraNearby=1 },0,100,true);
        Assert.True(ClimbCapacity.SevereDebuffs(p));
        Assert.False(ClimbCapacity.SevereDebuffs(p with { Effects=new(4,0,1) }));
        Assert.False(ClimbCapacity.SevereDebuffs(p with { Threat=default }));
        Assert.False(ClimbCapacity.SevereDebuffs(p with { Mode=FarmingMode.Hoard }));
        Assert.Equal(2,ClimbCapacity.RaisingKeep(3,3,21,false,3));
        Assert.Equal(3,ClimbCapacity.RaisingKeep(3,3,21,false,2));
        Assert.Equal(3,ClimbCapacity.RaisingKeep(3,3,21,true,3));
        Assert.Equal(3,ClimbCapacity.RaisingKeep(3,3,20,false,3));
        Assert.Equal(0,ClimbCapacity.RaisingKeep(0,3,21,false,3));
    }

    [Theory]
    [InlineData(2,19,15)]
    [InlineData(2,17,11)]
    [InlineData(3,20,11)]
    [InlineData(4,36,11)]
    public void Exclusive_gold_message_identifies_only_the_correct_dungeon(int area,int row,int expected)
    {
        for (uint dungeon=1;dungeon<=4;dungeon++)
        {
            bool identified=DeepDungeon.Fsd.Dalamud.Runtime.Helpers.ChatWatchers.TryMapGoldChestOvercapSlot(
                (uint)row,dungeon,out uint slot);
            Assert.Equal(dungeon==area,identified);
            if (identified) Assert.Equal((uint)expected,slot);
        }
    }

}
