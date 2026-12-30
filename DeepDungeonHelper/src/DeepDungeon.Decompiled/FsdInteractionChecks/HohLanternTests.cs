#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Dalamud.Coord;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using MasterPlayer.MechanicRuntime;
using Xunit;
using Option = DeepDungeon.Fsd.Core.HohLanternPolicy.Option;

namespace FsdInteractionChecks;

public sealed class HohLanternTests
{
    private static Option Lamp(ulong id,float x,float z,uint? arg,ushort state=4) =>
        new(new(id,2009507,state,1,new(x,0,z)),arg,true,true,MathF.Sqrt(x*x+z*z));
    private static readonly Option Near=Lamp(1,3,4,0x1D0502);
    private static readonly Option Far=Lamp(2,12,0,0x502);
    private static readonly PassageGoal Original=new(1,Near.Beacon.Position,1);

    private sealed class Map(bool closed=false) : INavigationGrid
    {
        public int Width=>100;
        public int Height=>100;
        public Vector3 GridToWorld(int x,int y)=> new((x-20)*.25f,0,(y-20)*.25f);
        public (int x,int y) WorldToGrid(Vector3 v)=>((int)(v.X*4)+20,(int)(v.Z*4)+20);
        public bool IsFree(int x,int y)=>(uint)x<Width&&(uint)y<Height&&CanStand(GridToWorld(x,y));
        public bool CanStand(Vector3 v)=>!closed||v.X<9;
        public bool CanTraverse(Vector3 a,Vector3 b)=>CanStand(a)&&CanStand(b);
    }

    private static FloorObjectEvidenceSnapshot Frame(int n,params Option[] lamps)=>
        new(true,n,n,DateTime.UnixEpoch.AddMilliseconds(n*100),Vector3.Zero,30,[],[],[],
            lamps.Select(l=>new FloorObjectEvidence(1,l.Beacon.ActorId,1,l.Beacon.BaseId,l.Beacon.Position,false,
                "EventObj",0,l.Beacon.State){LanternArg=l.Arg}).ToArray());

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void MultipleLampsMayRankBeforeAnyFalseEvent(int count)
    {
        var choices = new[]{Near,Far,Lamp(3,-4,7,0x1E0502),Lamp(4,0,6,0x1F0502)}.Take(count).ToArray();
        Assert.Equal(2UL,HohLanternPolicy.Predict(choices,1));
        Assert.Equal(2UL,HohLanternPolicy.Predict(choices.Reverse().ToArray(),1));
        Assert.Equal(0UL,HohLanternPolicy.Predict(choices,0));
        Assert.Equal(0UL,HohLanternPolicy.Predict(choices,222));
    }

    [Fact]
    public void AnyUncertaintyLeavesTheOriginalPolicyInCharge()
    {
        foreach(var candidates in new Option[][] {
            [Near], [Far], [Near,Far with {Stable=false}], [Near,Far with {Eligible=false}],
            [Near,Far with {Arg=null}],[Near,Far with {Arg=0x505}],[Near,Far with {Arg=0x1D0502}],
            [Near with {Arg=0x502},Far],[Near,Far,Lamp(3,-5,7,0)],
            [Near,Far with {OriginalCost=float.PositiveInfinity}],
            [Near,Lamp(2,6,8,0x502,16)],[Near,Lamp(2,6,8,0x502,1024)],
            [Near,Far with { Beacon=Far.Beacon with {BaseId=2007188} }],
            [Near,Far with { Beacon=Far.Beacon with {ActorId=1} }] })
            Assert.Equal(0UL,HohLanternPolicy.Predict(candidates,1));
        Assert.Equal(2UL,HohLanternPolicy.Predict([Near,Far,Lamp(3,0,8,0x502,1024)],1));
        foreach (uint area in new uint[]{1,2,3,4})
        for(int floor=1;floor<=200;floor++)
            Assert.Equal(area==2 && floor<100 && floor%10!=0,HohLanternPolicy.Applies(area,floor));
    }

    [Theory]
    [InlineData(true,false,false,false,false,2UL)]
    [InlineData(false,false,false,false,false,1UL)]
    [InlineData(true,true,false,false,false,1UL)]
    [InlineData(true,false,true,false,false,1UL)]
    [InlineData(true,false,false,true,false,1UL)]
    [InlineData(true,false,false,false,true,1UL)]
    public async Task NeverDelayOrReplaceCommittedCombatPartyOrUnreachable(bool enabled,bool committed,bool combat,
        bool waiting,bool closed,ulong expected)
    {
        var log = new List<string>();
        using var survey=new HohLanternSurvey(97,new(),enabled,(name,_)=>log.Add(name));
        Map map=new(closed);
        Option[] lamps=[Near,Far];
        var first=Frame(1,lamps);
        var second=Frame(2,lamps);
        survey.Observe(first,map,0);
        Assert.False(survey.Stable(2));
        survey.Observe(first,map,50);
        Assert.False(survey.Stable(2));
        Assert.True(survey.Observe(second,map,100));
        Assert.True(survey.Stable(2));
        PassageGoal Pick(long t)=>survey.Choose(Original,lamps,Vector3.Zero,committed,combat,waiting,t);
        Assert.Equal(Original,Pick(100));
        if (!committed && !combat && !waiting)
        {
            for (int n=0;n<400;n++)
            {
                if (survey.Observe(second,map,110+n*4))break;
                await Task.Delay(3);
            }
        }
        Assert.Equal(expected,Pick(1800).ActorId);
        int samples=log.Count;
        for(int i=0;i<200;i++) Assert.Equal(expected,Pick(1801+i).ActorId);
        Assert.Equal(samples,log.Count);
        if (expected==2)
        {
            Assert.True(survey.IsPreferred(2));
            Assert.False(survey.AllowsStep(Vector2.Zero,new(NavigationCommandKind.Move,new(6,8)),2));
            Assert.Equal(1UL,Pick(2002).ActorId);
            Assert.Contains("hoh-lantern-fallback",log);
        }
        survey.Observe(Frame(3,Near),map,2400);
        Assert.False(survey.Stable(2));
        Assert.False(survey.IsPreferred(2));
    }

    [Fact]
    public void RejectAnyLegThroughTheOtherTriggerButKeepAnUnobstructedExit()
    {
        Vector3[] legs=[Vector3.Zero,new(6,0,8),Far.Beacon.Position];
        Assert.False(HohLanternSurvey.SafePath(new Map(),new(legs,20),Vector3.Zero,[Near,Far],2));
        Assert.True(HohLanternPolicy.Clear(Vector2.Zero,new(12,0),[Near,Far],2));
        Assert.False(HohLanternPolicy.Clear(Vector2.Zero,new(12,0),[Lamp(3,6,0,0x1F0502),Far],2));
        Assert.True(HohLanternPolicy.Clear(Vector2.Zero,new(12,0),[Lamp(3,6,0,0x1F0502,1024),Far],2));
    }

    [Fact]
    public void RepeatedFramesDoNotValidateAStaleOrChangedLamp()
    {
        var m = new Map();
        using var s=new HohLanternSurvey(4,new(),true,(_,_)=>{});
        s.Observe(Frame(1,Near,Far),m,0);
        s.Observe(Frame(2,Near,Far with {Arg=0}),m,100);
        Assert.False(s.Stable(2));
        s.Observe(Frame(3,Near,Far),m,200);
        Assert.False(s.Stable(2));
        s.Observe(Frame(4,Near,Far),m,300);
        Assert.True(s.Stable(2));
        s.Observe(Frame(5,Near,Far) with {Available=false},m,400);
        Assert.False(s.Stable(2));
        s.Observe(Frame(6,Near,Far),m,500);
        Assert.False(s.Stable(2));
    }

    [Fact]
    public void CounterexampleDisablesRankingAndTransitionsRequireMatchingEvidence()
    {
        var log=new List<string>();
        void Record(string name, object data)=>log.Add(name);
        var session=new HohLanternSession();
        session.Stepped(4,1,0x502,true,200,Record);
        session.Stepped(4,1,0x502,true,300,Record);
        Assert.Single(log);
        session.False(4,1,0x502,Record);
        Assert.True(session.Counterexample);
        session.Loaded(2,5,800,Record);
        Assert.Equal(2,log.Count);
        var second=new HohLanternSession();
        second.Stepped(15,1,0x1D0502,true,0,Record);
        second.Loaded(2,0,300,Record);
        Assert.False(second.Counterexample);
        second.Loaded(2,16,900,Record);
        Assert.True(second.Counterexample);
        var ordinary=new HohLanternSession();
        ordinary.Stepped(95,7,0x1D0502,true,0,Record);
        ordinary.False(95,7,0x1D0502,Record);
        ordinary.Stepped(95,8,0x502,true,500,Record);
        ordinary.Loaded(2,96,1300,Record);
        Assert.False(ordinary.Counterexample);
        ordinary.Stepped(97,9,0x1F0502,true,1600,Record);
        ordinary.Forget();
        ordinary.Loaded(2,98,1800,Record);
        Assert.False(ordinary.Counterexample);
    }

    [Theory]
    [InlineData(false, 2, 5, 1000, 0x502, false)]
    [InlineData(true, 2, 6, 1000, 0x502, false)]
    [InlineData(true, 2, 5, 30000, 0x502, false)]
    [InlineData(true, 2, 5, 1000, 0x402, false)]
    [InlineData(true, 1, 5, 1000, 0x502, false)]
    [InlineData(true, 2, 5, 1000, 0x502, true)]
    public void Transfer_evidence_is_local_to_the_session(bool stable, uint area, byte floor, long ms, uint arg, bool confirmed)
    {
        var session = new HohLanternSession();
        session.Stepped(4, 12, arg, stable, 50, (_,_)=>{});
        session.Loaded(area, floor, ms+50, (_,_)=>{});
        Assert.Equal(confirmed, session.ExitConfirmed);
        session.Forget();
        Assert.False(session.ExitConfirmed);
        Assert.False(new HohLanternSession().ExitConfirmed);
    }

    [Fact]
    public async Task Initially_sampling_client_can_rank_two_lamps_after_a_local_transfer_and_still_fall_back()
    {
        var session = new HohLanternSession();
        void Record(string _, object data) { }
        session.Stepped(96, 42, 0x502, true, 100, Record);
        session.Loaded(2, 97, 1100, Record);
        using var survey = new HohLanternSurvey(97,session,false,Record);
        Map map = new(false);
        Option[] lamps = [Near,Far];
        survey.Observe(Frame(1,lamps),map,1200);
        var second = Frame(2,lamps);
        survey.Observe(second,map,1300);
        PassageGoal Pick(long t) => survey.Choose(Original,lamps,Vector3.Zero,false,false,false,t);
        Assert.Equal(Original,Pick(1300));
        for (int i=0; i<400; ++i)
        {
            if (survey.Observe(second,map,1310+i*4)) break;
            await Task.Delay(3);
        }
        Assert.Equal(2UL,Pick(3100).ActorId);
        session.Stepped(97,2,0x502,true,3200,Record);
        session.False(97,2,0x502,Record);
        Assert.True(session.Counterexample);
        Assert.Equal(Original,Pick(3300));
    }
}
