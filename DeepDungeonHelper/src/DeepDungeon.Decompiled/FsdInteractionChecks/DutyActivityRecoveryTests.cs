#nullable enable
using System;
using System.Collections.Generic;
using DeepDungeon.Fsd.Dalamud.Runtime.Helpers;
using Xunit;

namespace FsdInteractionChecks;

public sealed class DutyActivityRecoveryTests
{
    private static readonly DutyActivityMessages Data=new("已经分钟没有进行任何操作，超过分钟会被强制退出任务。",
        "一段时间内没有进行操作，已被强制退出任务。","有队员一段时间内没有进行操作，已被强制退出任务。",
        "一段时间内没有进行操作，已被强制退出任务。",true);
    private static ActivitySignal Native(uint id=914) => Data.Native(new(id,0,0,0));

    [Fact]
    public void PT30_native914_while_waiting_for_the_result_window()
    {
        // 185153. Real times relative to 19:13:19.000 UTC.
        var clock=new DutyActivityClock();
        clock.Sample(324,true,true);
        Assert.True(clock.Armed);
        clock.Sample(912,true,false,completed:true); // DutyCompleted 19.892
        Assert.False(clock.Armed);
        Assert.True(clock.Finished);
        clock.Sample(2667,true,false,leaving:true); // RequestDutyExit sent
        clock.Sample(3982,true,false); // result node disabled
        clock.Sample(6900,true,true); // stale live sample cannot re-arm
        clock.Sample(7007,false,false);
        Assert.False(clock.Receive(Native(),7007));
        Assert.False(clock.Receive(Native(11665),7008));
        Assert.False(clock.Receive(Data.Chat(true,true,"一段时间内没有进行操作，已被强制退出任务。"),7009));
        Assert.False(clock.Expelled || clock.Armed || clock.Correlated(7014));
        Assert.False(clock.TryDispatch(9000,()=>throw new Exception(),out _));
    }

    [Theory]
    [InlineData(false,true)]
    [InlineData(true,false)]
    [InlineData(true,true)]
    public void Every_clear_or_intentional_exit_retires_only_its_own_attempt(bool cleared,bool leaving)
    {
        for (int area=1;area<=4;area++)
        for (int floor=10;floor<=(area==1?200:100);floor+=10)
        {
            var last=new DutyActivityClock();
            last.Sample(0,true,true);
            last.Sample(500,true,false,cleared,leaving);
            Assert.False(last.Receive(Native(),501));
            Assert.False(last.Due(4000));
            var next=new DutyActivityClock();
            Assert.False(next.Receive(Native(),502));
            next.Sample(2000,true,true);
            Assert.True(next.Due(3500));
            Assert.True(next.Receive(Native(),3500));
            Assert.True(next.Expelled);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Actual_removal_and_transitions_are_distinct_from_intentional_exits(bool enabled)
    {
        var clock=new DutyActivityClock();
        clock.Sample(50,true,enabled);
        clock.Sample(100,false,false);
        Assert.False(clock.Finished);
        clock.Sample(200,true,enabled);
        Assert.Equal(enabled, clock.Armed);
        Assert.True(clock.Receive(Native(),300));
        Assert.False(clock.TryDispatch(180000,()=>null,out _));
    }

    [Fact]
    public void All_primary_keys_can_be_bound_without_using_locks_or_a_reserved_key()
    {
        int used=0;
        var keys=new HashSet<int>();
        while(DutyActivityInput.Candidate(used) is var k && k!=0)
        {
            Assert.InRange(k,0x7c,0x87);
            Assert.False(k is 0x80 or 0x81);
            Assert.True(keys.Add(k));
            used=DutyActivityInput.Exclude(used,k);
        }
        Assert.Equal(10,keys.Count);
        Assert.Equal(0,DutyActivityInput.Candidate(used));
        Assert.Equal(0x83,DutyActivityInput.Candidate(15));
        Assert.Equal(0x82,DutyActivityInput.Candidate(DutyActivityInput.Exclude(15,0x83)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Preempted_real_user_never_confirms_activity_or_requests_another_key(bool seen)
    {
        var result=new ActivityFeedback();
        result.Start(new(seen,119.5f,false));
        result.Observe(new(true,0,true));
        Assert.False(result.TimerDropped || result.Retry);
        result.Start(new(seen,119.5f,false));
        result.Observe(new(false,119.9f,false));
        Assert.True(result.Retry);
        result.Observe(new(true,.08f,false));
        Assert.True(result.TimerDropped && result.Seen);
        Assert.False(result.Retry);
        result.Start(new(false,null,false));
        result.Observe(new(false,null,false));
        Assert.True(result.Retry);
    }

    [Fact]
    public void An_unobserved_key_has_a_paced_alternative_without_bursts()
    {
        var clock=new DutyActivityClock();
        clock.Sample(500,true,true);
        Assert.True(clock.TryDispatch(2000,()=>null,out _));
        clock.RetryUnobserved(2750);
        Assert.False(clock.Due(6999));
        Assert.True(clock.Due(7000));
        Assert.True(clock.TryDispatch(7000,()=>null,out _));
        clock.Sample(8000,true,false,true);
        clock.RetryUnobserved(8500);
        Assert.False(clock.Due(160000));
    }

    [Theory]
    [InlineData(true,true,true)]
    [InlineData(true,false,true)]
    [InlineData(false,true,true)]
    [InlineData(false,false,false)]
    public void Read_only_client_input_is_independent_of_casts_and_animation(bool casting,bool animation,bool enabled)
    {
        var clock=new DutyActivityClock();
        clock.Sample(0,true,enabled);
        int attempts=0;
        string? Send()
        {
            attempts++;
            // Non-action F keys never invoke the combat command queue.
            Assert.True(casting || animation || !enabled);
            return DutyActivityInput.Blocked(true,false,false,false,false);
        }
        Assert.Equal(enabled,clock.TryDispatch(1800,Send,out _));
        Assert.Equal(enabled?1:0,attempts);
        Assert.Equal("mechanic",DutyActivityInput.Blocked(true,true,false,false,false));
        Assert.Equal("user-input",DutyActivityInput.Blocked(true,false,false,true,false));
        Assert.Equal("text-or-ui",DutyActivityInput.Blocked(true,false,true,false,false));
        Assert.Equal("busy",DutyActivityInput.Blocked(true,false,false,false,true));
        Assert.Equal("busy",DutyActivityInput.Blocked(false,false,false,false,false));
    }
}
