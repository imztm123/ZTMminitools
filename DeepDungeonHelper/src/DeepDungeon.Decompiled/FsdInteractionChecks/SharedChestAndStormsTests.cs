#nullable enable
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Numerics;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Runtime;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using DeepDungeon.Fsd.Dalamud.Runtime.Helpers;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
using Xunit;

namespace FsdInteractionChecks;

[Collection("Batch5StatefulControllers")]
public sealed unsafe class SharedChestAndStormsTests
{
    private static ChatWatchers.StateChangedInfo? Notify(uint message, uint row, byte count=1, bool text=false)
    {
        var source=(NativeDeepDungeonLogMessageSource)RuntimeHelpers.GetUninitializedObject(typeof(NativeDeepDungeonLogMessageSource));
        using var watchers=new ChatWatchers(source);
        ChatWatchers.StateChangedInfo? info=null;
        watchers.StateChanged+=m=>info=m;
        typeof(ChatWatchers).GetMethod("OnLogMessage",BindingFlags.Instance|BindingFlags.NonPublic)!
            .Invoke(watchers,[new NativeDeepDungeonLogMessage(message,row,0,count){HasString=text}]);
        return info;
    }

    [Theory]
    [InlineData(9208,1,2)]
    [InlineData(9208,2,2)]
    [InlineData(9208,3,2)]
    [InlineData(9208,4,2)]
    [InlineData(9208,5,4)]
    [InlineData(10287,1,3)]
    [InlineData(10287,2,3)]
    [InlineData(10287,3,3)]
    [InlineData(10287,4,4)]
    [InlineData(10287,5,4)]
    public void Every_shared_capacity_row_is_routed_by_table_and_row(int msg,int row,int dungeon)
    {
        var evt=Notify((uint)msg,(uint)row);
        Assert.Equal("SilverChestOvercapObserved",evt?.Reason);
        Assert.Equal((uint)row,evt!.SilverChestOvercapRowId);
        Assert.Equal((uint)dungeon,evt.SilverNoticeDungeon);
        Assert.Null(Notify((uint)msg,0));
        Assert.Null(Notify((uint)msg,6));
        Assert.Null(Notify((uint)msg,(uint)row,0));
        Assert.Null(Notify((uint)msg,(uint)row,text:true));
    }

    [Fact]
    public void Full_silver_can_arrive_during_dispatch_but_never_authorizes_an_unsent_or_different_chest()
    {
        var attempt=new ChestInteractionAttempt(new(default, FloorChestKind.Silver));
        Assert.False(attempt.ObserveSilver(5));
        attempt.BeginSilver(17);
        Assert.True(attempt.ObserveSilver(5));
        Assert.False(attempt.ObserveSilver(5));
        Assert.False(attempt.NeedsSilverRetry);
        attempt.EndSilver(false);
        Assert.False(attempt.NeedsSilverRetry);
        attempt.BeginSilver(17);
        Assert.True(attempt.ObserveSilver(5));
        attempt.EndSilver(true);
        attempt.EntityId=17;
        attempt.NativeDispatchCount=1;
        Assert.True(attempt.NeedsSilverRetry);
        Assert.Equal(5u,attempt.PendingSilverOvercapStoneRowId);
        attempt.PrepareSilverReopen();
        Assert.False(attempt.ObserveSilver(5));
        attempt.BeginSilver(18);
        Assert.False(attempt.ObserveSilver(5));
        attempt.EndSilver(false);
        attempt.BeginSilver(17);
        Assert.True(attempt.ObserveSilver(5));
        attempt.EndSilver(true);
        Assert.Equal(5u,attempt.PendingSilverOvercapStoneRowId);
        var gold=new ChestInteractionAttempt(new(default,FloorChestKind.Gold)){EntityId=17,NativeDispatchCount=1};
        Assert.False(gold.ObserveSilver(5));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void Missing_overflow_receipt_bounds_real_retries_and_cannot_spend(int area)
    {
        uint id=(uint)area;
        Assert.False(SilverChestOvercapPolicy.DeferWithoutReceipt(id,3,1,false,false));
        Assert.True(SilverChestOvercapPolicy.DeferWithoutReceipt(id,3,2,false,false));
        Assert.False(SilverChestOvercapPolicy.DeferWithoutReceipt(id,3,2,true,false));
        Assert.False(SilverChestOvercapPolicy.DeferWithoutReceipt(id,3,2,false,true));
        Assert.False(SilverChestOvercapPolicy.DeferWithoutReceipt(id,2,2,false,false));
        Assert.False(SilverChestOvercapPolicy.DeferWithoutReceipt(1,3,3,false,false));
    }

    [Fact]
    public void Clock_floor_six_keeps_two_barkbalms_and_one_mazeroot_until_conditions_change()
    {
        var style=Assert.Single(PresetCatalog.Create(),x=>x.Feature==PresetFeature.Timing);
        var settings=new FsdSettings();
        Assert.True(StrategyBook.Apply(settings,style.Template));
        foreach(int mode in new[]{4,6,8})
        {
            var book=settings.Strategies;
            bool MaySpend(int slot,int count,RunVitals v)
            {
                var scope=book.Find(4,mode,6,(uint)slot,out _)!;
                var chosen=book.SelectInScope(scope,false,false,false,false,default,0,vitals:v);
                return chosen.AllowsStock(count);
            }
            InstanceContentDeepDungeon dd=default;
            dd.DeepDungeonId=4; dd.Floor=6;
            dd.Magicite[0]=3; dd.Magicite[1]=3; dd.Magicite[2]=2;
            int shared=FloorItemExecutor.CountStock(&dd,100);
            Assert.Equal(3,shared);
            Assert.Equal(2,FloorItemExecutor.CountStock(&dd,103));
            Assert.Equal(1,FloorItemExecutor.CountStock(&dd,102));
            Assert.False(MaySpend(103,2,new(2500,900,100,true)));
            Assert.False(MaySpend(102,1,new(2500,900,100,true)));
            Assert.True(MaySpend(102,1,new(400,900,100,true)));
            Assert.Equal(SilverChestOvercapDecision.SkipChest,SilverChestOvercapPolicy.Decide(shared,false,true));
            dd.Magicite[2]=0;
            Assert.Equal(SilverChestOvercapDecision.RetryChest,
                SilverChestOvercapPolicy.Decide(FloorItemExecutor.CountStock(&dd,100),false,true));
        }
    }

    private static ItemRule Storm(ItemTrigger trigger=ItemTrigger.Floor) => new(3,4,1,99,12,0,trigger,7);
    private const FloorItemUsePurpose StormPurpose=FloorItemUsePurpose.EurekaOrthosStormsEmergency;
    private static FloorItemExecutor Make(FsdSettings settings,PomanderManager manager)
    {
        var ctx=(RunContext)RuntimeHelpers.GetUninitializedObject(typeof(RunContext));
        ctx.FarmingPlan=new(FarmingMode.DeepProgression,SaveUse.Create,1,1,true,false,true,true,false){DungeonId=3};
        var duty=new DutyState();
        typeof(DutyState).GetProperty("Floor")!.SetValue(duty,(byte)72);
        typeof(DutyState).GetProperty("DungeonId")!.SetValue(duty,3u);
        typeof(RunContext).GetField("Configuration")!.SetValue(ctx,settings);
        typeof(RunContext).GetField("Duty")!.SetValue(ctx,duty);
        return new(ctx,manager,null,()=>default,(_,_)=>{},(_,_)=>{});
    }
    private static InstanceContentDeepDungeon Stock()
    {
        InstanceContentDeepDungeon dd=default;
        dd.DeepDungeonId=3;dd.Floor=72;dd.Items[12].Count=2;
        ItemInfoCompat.SetUsable(ref dd.Items[12],true);
        return dd;
    }
    private static bool Dispatch(FloorItemExecutor ex, InstanceContentDeepDungeon* dd,int count,long now=1001,
        FixedPartyOptions party=default) => ex.CanDispatchPomander(12,dd,FarmingMode.DeepProgression,
            StormPurpose,false,party,now,()=>count);

    [Fact]
    public void Explicit_Storms_replaces_both_emergency_limits_but_keeps_game_and_stock_guards()
    {
        var settings=new FsdSettings();
        var book=settings.Strategies;
        var manager=new PomanderManager();
        using var ex=Make(settings,manager);
        var dd=Stock();
        manager.ConfirmStorms(1000);
        Assert.True(ex.DefaultStormsTiming());
        Assert.False(Dispatch(ex,&dd,3));
        Assert.False(Dispatch(ex,&dd,2,31000));
        Assert.True(Dispatch(ex,&dd,3,31000));
        book.Smart=false;
        Assert.True(ex.DefaultStormsTiming());
        book.Rules=[Storm(ItemTrigger.Default)];
        Assert.True(ex.DefaultStormsTiming());
        Assert.False(Dispatch(ex,&dd,5));
        book.Rules=[Storm()];
        Assert.False(ex.DefaultStormsTiming());
        Assert.True(Dispatch(ex,&dd,1));
        Assert.True(Dispatch(ex,&dd,0));
        Assert.False(Dispatch(ex,&dd,5,1001,new(true,FixedPartyRole.Member)));
        dd.DeepDungeonBanId=1;
        Assert.False(Dispatch(ex,&dd,5));
        dd.DeepDungeonBanId=0;
        book.Rules=[Storm() with {Reserve=2}];
        Assert.False(Dispatch(ex,&dd,4));
        book.Rules=[Storm() with {Priority=0}];
        Assert.False(Dispatch(ex,&dd,5,31000));
        book.Rules=[Storm(ItemTrigger.Emergency)];
        Assert.False(Dispatch(ex,&dd,1));
        Assert.True(Dispatch(ex,&dd,3));
        book.Rules=[Storm() with {Storms=new(1,5)}];
        Assert.False(Dispatch(ex,&dd,3,5999));
        Assert.True(Dispatch(ex,&dd,1,6000));
        Assert.False(Dispatch(ex,&dd,0,6000));
        ItemInfoCompat.SetUsable(ref dd.Items[12],false);
        Assert.False(Dispatch(ex,&dd,5,6000));
    }

    [Fact]
    public void V7_custom_intervals_and_thresholds_roundtrip_without_changing_older_templates()
    {
        var low=Storm() with {Storms=new(1,12)};
        var high=Storm() with {Storms=new(4,0),Priority=9};
        var p=new StrategyPreset(7,"storm",75,50,false,[low,high]).WithDetails("storm","test");
        var b=new StrategyBook();
        Assert.Equal(7,p.Version);
        Assert.True(b.Import(StrategyBook.Export(p)));
        Assert.Equal(low,b.Saved.Single().Rules[0]);
        b.Rules=[low,high];
        Assert.Equal(low,b.SelectInScope(low,false,true,false,false,default,1));
        Assert.Equal(high,b.SelectInScope(low,false,true,false,false,default,4));
        Assert.Equal(StrategyBook.Blocked,b.SelectInScope(low,false,true,false,false,default,0));
        Assert.False(StrategyBook.Valid(p with {Version=6}));
        Assert.False(StrategyBook.Valid(low with {Storms=new(1,-1)}));
        Assert.False(StrategyBook.Valid(low with {Storms=new(100,2)}));
        Assert.False(StrategyBook.Valid(low with {Storms=new(4,3601)}));
        Assert.False(StrategyBook.Valid(low with {Dungeon=2}));
        Assert.False(StrategyBook.Valid(low with {Slot=3}));
        Assert.False(StrategyBook.Valid(low with {Trigger=ItemTrigger.Default}));
        Assert.DoesNotContain("Storms",StrategyBook.Export(p with {Version=6, Rules=[Storm()]}));
        foreach(var style in PresetCatalog.Create())
        {
            Assert.True(StrategyBook.Valid(style.Template));
            Assert.Equal(6,style.Template.Version);
            Assert.True(StrategyBook.TryReadPreset(StrategyBook.Export(style.Template),out _));
        }
    }
}
