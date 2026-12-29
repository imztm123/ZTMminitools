using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using Dalamud.Game.ClientState.Objects.Types;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.GameState;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
using Xunit;

namespace FsdInteractionChecks;

public class V5StrategyTests
{
    private static readonly ItemRule Cleanse = new(4,4,91,98,10,0,ItemTrigger.ItemPenalty,7);
    private static readonly RangedThreat Nearby = new(true,true,false,false,true);

    [Fact]
    public void Count_distinct_living_threats_on_the_horizontal_plane()
    {
        IBattleNpc Mob(uint name,float distance)
        {
            var enemy=DispatchProxy.Create<IBattleNpc,PriorityAggroTests.Fake>();
            var fake=(PriorityAggroTests.Fake)enemy;
            fake.NameId=name; fake.Position=new(distance,0,0); fake.Hp=1;
            return enemy;
        }
        var a=Mob(14219,25);
        var b=Mob(14210,4);
        var c=Mob(14213,25.1f);
        var d=Mob(1,1);
        RangedThreat Scan()=>RangedObservation.Scan(4,new(0,-7,0),42,new[]{a,a,b,c,d},(_,_)=>true).Snapshot(true,false);
        Assert.Equal(2,Scan().NearbyCount);
        var crowd=new ThreatFilter(ThreatKind.Nearby,false){MinimumNearby=2};
        Assert.True(crowd.Matches(Scan()));
        ((PriorityAggroTests.Fake)b).Dead=true;
        Assert.Equal(1,Scan().NearbyCount);
        Assert.False(crowd.Matches(Scan()));
        Assert.False(crowd.Matches(default));
        Assert.True(new ThreatFilter(ThreatKind.Nearby,false).Matches(Scan()));
    }

    [Fact]
    public unsafe void Cross_slot_counts_use_raw_dungeon_inventory_only()
    {
        InstanceContentDeepDungeon dd=default;
        dd.DeepDungeonId=2; dd.Items[10].Count=2; dd.Magicite[0]=4; dd.Magicite[1]=1; dd.Magicite[2]=1;
        Assert.Equal(3,FloorItemExecutor.CountStock(&dd,100));
        Assert.Equal(2,FloorItemExecutor.CountStock(&dd,101));
        Assert.Equal(1,FloorItemExecutor.CountStock(&dd,104));
        Assert.Equal(2,FloorItemExecutor.CountStock(&dd,10));
        dd.DeepDungeonId=3;
        Assert.Equal(-1,FloorItemExecutor.CountStock(&dd,104));
        Assert.Equal(-1,FloorItemExecutor.CountStock(null,10));
    }

    [Fact]
    public unsafe void Stock_changes_and_confirmed_groups_are_checked_on_dispatch()
    {
        var ctx=(RunContext)RuntimeHelpers.GetUninitializedObject(typeof(RunContext));
        ctx.FarmingPlan=new FarmingPlan(FarmingMode.DeepProgression,default,1,1,false,false,true,false,false){DungeonId=2};
        var rule=Cleanse with {Dungeon=2,Trigger=ItemTrigger.MagicitePenalty,Stock=new(100,1,3),UseGroup=1};
        var book=new StrategyBook { Smart=false, Rules=[rule] };
        var duty=new DutyState();
        typeof(DutyState).GetProperty("Floor")!.SetValue(duty,(byte)97);
        typeof(DutyState).GetProperty("DungeonId")!.SetValue(duty,2u);
        typeof(DutyState).GetProperty("FloorEffects",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(duty,new FloorEffectIds(0,5,0));
        typeof(RunContext).GetField("Configuration")!.SetValue(ctx,new FsdSettings {Strategies=book});
        typeof(RunContext).GetField("Duty")!.SetValue(ctx,duty);
        using var executor=new FloorItemExecutor(ctx,null!,null,()=>default,(_,_)=>{},(_,_)=>{});
        int count=0;
        Func<int,int> read = slot => slot == 100 ? count : -1;
        typeof(FloorItemExecutor).GetField("_readInventory",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(executor,read);
        InstanceContentDeepDungeon dd=default;
        dd.DeepDungeonId=2; dd.Floor=97; dd.DeepDungeonBanId=5;
        dd.Items[10].Count=1;
        ItemInfoCompat.SetUsable(ref dd.Items[10],true);
        bool Dispatch(InstanceContentDeepDungeon* state)=>executor.CanDispatchPomander(10,state,
            FarmingMode.DeepProgression,FloorItemUsePurpose.Automatic,false,FixedPartyOptions.Disabled,1000,()=>0);
        Assert.False(Dispatch(&dd));
        count=1;
        Assert.True(Dispatch(&dd));
        count=0;
        Assert.False(Dispatch(&dd));
        count=2;
        typeof(FloorItemExecutor).GetField("_usedGroups",BindingFlags.Instance|BindingFlags.NonPublic)!.SetValue(executor,2);
        Assert.False(Dispatch(&dd));
    }

    [Fact]
    public void Inventory_is_a_filter_and_does_not_spend_the_winning_reserve()
    {
        var a=Cleanse with {Stock=new(102,0,0)};
        var b=Cleanse with {Stock=new(102,1,3),Reserve=2,Priority=9};
        var book=new StrategyBook{Smart=false};
        Assert.True(book.SaveRule(a,null));
        Assert.True(book.SaveRule(b,null));
        Assert.False(book.SaveRule(b with {Reserve=1},null));
        ItemRule Pick(int count)=>book.SelectInScope(a,false,false,false,false,new(0,1,0),inventory:_=>count);
        Assert.Same(a,Pick(0));
        Assert.Same(b,Pick(1));
        Assert.False(Pick(2).AllowsStock(2));
        Assert.Same(StrategyBook.Blocked,Pick(-1));
        Assert.Same(StrategyBook.Blocked,book.SelectInScope(a,false,false,false,false,new(0,1,0)));
        Assert.True(StrategyBook.Valid(Cleanse with {Slot=102,Stock=new(10,0,1)}));
    }

    [Fact]
    public void Roundtrip_and_invalid_versions_are_atomic()
    {
        var gate=Cleanse with {Stock=new(100,1,3),Threat=new(ThreatKind.Nearby,false){MinimumNearby=2},UseGroup=3};
        var p=new StrategyPreset(5,"cross",75,50,false,[gate]);
        Assert.Equal(5,StrategyBook.ShareVersion(p.Rules));
        var book=new StrategyBook();
        Assert.True(book.Import(StrategyBook.Export(p)));
        Assert.Equal(gate,Assert.Single(book.Saved.Single().Rules));
        Assert.False(StrategyBook.Valid(p with {Version=4}));
        Assert.False(StrategyBook.Valid(gate with {UseGroup=10}));
        Assert.False(StrategyBook.Valid(gate with {Threat=new(ThreatKind.Engaged,false){MinimumNearby=2}}));
        Assert.False(StrategyBook.Valid(gate with {Threat=new(ThreatKind.Nearby,false){MinimumNearby=11}}));
        foreach(var stock in new StockGate[]{new(10,1,3),new(104,0,1),new(101,2,1),new(102,0,4),new(99,1,2)})
            Assert.False(book.Import(StrategyBook.Export(p with {Name="bad",Rules=[gate with {Stock=stock}]})));
        Assert.Single(book.Saved);
        Assert.False(gate.GroupUsed(0));
        Assert.True(gate.GroupUsed(1<<3));
        Assert.False(Cleanse.GroupUsed(int.MaxValue));
    }

    [Fact]
    public void Only_confirmed_use_closes_a_group_and_new_floor_resets_it()
    {
        var ctx=(RunContext)RuntimeHelpers.GetUninitializedObject(typeof(RunContext));
        FloorItemExecutor Create()=>new(ctx,null!,null,()=>default,(_,_)=>{},(_,_)=>{});
        using var executor=Create();
        var group=typeof(FloorItemExecutor).GetField("_pendingGroup",BindingFlags.Instance|BindingFlags.NonPublic)!;
        var groups=typeof(FloorItemExecutor).GetField("_usedGroups",BindingFlags.Instance|BindingFlags.NonPublic)!;
        var pending=executor.Session.Begin(new FloorItemUseKey(FloorItemUseKind.Stone,2),FloorItemUsePurpose.NaturalPassageMazeroot,1,DateTime.UtcNow,"test",false,0,0,0);
        group.SetValue(executor,1);
        Assert.Equal(0,groups.GetValue(executor));
        executor.ConfirmPending(pending,100);
        Assert.Equal(2,groups.GetValue(executor));
        using var next=Create();
        Assert.Equal(0,groups.GetValue(next));
    }
}
