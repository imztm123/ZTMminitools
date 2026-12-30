#if DDH_TW
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using DeepDungeon.Fsd.Dalamud.Runtime.Helpers;
using DeepDungeon.Fsd.Runtime;
using Xunit;

namespace FsdInteractionChecks;

public sealed class TwGoldTests
{
    private static NativeDeepDungeonLogMessage Msg(uint raw,long sequence=1)=>new(7222,raw,0,1){Sequence=sequence};
    private static ChestInteractionAttempt Target(uint id=54)=>new(new(Vector3.Zero,FloorChestKind.Gold))
        { EntityId=id, NativeDispatchCount=1, EvidenceSequenceAtStart=1 };

    [Fact]
    public void Missing_native_result_cannot_loop_across_route_changes_or_consume()
    {
        var receipt=new GoldReceipt();
        receipt.BindFloor(1,6,4);
        int issued=0;
        var attempt=Target();
        for(int i=0;i<20;i++)
        {
            attempt=Target(); // new operation after an interruption
            if(receipt.Begin(attempt,54,1000+i*220,9001))
            {
                issued++;
                receipt.End(attempt,true);
            }
            Assert.NotEqual(GoldStep.Spend,receipt.Decide(3,false,true));
            Assert.False(attempt.AcceptanceRecorded);
        }
        Assert.Equal(2,issued);
        Assert.True(attempt.GoldCapacityDeferred);
        var next=Target(55);
        Assert.True(receipt.Begin(next,55,6000,9002));
        receipt.End(next,true);
        Assert.False(receipt.Begin(Target(),54,7100,9001));
        receipt.BindFloor(1,7,5);
        Assert.True(receipt.Begin(Target(),54,7200,9001));
    }

    [Fact]
    public void Free_inventory_does_not_convert_ordinary_navigation_retries_to_overflow()
    {
        var receipt=new GoldReceipt();
        receipt.BindFloor(2,6,4);
        var a=Target();
        a.GoldSlotsKnownFree=true;
        for(int i=0;i<5;i++)
        {
            Assert.True(receipt.Begin(a,54,1000+i*220,9001));
            receipt.End(a,true);
            Assert.False(a.GoldCapacityDeferred);
        }
    }

    [Fact]
    public void Confirmed_capacity_drop_allows_one_reopen_even_after_second_send()
    {
        var receipt=new GoldReceipt();
        receipt.BindFloor(2,5,4);
        var attempt=Target();
        Assert.True(receipt.Begin(attempt,54,250,9));
        receipt.End(attempt,false);
        Assert.True(receipt.Begin(attempt,54,260,9));
        receipt.End(attempt,true);
        Assert.False(receipt.Begin(attempt,54,320,9));
        Assert.True(receipt.Begin(attempt,54,1300,9));
        receipt.End(attempt,true);
        Assert.Equal("recorded",receipt.Observe(attempt,2,5,4,Msg(4),1350));
        Assert.Equal(GoldStep.Spend,receipt.Decide(3,false,true));
        receipt.MarkSpent();
        Assert.Equal(GoldStep.Reopen,receipt.Decide(2,false,false));
        receipt.PrepareReopen(attempt);
        Assert.True(receipt.Begin(attempt,54,1550,9));
        receipt.End(attempt,true);
        Assert.False(receipt.Begin(Target(),54,3100,9));
    }

    [Theory]
    [InlineData(4,3,true)]
    [InlineData(26,3,true)]
    [InlineData(10,9,false)]
    [InlineData(32,9,false)]
    public void Synchronous_native_event_uses_the_dispatch_receipt_and_live_policy(uint raw,uint slot,bool canSpend)
    {
        var source=(NativeDeepDungeonLogMessageSource)RuntimeHelpers.GetUninitializedObject(typeof(NativeDeepDungeonLogMessageSource));
        using var watchers=new ChatWatchers(source);
        var attempt=new ChestInteractionAttempt(new(Vector3.Zero,FloorChestKind.Gold));
        var receipt=new GoldReceipt();
        receipt.BindFloor(2,11,4);
        string outcome=null;
        watchers.GoldNotification+=m=>outcome=receipt.Observe(attempt,2,11,4,m,1002);
        Assert.True(receipt.Begin(attempt,54,1000));
        try
        {
            typeof(NativeDeepDungeonLogMessageSource).GetMethod("Publish",BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(source,[Msg(raw)]);
        }
        finally
        {
            typeof(NativeDeepDungeonLogMessageSource).GetField("_dispatch",BindingFlags.Static|BindingFlags.NonPublic)!.SetValue(null,null);
        }
        Assert.Equal("recorded",outcome);
        Assert.Equal(GoldStep.Wait,receipt.Decide(3,false,true));
        receipt.End(attempt,true); attempt.EntityId=54;attempt.NativeDispatchCount=1;
        Assert.True(attempt.NeedsCapacityRetry);
        Assert.Equal(slot,attempt.PendingGoldOvercapSlotIndex);
        var policy=new GeneralAutoPomanderSnapshot { SteelUsable=true,AllowStatusOverlap=true,HasSteelStatus=true,CanAttemptPomanderUse=true };
        bool allowed=GeneralAutoPomanderPlanner.ShouldUseSlot(policy,slot);
        Assert.Equal(canSpend,allowed);
        Assert.Equal(canSpend?GoldStep.Spend:GoldStep.Skip,receipt.Decide(3,false,allowed));
        if(!canSpend)return;
        var reserved=new ItemRule(2,4,1,99,3,3,ItemTrigger.Default,7);
        Assert.Equal(GoldStep.Skip,receipt.Decide(3,false,allowed&&reserved.AllowsStock(3)));
        Assert.Equal(GoldStep.Wait,receipt.Decide(3,true,true));
        receipt.MarkSpent();
        Assert.Equal("duplicate",receipt.Observe(attempt,2,11,4,Msg(raw,2),1004));
        Assert.Equal(GoldStep.Wait,receipt.Decide(3,false,true));
        Assert.Equal(GoldStep.Wait,receipt.Decide(-1,false,true));
        Assert.Equal(GoldStep.Wait,receipt.Decide(2,true,true));
        Assert.Equal(GoldStep.Reopen,receipt.Decide(2,false,true));
        receipt.PrepareReopen(attempt);
        Assert.True(attempt.AwaitingReopen);
        Assert.False(receipt.Begin(attempt,55,1008));
        Assert.True(receipt.Begin(attempt,54,1010));
        receipt.End(attempt,true);
        Assert.True(receipt.Reopened);
        Assert.False(attempt.NeedsCapacityRetry);
        receipt.Observe(attempt,2,11,4,Msg(raw,3),1050);
        Assert.Equal(GoldStep.Skip,receipt.Decide(3,false,true));
    }

    [Fact]
    public void Delayed_different_chest_changed_floor_rejected_request_and_conflicting_payload_do_not_spend()
    {
        var receipt=new GoldReceipt();
        var a=Target();
        var b=Target(55);
        receipt.BindFloor(2,11,4);
        Assert.Equal("not-issued",receipt.Observe(null,2,11,4,Msg(4),10));
        Assert.True(receipt.Begin(a,54,1000));
        receipt.Observe(a,2,11,4,Msg(4,2),1001);
        receipt.End(a,false);
        Assert.Null(a.PendingGoldOvercapSlotIndex);
        Assert.False(receipt.Pending);
        Assert.Equal("not-issued",receipt.Observe(a,2,11,4,Msg(4,3),1012));
        Assert.True(receipt.Begin(a,54,2000));receipt.End(a,true);
        Assert.Equal("floor-changed",receipt.Observe(a,2,12,5,Msg(4,4),2001));
        Assert.Equal("not-issued",receipt.Observe(b,2,11,4,Msg(4,5),2002));
        Assert.True(receipt.Begin(b,55,2050));receipt.End(b,true);
        Assert.Equal("different-recent-chest",receipt.Observe(b,2,11,4,Msg(4,6),2070));
        Assert.Equal("late",receipt.Observe(b,2,11,4,Msg(4,7),5100));
        Assert.False(receipt.Pending);
        Assert.True(receipt.Begin(b,55,6000));receipt.End(b,true);
        Assert.Equal("recorded",receipt.Observe(b,2,11,4,Msg(4,8),6010));
        Assert.Equal("stale-sequence",receipt.Observe(b,2,11,4,Msg(4,8),6012));
        Assert.Equal("conflicting",receipt.Observe(b,2,11,4,Msg(10,9),6020));
        Assert.Equal(GoldStep.Skip,receipt.Decide(3,false,true));
        receipt.BindFloor(2,12,5);
        Assert.False(receipt.Pending);
        Assert.False(receipt.Matches(b,2,12,5));
    }

    [Fact]
    public void A_reused_entity_number_cannot_receive_another_objects_reopen()
    {
        var a=Target();
        var receipt=new GoldReceipt();
        receipt.BindFloor(2,11,4);
        Assert.True(receipt.Begin(a,54,1000,99142));
        receipt.End(a,true);
        Assert.Equal("recorded",receipt.Observe(a,2,11,4,Msg(4),1020));
        receipt.MarkSpent();
        Assert.Equal(GoldStep.Reopen,receipt.Decide(2,false,false));
        receipt.PrepareReopen(a);
        Assert.False(receipt.SameObject(99143));
        Assert.False(receipt.Begin(a,54,2100,99143));
        Assert.True(receipt.Begin(a,54,2110,99142));
        receipt.End(a,true);
        Assert.True(receipt.Reopened);
    }

    [Fact]
    public void Local_names_require_unique_full_match_and_are_not_a_dispatch_authority()
    {
        (int,string)[] labels=[(3,"魔陶器：強化防禦"),(9,"魔陶器：形態變化")];
        Assert.Equal(3,TwNativeLog.UniqueMatch("魔陶器：強化防禦",labels));
        Assert.Equal(9,TwNativeLog.UniqueMatch("魔陶器：形態變化",labels));
        Assert.Null(TwNativeLog.UniqueMatch("強化防禦",labels));
        Assert.Null(TwNativeLog.UniqueMatch("無法獲得更多的魔陶器：強化防禦了。",labels));
        Assert.Null(TwNativeLog.UniqueMatch("魔陶器：形態變化",[..labels,(1,"魔陶器：形態變化")]));
        foreach(var msg in new[]{Msg(45678),Msg(4) with{ParameterCount=0}, Msg(4) with{HasString=true,StringBytes="sensitive"u8.ToArray()}}){
            var attempt=Target();
            var receipt=new GoldReceipt();
            receipt.BindFloor(2,1,1);
            receipt.Begin(attempt,54,0);receipt.End(attempt,true);
            receipt.Observe(attempt,2,1,1,msg,50);
            Assert.Equal(GoldStep.Skip,receipt.Decide(3,false,true));
            Assert.Null(attempt.PendingGoldOvercapSlotIndex);
            Assert.DoesNotContain("sensitive",JsonSerializer.Serialize(TwNativeLog.Describe(msg)));
        }
    }

    [Fact]
    public void Non_chest_watched_message_contracts_remain_distinct()
    {
        var src=(NativeDeepDungeonLogMessageSource)RuntimeHelpers.GetUninitializedObject(typeof(NativeDeepDungeonLogMessageSource));
        using var watchers=new ChatWatchers(src);
        List<ChatWatchers.StateChangedInfo> seen=[];
        watchers.StateChanged+=seen.Add;
        var send=(Action<NativeDeepDungeonLogMessage>)Delegate.CreateDelegate(typeof(Action<NativeDeepDungeonLogMessage>),watchers,"OnLogMessage");
        foreach(uint id in new uint[]{7222,9208,9209,7256,7272,7273,9217,11251,10287})Assert.True(TwNativeLog.Watched(id));
        send(new(9208,2,0,1));send(new(9209,99,3,2));send(new(9217,0,0,0));
        send(new(7256,0,0,0));send(new(11251,99,4,2));
        send(new(7272,0,0,0));send(new(7273,0,0,0));
        Assert.Equal(2u,seen[0].SilverChestOvercapRowId); Assert.Equal((byte)3,seen[1].UsedMagiciteTypeId);
        Assert.Equal("FalsePassageObserved",seen[2].Reason);
        Assert.Equal(1,watchers.SightLogSequence);Assert.Equal(1,watchers.MazerootLogSequence);
        int count=seen.Count;
        send(new(9209,1,0,1));send(new(9208,2,0,1){HasString=true});send(new(11251,4,0,1));
        Assert.Equal(count,seen.Count);
    }
}
#endif
