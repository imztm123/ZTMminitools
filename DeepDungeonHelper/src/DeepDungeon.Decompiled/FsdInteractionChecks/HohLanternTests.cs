#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Dalamud.Coord;
using DeepDungeon.Fsd.Dalamud.Map;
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

    [Fact]
    public void HoH42_replay_skips_both_loaded_decoys_probes_room_13_then_transfers_to_live_actor()
    {
        var key = new FloorMapKey(2,5,773,2);
        FloorMap.Reset();
        try
        {
            var map=FloorMap.Get(key,42);
            Assert.NotNull(map);
            var grid=new NavBitmap(map!,key,[0,0,0,0,0,10,14,14,22,0,203,15,15,39,0,9,45,45,5,0,0,0,0,0,0]);
            Vector3 start=new(282.7f,0,259.5f);
            static Option At(ulong id, int room, float x, float z, uint arg) =>
                new(new(id,2009507,4,room,new(x,0,z)),arg,true,true,0);
            var a=At(1073742525,16,282.5829f,341.8852f,0x1E0502);
            var b=At(1073742527,17,354.366f,355.1756f,0x1D0502);
            var real=At(1073742530,13,403.5f,299.9f,0x502);
            var marked=grid.RoomAnchors.Where(r=>r.Room is 13 or 16 or 17)
                .Select(r=>new PassageSearchPoint(r.Room,r.Pos)).ToArray();
            Assert.Equal(3,marked.Length);
            using var sweep=new HohLanternSurvey(42,new(),true,(_,_)=>{});
            var visible=new List<PassageBeacon>{a.Beacon,b.Beacon};
            PassageGoal? Pick(long t,PassageGoal? prior=null) =>
                sweep.FindExit(visible,marked,grid.RoomAnchors,grid.PassageObservationPoints,
                    p=>Vector3.Distance(start,p),_=>true,prior,false,t,out _);
            sweep.Observe(Frame(1,a,b),grid,0);
            var probe=Pick(0);
            Assert.True(probe is { IsSearch:true, Room:13 });
            sweep.Observe(Frame(2,a,b),grid,100);
            Assert.Equal(probe,Pick(100,probe));
            Assert.False(sweep.ClearStep(new(start.X,start.Z),
                new(NavigationCommandKind.Move,new(a.Beacon.Position.X,a.Beacon.Position.Z))));
            var terrain=sweep.SafeTerrain(grid);
            Assert.Same(terrain,sweep.SafeTerrain(grid));
            Assert.False(terrain.CanStand(a.Beacon.Position));
            Assert.False(terrain.CanStand(b.Beacon.Position));
            Assert.NotNull(HohLanternSurvey.Plan(terrain,start,probe!.Value.Position,new(),default));
            visible.Add(real.Beacon);
            sweep.Observe(Frame(3,a,b,real),grid,200);
            Assert.True(Pick(200,probe) is {IsSearch:true});
            sweep.Observe(Frame(4,a,b,real),grid,300);
            var exit=Pick(300,probe);
            Assert.Equal(real.Beacon.ActorId,exit?.ActorId);
            var route=HohLanternSurvey.Plan(terrain,start,exit!.Value.Position,new(),default);
            Assert.NotNull(route);
            for (int i=1;i<route!.Points.Length;i++)
            {
                var p=route.Points[i-1];
                var q=route.Points[i];
                Assert.True(sweep.ClearStep(new(p.X,p.Z),new(NavigationCommandKind.Move,new(q.X,q.Z))));
            }
        }
        finally { FloorMap.Reset(); }
    }

    [Theory]
    [InlineData(0x1D0502)]
    [InlineData(0x1E0502)]
    [InlineData(0x1F0502)]
    public void Single_decoy_searches_unmarked_rooms_and_doors_then_stops_without_entering_it(int value)
    {
        var lamp=Near with {Arg=(uint)value};
        Map map=new();
        using var survey=new HohLanternSurvey(97,new(),true,(_,_)=>{});
        survey.Observe(Frame(1,lamp),map,0);
        var done=new HashSet<string>();
        PassageGoal? Pick(long t,out bool exhausted) =>
            survey.FindExit([lamp.Beacon],[],[(2,new(7,0,5)),(3,new(8,0,6))],
                [new(3,new(7,0,3),5)],p=>p.X,g=>!done.Contains(g.Key),null,false,t,out exhausted);
        var first=Pick(0,out _);
        Assert.True(first is { Room:2,IsSearch:true });
        survey.FailedProbe(first!.Value.Key);
        var second=Pick(100,out _);
        Assert.True(second is { Room:3,IsSearch:true,SearchDoor:0 });
        done.Add(second!.Value.Key);
        var door=Pick(200,out _);
        Assert.True(door is { IsSearch:true,SearchDoor:5 });
        done.Add(door!.Value.Key);
        Assert.Null(Pick(300,out var failed));
        Assert.False(failed);
        Assert.Null(Pick(3300,out failed));
        Assert.False(failed);
        survey.Observe(Frame(2,lamp),map,3400);
        Assert.Null(Pick(3400,out failed));
        Assert.True(failed);
        survey.Observe(Frame(3),map,3600);
        Assert.True(survey.Avoids(lamp.Beacon.ActorId));
        survey.Observe(Frame(4,lamp with {Beacon=lamp.Beacon with {State=1024}}),map,3700);
        Assert.False(survey.Avoiding);
    }

    [Fact]
    public void Untrusted_clients_require_a_local_transfer_and_unknown_or_pending_lamps_are_not_promoted()
    {
        Map map=new();
        var session=new HohLanternSession();
        using var survey=new HohLanternSurvey(42,session,false,(_,_)=>{});
        survey.Observe(Frame(1,Near),map,0);
        survey.Observe(Frame(2,Near),map,100);
        Assert.False(survey.Avoiding);
        session.Stepped(41,55,0x502,true,0,(_,_)=>{});
        session.Loaded(2,42,180,(_,_)=>{});
        var waiting=Far with { Beacon=Far.Beacon with {State=16} };
        var unknown=Lamp(3,0,8,null);
        survey.Observe(Frame(3,Near,waiting,unknown),map,200);
        survey.Observe(Frame(4,Near,waiting,unknown),map,300);
        Assert.True(survey.Avoids(1));
        PassageGoal? Pick(bool party) => survey.FindExit([Near.Beacon,waiting.Beacon,unknown.Beacon],
            [],[(2,new Vector3(8,0,8))],null,p=>p.Length(),_=>true,
            new PassageGoal(1,waiting.Beacon.Position,2),party,300,out _);
        Assert.True(Pick(false) is {IsSearch:true});
        Assert.True(Pick(true) is {ActorId:2});
    }

    [Fact]
    public void Blocked_straight_route_detours_and_command_corrections_cannot_cut_the_trigger()
    {
        Map map=new();
        var risk=Lamp(1,6,0,0x1D0502);
        using var survey=new HohLanternSurvey(42,new(),true,(_,_)=>{});
        survey.Observe(Frame(1,risk,Far),map,0);
        var terrain=survey.SafeTerrain(map);
        Assert.False(terrain.CanTraverse(Vector3.Zero,Far.Beacon.Position));
        var route=HohLanternSurvey.Plan(terrain,Vector3.Zero,Far.Beacon.Position,new(),default);
        Assert.NotNull(route);
        Assert.True(route!.Length>12);
        Assert.True(survey.ClearStep(new(6,1),new(NavigationCommandKind.Move,new(6,4))));
        Assert.False(survey.ClearStep(new(6,1),new(NavigationCommandKind.Move,new(6,-4))));
        Assert.False(survey.ClearStep(new(0,0),new NavigationCommand(NavigationCommandKind.Move,new(9,4)) {Correction=new(6,0)}));
        survey.Observe(Frame(2,risk with { Beacon=risk.Beacon with {State=1024} },Far),map,100);
        Assert.Same(map,survey.SafeTerrain(map));
        Assert.False(terrain.CanTraverse(Vector3.Zero,Far.Beacon.Position));
    }

    [Theory]
    [InlineData(4,770,259.6996f,307.137f,321.3753f,334.3307f,295.0535f,358.6997f,
        new int[]{0,0,0,0,0,10,14,30,6,0,203,47,15,7,0,9,45,45,5,0,0,0,0,0,0})]
    [InlineData(97,785,281.6307f,257.962f,196.4953f,300.2192f,281.8259f,281.5206f,
        new int[]{0,0,0,0,0,10,46,14,6,0,43,47,15,7,0,25,205,13,5,0,0,0,0,0,0})]
    public void Existing_floor_routes_still_reach_the_exit_after_a_false_event(int floor,int territory,
        float startX,float startZ,float exitX,float exitZ,float decoyX,float decoyZ,int[] flags)
    {
        FloorMap.Reset();
        try
        {
            var key=new FloorMapKey(2,(floor-1)/10+1,(uint)territory,2);
            var map=FloorMap.Get(key,(byte)floor);
            Assert.NotNull(map);
            var grid=new NavBitmap(map!,key,flags.Select(x=>(ushort)x).ToArray());
            var left=Lamp(45,startX,startZ,0x1D0502,1024);
            var risk=Lamp(46,decoyX,decoyZ,0x1E0502);
            var real=Lamp(47,exitX,exitZ,0x502);
            using var survey=new HohLanternSurvey((byte)floor,new(),true,(_,_)=>{});
            survey.Observe(Frame(1,left,risk,real),grid,0);
            survey.Observe(Frame(2,left,risk,real),grid,100);
            var destination=survey.FindExit([left.Beacon,risk.Beacon,real.Beacon],[],grid.RoomAnchors,
                grid.PassageObservationPoints,p=>Vector3.Distance(left.Beacon.Position,p),_=>true,null,false,100,out _);
            Assert.Equal(47UL,destination?.ActorId);
            Assert.NotNull(HohLanternSurvey.Plan(survey.SafeTerrain(grid),left.Beacon.Position,
                destination!.Value.Position,new(),default));
        }
        finally { FloorMap.Reset(); }
    }

    // 110308246.zip, session 025624, floor 23. This log contains positions
    // and state 4 but no arg, so test a verified candidate and counterexamples.
    private static NavBitmap Wide23()
    {
        var key=new FloorMapKey(2,3,772,2);
        var map=FloorMap.Get(key,23);
        Assert.NotNull(map);
        return new NavBitmap(map!,key,[0,0,0,0,0,42,14,14,6,0,43,15,15,7,0,201,13,13,21,0,0,0,0,0,0]);
    }

    [Fact]
    public void HoH23_outlying_lamp_is_in_a_reachable_cell_and_must_still_be_verified()
    {
        FloorMap.Reset();
        try
        {
            var grid=Wide23();
            var dist=new RoomSitePlanner.RoomDistanceEstimator(grid.RoomAnchors,(_,_)=>null);
            var real=Lamp(1073760588,238.3026f,278.0772f,0x502);
            var risk=Lamp(1073760585,232.7881f,231.4039f,0x1D0502);
            Vector3 at=real.Beacon.Position, from=new(274.3f,0,301.9f);
            Assert.Empty(grid.PassageObservationPoints);
            Assert.Equal(12,grid.RoomAnchors.Count);
            Assert.Equal(-1,dist.RoomOf(at));
            Assert.InRange(grid.RoomAnchors.Min(x=>Vector3.Distance(at,x.Pos)),31.27f,31.28f);
            using var survey=new HohLanternSurvey(23,new(),true,(_,_)=>{});
            survey.Observe(Frame(1,risk,real),grid,100);
            Assert.True(survey.WideHall);
            var room=survey.Locate(real.Beacon.BaseId,at,-1,grid.RoomAnchors);
            Assert.Equal(10,room);
            Assert.Equal(-1,survey.Locate(0,at,-1,grid.RoomAnchors));
            Assert.Equal(-1,survey.Locate(2009507,new(1945,0,-999),-1,grid.RoomAnchors));
            Assert.Equal(-1,survey.Locate(2009507,at,-1,grid.RoomAnchors.Where(x=>x.Room!=10).ToList()));
            Assert.Equal(7,survey.Locate(2009507,at,7,grid.RoomAnchors));
            PassageGoal? Pick(int id,ushort state=4) => survey.FindExit(
                [risk.Beacon with {Room=5},real.Beacon with {Room=id,State=state}],[],grid.RoomAnchors,[],
                q=>Vector3.Distance(q,from),_=>true,null,false,200,out _);
            Assert.True(Pick(room) is {IsSearch:true}); // one sample
            survey.Observe(Frame(2,risk,real),grid,200);
            Assert.True(Pick(-1) is {IsSearch:true}); // old 30 m cut-off
            var selected=Pick(room);
            Assert.Equal(real.Beacon.ActorId,selected?.ActorId);
            Assert.Equal(at,selected!.Value.Position);
            Assert.True(Pick(room,16) is {IsSearch:true});
            Assert.True(Pick(room,1024) is {IsSearch:true});
            foreach(var p in new[]{from,new Vector3(216.203f,0,354.167f),new Vector3(384.1f,0,351.7f)})
            {
                var way=HohLanternSurvey.Plan(survey.SafeTerrain(grid),p,at,new(),default);
                Assert.NotNull(way);
                Assert.True(HohLanternPolicy.Trigger.HasArrived(way!.Points[^1],at));
            }
            // Deloading can permit a stand-off observation but never a transfer.
            survey.Observe(Frame(3,risk),grid,300);
            var probe=survey.FindExit([risk.Beacon],[],grid.RoomAnchors,[],q=>Vector3.Distance(from,q),
                _=>true,null,false,300,out _);
            Assert.True(probe is {IsSearch:true,Room:10,SearchDoor:<0});
            Assert.True(Vector3.Distance(probe!.Value.Position,at)>5);
            survey.Observe(Frame(4,risk,real),grid,400);
            Assert.True(Pick(room) is {IsSearch:true});
            survey.Observe(Frame(5,risk,real),grid,500);
            Assert.Equal(real.Beacon.ActorId,Pick(room)?.ActorId);
            var unknown=real with {Arg=null};
            survey.Observe(Frame(6,risk,unknown),grid,600);
            survey.Observe(Frame(7,risk,unknown),grid,700);
            Assert.True(Pick(room) is {IsSearch:true});
        }
        finally { FloorMap.Reset(); }
    }

    [Fact]
    public void HoH23_sweeps_corners_once_then_waits_for_a_fresh_scan_or_picks_a_new_live_lamp()
    {
        FloorMap.Reset();
        try
        {
            var grid=Wide23();
            var risk=Lamp(1073760585,232.7881f,231.4039f,0x1F0502);
            Vector3 start=new(384.1f,0,351.7f);
            var visited=grid.RoomAnchors.Select(r=>new PassageGoal(r.Room,r.Pos).Key).ToHashSet();
            using var survey=new HohLanternSurvey(23,new(),true,(_,_)=>{});
            survey.Observe(Frame(1,risk),grid,0);
            PassageGoal? Find(long now,out bool exhausted) => survey.FindExit([risk.Beacon],
                [],grid.RoomAnchors,[],q=>Vector3.Distance(start,q),g=>!visited.Contains(g.Key),null,false,now,out exhausted);
            int extra=0;
            while(Find(100,out var exhausted) is { } g)
            {
                Assert.False(exhausted);
                Assert.True(g.IsSearch && g.SearchDoor<0 && g.ActorId==0);
                Assert.True(survey.SafeTerrain(grid).CanStand(g.Position));
                Assert.True(visited.Add(g.Key));
                Assert.InRange(++extra,1,4*grid.RoomAnchors.Count);
            }
            Assert.True(extra>0);
            Assert.Null(Find(3200,out var blocked));
            Assert.False(blocked);
            survey.Observe(Frame(2,risk),grid,3310);
            Assert.Null(Find(3310,out blocked));
            Assert.True(blocked);
            var far=Lamp(77,384,354,0x502);
            survey.Observe(Frame(3,risk,far),grid,3400);
            survey.Observe(Frame(4,risk,far),grid,3500);
            var target=survey.FindExit([risk.Beacon,far.Beacon with { Room=18 }],[],grid.RoomAnchors,
                [],q=>Vector3.Distance(start,q),g=>!visited.Contains(g.Key),null,false,3500,out blocked);
            Assert.Equal(77ul,target?.ActorId);
            Assert.False(blocked);
        }
        finally {FloorMap.Reset();}
    }

}
