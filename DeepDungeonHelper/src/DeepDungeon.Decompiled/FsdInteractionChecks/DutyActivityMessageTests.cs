#nullable enable
using System;
using DeepDungeon.Fsd.Dalamud.Runtime.Helpers;
using Xunit;

namespace FsdInteractionChecks;

public sealed class DutyActivityMessageTests
{
    private const string Self="一段时间内没有进行操作，已被强制退出任务。";
    private const string Party="有队员一段时间内没有进行操作，已被强制退出任务。";
    private const string Pattern="已经分钟没有进行任何操作，超过分钟会被强制退出任务。";
    private static readonly DutyActivityMessages CN=new(Pattern,Self,Party,Self,true);

    [Theory]
    [InlineData(5,10)]
    [InlineData(7,10)]
    [InlineData(9,10)]
    [InlineData(11,15)]
    public void System_only_two_sources_deduplicate_and_later_urgency_wins(int elapsed,int limit)
    {
        var clock=new DutyActivityClock();
        clock.Sample(0,true,true);
        var raw=CN.Native(new(916,(uint)elapsed,(uint)limit,2));
        string text=$"已经{elapsed}分钟没有进行任何操作，超过{limit}分钟会被强制退出任务。";
        var chat=CN.Chat(true,true,text);
        Assert.Equal(raw,chat);
        Assert.Equal(limit-elapsed,chat.Remaining);
        Assert.False(clock.Receive(CN.Chat(true,false,text),0));
        Assert.False(clock.Receive(CN.Chat(false,true,text),0));
        Assert.True(clock.Receive(raw,0));
        Assert.False(clock.Receive(chat,0));
        Assert.True(clock.Due(0));
        Assert.True(clock.TryDispatch(0,()=>null,out _));
        Assert.True(clock.Receive(raw with { Limit=limit+1, Elapsed=limit },1));
        Assert.False(clock.Due(1));
        Assert.True(clock.Due(5000));
        Assert.False(clock.Expelled);
    }

    [Fact]
    public void Only_system_self_removal_can_stop_even_with_prevention_disabled()
    {
        foreach (var id in new uint[]{914,11665})
        {
            var clock=new DutyActivityClock();
            clock.Sample(0,true,false);
            Assert.False(clock.Receive(CN.Native(new(916,5,10,2)),0));
            foreach (uint other in new uint[]{97,1479,915,1533,2609,16,114})
                Assert.False(clock.Receive(CN.Native(new(other,0,0,0)),1));
            Assert.False(clock.Receive(CN.Chat(true,true,Party),2));
            Assert.False(clock.Receive(CN.Chat(false,true,Self),2));
            Assert.False(clock.Receive(CN.Chat(true,false,Self),2));
            Assert.False(clock.Receive(CN.Chat(true,true,"[DDH] "+Self),2));
            clock.Sample(400,false,false);
            Assert.True(clock.Receive(CN.Native(new(id,0,0,0)),500));
            Assert.False(clock.Receive(CN.Chat(true,true,Self),500));
            Assert.True(clock.Expelled);
            Assert.False(clock.Due(80000));
            clock.Close();
            Assert.False(clock.Correlated(510));
        }
    }

    [Fact]
    public void Synthetic_5_7_9_then_removal_is_not_timeout_and_a_new_entry_has_no_pending_event()
    {
        var clock=new DutyActivityClock();
        foreach(int i in new[]{5,7,9})
        {
            long now=i*60000;
            clock.Sample(now,true,true);
            Assert.True(clock.Receive(CN.Native(new(916,(uint)i,10,2)),now));
            Assert.False(clock.Expelled);
            Assert.True(clock.TryDispatch(now,()=>null,out _));
        }
        clock.Sample(600000,true,true);
        Assert.True(clock.Receive(CN.Chat(true,true,Self),600000));
        Assert.False(clock.Armed);
        clock.Close();
        var next=new DutyActivityClock();
        Assert.False(next.Receive(CN.Chat(true,true,Self),600500));
        next.Sample(601000,true,true);
        Assert.True(next.Due(602500));
        Assert.False(next.Expelled);
    }

    [Fact]
    public void Late_stale_missing_or_changed_rows_do_not_authorize_a_result()
    {
        var clock=new DutyActivityClock();
        clock.Sample(10,true,true);
        clock.Sample(20,false,false);
        Assert.False(clock.Receive(CN.Chat(true,true,Self),11+DutyActivityClock.ExitWindow));
        var unavailable=new DutyActivityMessages("","","","",false);
        var changed=new DutyActivityMessages(Pattern,Self,Party,"A different event",true);
        Assert.Equal(ActivityKind.Unverified,unavailable.Native(new(914,0,0,0)).Kind);
        Assert.Equal(ActivityKind.Unverified,changed.Native(new(11665,0,0,0)).Kind);
        foreach (var evt in new NativeDeepDungeonLogMessage[]{new(916,0,0,0),new(916,7,5,2),
            new(916,5,10,1),new(914,10,10,2),new(916,1,99999,2),new(11665,0,0,1){HasString=true}})
            Assert.Equal(ActivityKind.Unverified,CN.Native(evt).Kind);
        Assert.False(clock.Expelled);
    }

    [Fact]
    public void Translated_system_templates_require_an_exact_match()
    {
        var tw=new DutyActivityMessages("已經分鐘沒有進行任何操作，超過分鐘會被強制退出任務。","本人","隊員","",true);
        Assert.Equal(3,tw.Chat(true,true,"已經７分鐘沒有進行任何操作，超過１０分鐘會被強制退出任務。").Remaining);
        var en=new DutyActivityMessages("elapsed since your last activity. If you are inactive for minutes, you will be expelled from the duty.",
            "You were expelled from the duty due to extended inactivity.","A party member has been expelled from the duty due to extended inactivity.","",true);
        const string line="9 minutes have elapsed since your last activity. If you are inactive for 10 minutes, you will be expelled from the duty.";
        Assert.Equal(1,en.Chat(true,true,line).Remaining);
        Assert.Equal(ActivityKind.Unknown,en.Chat(true,true,"Player "+line).Kind);
        Assert.Equal(ActivityKind.Unknown,CN.Chat(true,true,line).Kind);
    }
}
