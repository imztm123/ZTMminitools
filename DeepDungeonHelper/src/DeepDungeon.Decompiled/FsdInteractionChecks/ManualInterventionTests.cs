#nullable enable
using DeepDungeon.Fsd.Dalamud.Runtime;
using Xunit;

namespace FsdInteractionChecks;

public sealed class ManualInterventionTests
{
    private static readonly ManualIdentity Me=new(123,31,2,66,774,"original");

    [Theory]
    [InlineData(1u,66,69)]
    [InlineData(2u,66,70)]
    [InlineData(3u,91,99)]
    [InlineData(4u,98,99)]
    public void Both_solo_and_party_can_resume_inside_the_same_set(uint dungeon,int start,int floor)
    {
        foreach (var party in new[]{"","team"})
        {
            var s=new ManualIntervention();
            var before=Me with {Dungeon=dungeon,Floor=start,Roster=party};
            var after=before with {Floor=floor};
            Assert.True(s.Start(before,false));
            Assert.False(s.Start(before,true));
            Assert.False(s.Ready(after,true,false,0));
            Assert.False(s.Ready(after,true,true,1));
            Assert.False(s.Ready(after,true,true,500));
            Assert.True(s.Ready(after,true,true,501));
            Assert.True(s.Active);
            s.Reset();
            Assert.False(s.Ready(after,true,true,9510));
        }
    }

    [Fact]
    public void No_cross_character_job_instance_roster_or_set()
    {
        foreach(var other in new[]{ Me with { Character=42 },Me with {Job=23},Me with { Dungeon=1 },
            Me with {Floor=71},Me with {Floor=65},Me with {Roster="changed"},Me with {Territory=773} })
            Assert.False(Me.Matches(other));
        Assert.False((Me with {DutyStarted=100}).Matches(Me with {DutyStarted=200}));
        Assert.False((Me with {DutyStarted=100}).Matches(Me));
        Assert.False(ManualIdentity.Eligible(2,100));
        Assert.False(ManualIdentity.Eligible(1,200));
        Assert.False(ManualIdentity.Eligible(1,0));
        Assert.False(new ManualIntervention().Start(Me with {Character=0},true));
    }

    [Fact]
    public void Automated_wait_requires_revived_stable_party_and_can_be_overridden()
    {
        var s=new ManualIntervention();
        Assert.True(s.Start(Me,true));
        Assert.True(s.Rescue);
        Assert.False(s.Ready(Me,true,false,0));
        Assert.False(s.Ready(Me,true,true,2000));
        Assert.False(s.Ready(Me,true,true,4999));
        Assert.False(s.Ready(Me,false,true,5000));
        Assert.False(s.Ready(Me,true,true,5100));
        Assert.True(s.Ready(Me,true,true,8100));
        s.KeepManual();
        Assert.False(s.Rescue);
        Assert.True(s.Active);
        Assert.False(s.Ready(Me,true,true,8500));
        Assert.True(s.Ready(Me,true,true,9000));
        Assert.False(s.LeftDuty(true,9500));
        Assert.False(s.LeftDuty(false,10000));
        Assert.False(s.LeftDuty(true,11500));
        Assert.True(s.LeftDuty(true,13000));
        s.Reset();
        Assert.False(s.LeftDuty(true,15000));
    }

    [Fact]
    public void Idle_timer_only_credits_actual_progress()
    {
        var w=new RescueWatch();
        bool Due(long now,int count=2,int charge=0,int room=1,uint hp=100) =>
            w.Due(now,66,count,charge,room,2,hp);
        Assert.False(Due(0));
        Assert.False(Due(89000,room:2));
        Assert.False(Due(178000,room:1,hp:50));
        Assert.False(Due(267000,charge:1));
        w.Approach(356000,9,50);
        w.Approach(445000,9,48);
        w.Approach(534000,9,47.7f);
        Assert.False(Due(534999,charge:1));
        Assert.True(Due(535000,charge:1));
        w.Dispatched(535001);
        Assert.False(Due(625000));
        w.Dispatched(625000);
        Assert.True(Due(625001));
        Assert.False(Due(625002,1));
        Assert.False(Due(715001,1));
        Assert.False(Due(715002,0));
        Assert.False(Due(800000));
        Assert.False(w.Due(890000,67,2,0,-1,0,0));
    }

    [Fact]
    public void Stationary_handoffs_and_command_retries_do_not_postpone_90s_limit()
    {
        var w=new RescueWatch();
        for(int t=0;t<90000;t+=100)
        {
            Assert.False(w.Due(t,12,1,4,-1,0,0));
            w.Approach(t,12,15f+t%3*.1f);
        }
        Assert.True(w.Due(90000,12,1,4,-1,0,0));
    }

    [Fact]
    public void Second_tap_waits_for_stability_and_never_crosses_a_safety_boundary()
    {
        var s=new ManualIntervention();
        Assert.True(s.Start(Me,false));
        Assert.False(s.Ready(Me,true,true,100,request:true));
        Assert.True(s.ResumeRequested);
        Assert.True(s.Ready(Me,true,true,601));
        Assert.True(s.ResumeRequested);
        s.Reset();
        Assert.False(s.ResumeRequested);
        Assert.True(s.Start(Me,false));
        long time=2000;
        foreach(var interrupted in new[] { "party", "unsafe", "dead", "zone", "stale" })
        {
            s.KeepManual();
            Assert.False(s.Ready(Me,true,true,time,true));
            var next=interrupted switch
            {
                "zone" => Me with { Floor=Me.Floor+1 },
                "party" => Me with { Roster="new" },
                _ => Me
            };
            s.Ready(next,interrupted!="unsafe",interrupted!="dead",time+(interrupted=="stale"?751:100));
            Assert.False(s.ResumeRequested);
            s.Ready(Me,true,true,time+2000);
            Assert.False(s.ResumeRequested);
            time+=3000;
        }
    }
}
