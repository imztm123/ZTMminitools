#nullable enable
using System;
using System.Numerics;
using DeepDungeon.Fsd.Dalamud.moveHelper;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;
using Xunit;

namespace FsdInteractionChecks;

public sealed class EntranceNavigationTests
{
    private sealed class Probe(string name) : IRouteDriver, ITerminalGround, IFlightRouteDriver
    {
        public string Name=>name;
        public bool Ready {get;set;}=true;
        public bool Busy {get;set;}
        internal bool Reject;
        internal int Starts,Stops;
        internal Vector3 Goal;
        internal Vector3? Override;
        internal bool Flew;
        internal int Projections;
        public FlightMesh FlightAvailability {get;set;}=FlightMesh.Ready;
        internal RouteState Status=RouteState.Moving;
        public bool Start(Vector3 target,bool fly)
        {
            Starts++;
            Flew|=fly;
            Goal=target;
            return Busy=!Reject;
        }
        public bool Stop(){Stops++; Busy=false; return true;}
        public RouteState Poll(out int left)
        {
            if(Status==RouteState.Idle)Busy=false;
            left=1;
            return Status;
        }
        public Vector3? Nearest(Vector3 point,float x,float y){Projections++;return Override??point;}
    }

    private readonly Probe _primary=new("Navex"), _secondary=new("vnavmesh"), _direct=new("Direct");
    private readonly NavigationRouter _router;
    private readonly EntranceNavigation _nav;
    private long _time;
    private readonly EntranceRoute _eo;
    private static readonly Vector3 Toll=new(40.03f,24.02158f,-668.0062f);
    public EntranceNavigationTests()
    {
        _router=new(_primary,_secondary,_direct,()=>_time,_=>{});
        _nav=new(_router);
        Assert.True(EntranceRoute.TryGet(3,out _eo));
    }

    private EntrancePath Tick(long time,Vector3? player=null)
    {
        _time=time;
        _router.Tick();
        var response=_nav.Tick(time,_eo,player??Toll,null,null);
        Assert.Equal(0,_direct.Starts);
        Assert.False(_primary.Flew||_secondary.Flew);
        return response;
    }

    [Theory]
    [InlineData(1u,178.63f,10.56841f,-68.17419f)]
    [InlineData(2u,88.21228f,4.155371f,-583.3372f)]
    [InlineData(3u,40.03f,24.02158f,-668.0062f)]
    [InlineData(4u,380.5142f,87.20631f,-687.2511f)]
    public void From_actual_crystal_to_live_npc_uses_ground_mesh_only(uint area,float x,float y,float z)
    {
        Assert.True(EntranceRoute.TryGet(area,out var route));
        var state=new EntranceRouteState();
        Vector3 crystal=new(x,y,z);
        EntranceStep Step(uint zone,Vector3 pos,Vector3? npc=null) =>
            state.Next(_time,route,zone,true,false,false,false,false,pos,npc,false,false);
        Assert.Equal(EntranceStep.Crystal,Step(132,default));
        _time=15000;
        Assert.Equal(EntranceStep.Load,Step(route.Zone,crystal));
        _time+=1300;
        Assert.Equal(EntranceStep.Navigate,Step(route.Zone,crystal));
        Assert.Equal(EntrancePath.Walking,_nav.Tick(_time,route,crystal,null,null));
        Assert.True(EntranceRoute.Near(_primary.Goal,route.Origin));
        var dest=_primary.Goal;
        float distance=Vector3.Distance(crystal,dest);
        for(int i=1;i<=Math.Ceiling(distance/4f);i++)
        {
            _time+=1000;
            _router.Tick();
            var player=Vector3.Lerp(crystal,dest,Math.Min(1,i*4f/distance));
            var observed=Vector3.Distance(player,route.Origin)<75?(Vector3?)route.Origin:null;
            var step=Step(route.Zone,player,observed);
            if(step==EntranceStep.Verify)
            {
                _nav.Cancel();
                _time+=500;
                Assert.Equal(EntranceStep.Ready,Step(route.Zone,player,observed));
                break;
            }
            Assert.Equal(EntranceStep.Navigate,step);
            Assert.Equal(EntrancePath.Walking,_nav.Tick(_time,route,player,observed,null));
        }
        Assert.True(state.HandedOff);
        Assert.Equal(1,_primary.Starts);
        Assert.Equal(1,_primary.Stops);
        Assert.False(_primary.Flew);
        Assert.Equal(0,_secondary.Starts+_direct.Starts);
    }

    [Fact]
    public void Active_long_walk_may_detour_and_does_not_timeout_when_moving()
    {
        Assert.Equal(EntrancePath.Walking,Tick(0));
        for(int i=1;i<=310;i++) Assert.Equal(EntrancePath.Walking,Tick(i*1000,Toll+new Vector3(i*2,0,MathF.Sin(i)*4)));
        Assert.Equal(1,_primary.Starts);
        Assert.Equal(0,_secondary.Starts);
        Assert.True(EntranceRouteState.TravelTimeoutMs>_time);
        Assert.True(TeamLobby.LobbyTimeout(true,true).TotalMilliseconds>_time);
        Assert.Equal(TimeSpan.FromMinutes(3),TeamLobby.LobbyTimeout(false,true));
        Assert.Equal(TimeSpan.FromMinutes(3),TeamLobby.LobbyTimeout(true,false));
    }

    [Fact]
    public void No_mesh_waits_then_stops_and_never_uses_direct()
    {
        _primary.Ready=_secondary.Ready=false;
        for(int t=0;t<60000;t+=500) Assert.Equal(EntrancePath.Loading,Tick(t));
        Assert.Equal(EntrancePath.Failed,Tick(60000));
        Assert.Equal(0,_primary.Starts+_secondary.Starts);
    }

    [Fact]
    public void Mesh_only_installation_becomes_ready_after_loading()
    {
        _primary.Ready=_secondary.Ready=false;
        Tick(0);
        _secondary.Ready=true;
        Assert.Equal(EntrancePath.Walking,Tick(1500));
        Assert.Equal("vnavmesh",_nav.Provider);
        Assert.Equal(0,_primary.Starts);
        _nav.Cancel();
        Assert.Equal(1,_secondary.Stops);
        Assert.False(_router.Active);
    }

    [Theory]
    [InlineData((int)RouteState.Failed)]
    [InlineData((int)RouteState.Idle)]
    [InlineData((int)RouteState.Moving)]
    [InlineData((int)RouteState.Planning)]
    public void Switches_provider_only_after_releasing_a_failed_or_stuck_plan(int state)
    {
        var status=(RouteState)state;
        _primary.Status=status;
        Assert.Equal(EntrancePath.Walking,Tick(0));
        long deadline=status==RouteState.Planning ? 12100 : status==RouteState.Moving ? 6100 : 1000;
        Assert.Equal(EntrancePath.Retrying,Tick(deadline));
        Assert.False(_primary.Busy);
        Assert.Equal(0,_secondary.Starts);
        Assert.Equal(EntrancePath.Walking,Tick(deadline+1000));
        Assert.Equal(1,_secondary.Starts);
        Assert.Equal(1,_primary.Starts);
        Assert.Equal("vnavmesh",_nav.Provider);
    }

    [Fact]
    public void Rejected_plans_have_bounded_retries()
    {
        _primary.Reject=_secondary.Reject=true;
        for(int i=0;i<5;i++)Assert.Equal(EntrancePath.Retrying,Tick(i*1000));
        Assert.Equal(EntrancePath.Failed,Tick(5000));
        Assert.Equal(3,_primary.Starts);
        Assert.Equal(3,_secondary.Starts);
    }

    [Fact]
    public void Rejects_malformed_positions_and_does_not_follow_an_unrelated_floor()
    {
        Assert.Equal(EntrancePath.Failed,Tick(0,new(float.NaN,0,0)));
        Assert.Equal(0,_primary.Starts);
        _primary.Override=_eo.Origin+Vector3.UnitY*30;
        Assert.Equal(EntrancePath.Retrying,Tick(1000));
        Assert.Equal("bad-projection",_nav.Reason);
        Assert.Equal(0,_primary.Starts);
        Assert.Equal(EntrancePath.Walking,Tick(2000));
        Assert.True(EntranceRoute.Near(_secondary.Goal,_eo.Origin));
    }

    [Fact]
    public void Single_provider_retries_a_different_approach_then_releases_on_cancel()
    {
        _secondary.Ready=false;
        _primary.Reject=true;
        Assert.Equal(EntrancePath.Retrying,Tick(0));
        var first=_primary.Goal;
        _primary.Reject=false;
        Assert.Equal(EntrancePath.Walking,Tick(1500));
        Assert.NotEqual(first,_primary.Goal);
        Assert.True(EntranceRoute.Near(_primary.Goal,_eo.Origin));
        _nav.Cancel();
        Assert.False(_router.Active);
        Assert.Equal(1,_primary.Stops);
        Assert.Equal(0,_nav.Request);
        Assert.Equal(0,_direct.Starts);
    }

    [Fact]
    public void Foreign_route_is_not_cancelled_on_pause_or_shutdown()
    {
        _secondary.Busy=true;
        Assert.Equal(EntrancePath.Busy,Tick(0));
        _nav.Cancel();
        Assert.Equal(0,_secondary.Stops+_primary.Starts);
        _secondary.Busy=false;
        Tick(1000);
        _router.Stop();
        Assert.True(_router.StartProjected(_eo.Origin,_secondary));
        _nav.Cancel();
        Assert.True(_router.Active);
        Assert.Equal(0,_secondary.Stops);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Flight_request_is_forwarded_to_navex_and_vnavmesh(bool primaryAvailable)
    {
        _primary.Ready=primaryAvailable;
        _time=0;
        _router.Tick();
        EntrancePath response=_nav.Tick(_time,_eo,Toll,null,null,fly:true);
        Assert.Equal(EntrancePath.Walking,response);
        Assert.True(primaryAvailable ? _primary.Flew : _secondary.Flew);
        Assert.False(primaryAvailable ? _secondary.Flew : _primary.Flew);
        Assert.Equal(0,_direct.Starts);
        _nav.Cancel();
    }

    [Fact]
    public void Navex_modes_and_actual_flight_signals_are_distinct()
    {
        Assert.Equal(1,NavexDriver.NavigationMode(false));
        Assert.Equal(2,NavexDriver.NavigationMode(true));
        Assert.Equal(FlightMesh.Ready,NavexDriver.FlightState(true,true));
        Assert.Equal(FlightMesh.Loading,NavexDriver.FlightState(true,false));
        Assert.Equal(FlightMesh.Unavailable,NavexDriver.FlightState(false,true));
        Assert.Equal(FlightMesh.Unavailable,NavexDriver.FlightState(true,null));
        Assert.Equal(FlightMesh.Unavailable,NavexDriver.FlightState(null,true));
        Assert.False(EntranceFlight.WantsFlight(75f));
        Assert.True(EntranceFlight.WantsFlight(75.01f));
        Assert.False(EntranceFlight.WantsFlight(float.NaN));
    }

    [Fact]
    public void Flight_uses_secondary_without_ground_projection_if_primary_cannot_fly()
    {
        _primary.FlightAvailability=FlightMesh.Unavailable;
        _secondary.Override=Vector3.One;
        Assert.Equal(FlightMesh.Ready,_nav.CheckFlight());
        Assert.Equal(EntrancePath.Walking,_nav.Tick(0,_eo,Toll,null,null,true));
        Assert.Equal("vnavmesh",_nav.Provider);
        Assert.True(_secondary.Flew);
        Assert.Equal(0,_primary.Starts+_secondary.Projections+_direct.Starts);
        Assert.Equal(_eo.ApproachPoint(null,null),_secondary.Goal);
        _time=500;
        _router.Tick();
        _nav.Tick(500,_eo,Toll+Vector3.UnitY*4,null,null,true);
        Assert.Equal(4,_nav.Travelled);
    }

    [Fact]
    public void Flight_load_or_mount_wait_has_a_deadline_and_does_not_repeat_mount()
    {
        var f=new EntranceFlight();
        Assert.Equal(FlightStart.Wait,f.Evaluate(0,FlightMesh.Loading,true,false));
        Assert.Equal(FlightStart.Walk,f.Evaluate(15000,FlightMesh.Loading,true,false));
        f=new EntranceFlight();
        Assert.Equal(FlightStart.Mount,f.Evaluate(0,FlightMesh.Ready,true,false));
        Assert.Equal(FlightStart.Wait,f.Evaluate(5000,FlightMesh.Ready,true,false));
        Assert.Equal(FlightStart.Fly,f.Evaluate(6000,FlightMesh.Ready,true,true));
        Assert.Equal(FlightStart.Walk,new EntranceFlight().Evaluate(0,FlightMesh.Ready,false,true));
        Assert.Equal(FlightStart.Walk,new EntranceFlight().Evaluate(0,FlightMesh.Unavailable,true,false));
        var timeout=new EntranceFlight();
        timeout.Evaluate(10,FlightMesh.Ready,true,false);
        Assert.Equal(FlightStart.Walk,timeout.Evaluate(11000,FlightMesh.Ready,true,false));
    }

    [Fact]
    public void Declined_air_routes_end_in_a_new_ground_route_and_never_direct()
    {
        _primary.Reject=_secondary.Reject=true;
        Assert.Equal(EntrancePath.Retrying,_nav.Tick(0,_eo,Toll,null,null,true));
        Assert.Equal(EntrancePath.Failed,_nav.Tick(1001,_eo,Toll,null,null,true));
        Assert.True(_primary.Flew&&_secondary.Flew);
        _nav.Cancel();
        _primary.Reject=_secondary.Reject=false;
        Assert.Equal(EntrancePath.Walking,_nav.Tick(2000,_eo,Toll,null,null,false));
        Assert.Equal(1,_primary.Projections+_secondary.Projections);
        Assert.Equal(0,_direct.Starts);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Actual_mor_dhona_legs_use_two_ground_routes_and_only_khatun_can_finish(bool useNavex)
    {
        _primary.Ready=useNavex;
        _secondary.Ready=!useNavex;
        var provider=useNavex?_primary:_secondary;
        var start=new Vector3(40.03f,20.29f,-660.18f);
        Assert.True(OrthosEntranceTransfer.AtHub(_eo,156,start));
        Assert.False(OrthosEntranceTransfer.AtHub(_eo,153,start));
        var guide=OrthosEntranceTransfer.Guide;
        Assert.Equal(EntrancePath.Walking,_nav.Tick(0,guide,start,null,null));
        Assert.InRange(Vector3.Distance(provider.Goal,new(18.7781f,20.58435f,-665.0729f)),0,.01f);
        Assert.False(_eo.MatchesNpc(guide.Npc,guide.Origin));
        _nav.Cancel();
        var exit=OrthosEntranceTransfer.Exit;
        Assert.False(OrthosEntranceTransfer.AtHub(_eo,156,exit));
        Assert.False(EntranceRoute.Near(exit,_eo.Origin));
        Assert.Equal(EntrancePath.Walking,_nav.Tick(3000,_eo,exit,_eo.Origin,null));
        Assert.True(EntranceRoute.Near(provider.Goal,_eo.Origin));
        Assert.False(provider.Flew);
        Assert.Equal(2,provider.Starts);
        Assert.Equal(0,_direct.Starts);
    }

    [Fact]
    public void Shuttle_requires_exact_live_text_identity_map_and_distance()
    {
        const string text="要前往八剑士前庭吗？";
        var g=OrthosEntranceTransfer.Guide;
        bool Match(string value,ulong actor=2,uint npc=1044509,uint zone=156,float offset=2)=>
            OrthosEntranceTransfer.Match(text,value,2,actor,npc,zone,g.Origin+Vector3.UnitX*offset,g.Origin);
        Assert.True(Match(text));
        Assert.False(Match("确定要删除该存档吗？"));
        Assert.False(Match(text+" 其他"));
        Assert.False(Match(text,3));
        Assert.False(Match(text,npc:1044504));
        Assert.False(Match(text,zone:153));
        Assert.False(Match(text,offset:9));
    }

    [Theory]
    [InlineData(1u)]
    [InlineData(2u)]
    [InlineData(3u)]
    [InlineData(4u)]
    public void Last_step_in_the_arrival_gap_uses_the_mesh_and_stops_for_the_real_npc(uint area)
    {
        Assert.True(EntranceRoute.TryGet(area, out var r));
        var state = new EntranceRouteState();
        var player = r.Origin + Vector3.UnitX * 5.45f;
        EntranceStep Step(long t) => state.Next(_time = t, r, r.Zone, true, false,
            false, false, false, player, r.Origin, false, false);
        Step(0);
        Assert.Equal(EntranceStep.Navigate, Step(1200));
        Assert.Equal(EntrancePath.Walking, _nav.Tick(_time, r, player, r.Origin, r.Facing));
        Assert.True(EntranceRoute.AtInteractionDistance(_primary.Goal, r.Origin));
        player -= Vector3.UnitX * 0.2f;
        Assert.Equal(EntranceStep.Verify, Step(1350));
        _nav.Cancel();
        Assert.Equal(EntranceStep.Ready, Step(1750));
        Assert.Equal(1, _primary.Starts);
        Assert.Equal(1, _primary.Stops);
        Assert.False(_primary.Flew);
        Assert.Equal(0, _direct.Starts);
    }

    [Theory]
    [InlineData("closer")]
    [InlineData("regroup")]
    [InlineData("target-changed")]
    [InlineData("timeout")]
    public void Unanswered_entry_gets_one_bounded_ground_approach(string end)
    {
        var r = _eo;
        var retry = new EntranceNpcRetry();
        var p = r.Origin + Vector3.UnitX * 5f;
        retry.Sent(12, 0);
        retry.Sent(12, 1000);
        Assert.True(retry.Begin(12, 2000, 5, true));
        Assert.Null(retry.Advance(_time=2000, 12, p, r.Origin, r.Facing, r, _nav, true));
        Assert.Equal(1, _primary.Starts);
        Assert.False(_primary.Flew);
        Assert.Equal(0, _direct.Starts);
        if (end=="closer") p -= Vector3.UnitX;
        _time = end=="timeout" ? 7000 : 2100;
        Assert.Equal(end, retry.Advance(_time, end=="target-changed" ? 13u : 12u, p,
            r.Origin, r.Facing, r, _nav, end!="regroup"));
        _nav.Cancel();
        retry.Finish();
        Assert.Equal(1, _primary.Stops);
        Assert.Equal(0, _secondary.Starts);
        Assert.Equal(0, _direct.Starts);
    }

    [Fact]
    public void Missing_mesh_expires_without_flight_direct_movement_or_rearming()
    {
        var retry = new EntranceNpcRetry();
        var p = _eo.Origin + Vector3.UnitX*5;
        _primary.Ready = _secondary.Ready = false;
        retry.Sent(11, 0);
        retry.Sent(11, 1000);
        Assert.True(retry.Begin(11, 2000, 5, true));
        for (_time=2000; _time<7000; _time+=100)
            Assert.Null(retry.Advance(_time,11,p,_eo.Origin,_eo.Facing,_eo,_nav,true));
        Assert.Equal("timeout",retry.Advance(_time,11,p,_eo.Origin,_eo.Facing,_eo,_nav,true));
        Assert.Equal(0,_direct.Starts+_primary.Starts+_secondary.Starts);
        _nav.Cancel();
        retry.Finish();
        Assert.False(retry.Begin(11,8000,5,true));
    }

    [Theory]
    [InlineData(1u, false)]
    [InlineData(2u, false)]
    [InlineData(3u, false)]
    [InlineData(4u, false)]
    [InlineData(1u, true)]
    public void Close_range_recovery_must_actually_reposition(uint area, bool front)
    {
        Assert.True(EntranceRoute.TryGet(area, out var route));
        var npc = route.Origin;
        var goal = route.ApproachPoint(npc, route.Facing);
        var pos = front ? goal : 2 * npc - goal;
        var retry = new EntranceNpcRetry();
        for (int i = 0; i < 3; i++) retry.Sent(42, 1000*i);
        Assert.True(retry.Begin(42, 3000, Vector3.Distance(npc, pos), true));
        Assert.Null(retry.Advance(_time=3000, 42, pos, npc, route.Facing, route, _nav, true));
        Assert.Equal(1, _primary.Starts);
        Assert.Equal(0, _direct.Starts);
        Assert.False(_primary.Flew);
        Assert.True(Vector3.Distance(_primary.Goal, pos) > 1);
        Assert.True(EntranceRoute.Near(npc, _primary.Goal));
        Assert.Equal("repositioned", retry.Advance(3900, 42, _primary.Goal, npc, route.Facing, route, _nav, true));
        _nav.Cancel();
        retry.Finish();
        Assert.Equal(3, retry.TotalAttempts);
        Assert.Equal(0, retry.Attempts);
    }


    [Theory]
    [InlineData(1u, 2.6760628f, 1.8561207f)]
    [InlineData(2u, 2.6760628f, 1.90f)]
    public void Return_from_grip_does_not_stop_after_a_small_nudge(uint area,float before,float after)
    {
        Assert.True(EntranceRoute.TryGet(area,out var route));
        var target=route.Origin;
        var unit=Vector3.Normalize(route.ApproachPoint(target,route.Facing)-target);
        var retry=new EntranceNpcRetry();
        for(int i=0;i<3;i++)retry.Sent(123,1000*i);
        Assert.True(retry.Begin(123,3000,before,true));
        string? Step(long t,float dist)=>retry.Advance(_time=t,123,target+unit*dist,target,route.Facing,route,_nav,true);
        Assert.Null(Step(3000,before));
        Assert.True(Vector3.Distance(_primary.Goal,route.ApproachPoint(target,route.Facing))<.05f);
        Assert.Null(Step(3100,2.54f));
        Assert.Equal("repositioned",Step(3350,after));
        Assert.Equal(1,_primary.Starts);
        Assert.Equal(0,_direct.Starts);
        Assert.False(_primary.Flew);
        _nav.Cancel();
        retry.Finish();
        retry.ClearAttempts();
        Assert.False(retry.Walking);
        Assert.Equal(0,retry.TotalAttempts);
    }

}
