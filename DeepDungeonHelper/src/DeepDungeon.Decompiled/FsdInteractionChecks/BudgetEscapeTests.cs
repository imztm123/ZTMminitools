#nullable enable
using System;
using System.Numerics;
using System.Reflection;
using System.Threading.Tasks;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using BossMod;
using MasterPlayer.MechanicRuntime;
using DeepDungeon.Fsd.Dalamud.Coord;
using K=BossMod.Components.GenericKnockback;
using Xunit;

namespace FsdInteractionChecks;

public sealed class BudgetEscapeTests
{
    private static readonly DateTime Zero=DateTime.UnixEpoch.AddDays(1);
    private static readonly EncounterHintState Normal=new([],default,AIHints.SpecialMode.Normal,default,default,
        false,float.MaxValue,0,0,0,0,false,default);

    private static NavigationRequest Request(int area,uint oid,Vector2 p,Vector2 center,
        ArenaBounds bounds,EncounterHazard[] hazards,KnockbackPrediction[] kb)
    {
        var b=oid==15643 ? new Vector3(-300.0077f,0,-300.0077f) : new Vector3(center.X,0,center.Y);
        var s=new EncounterPlanningSnapshot((ushort)area,23,oid,Zero,b,6,true,false,
            new WPos(center.X,center.Y),bounds,hazards,[],[],[]) {Knockbacks=kb,Hints=Normal};
        return new NavigationRequest(Zero,p,center,25,6,null,s){ PlayerId=42,
            Observation=new(p,default,Zero,NavigationMotion.Instant) };
    }

    private static EncounterHazard Circle(float x,float z,float radius,double at,bool persistent=false) =>
        new(new SDCircle(new(x,z),radius),at<0?default:Zero.AddSeconds(at),
            persistent?EncounterHazardKind.Persistent:EncounterHazardKind.Impact)
        {Geometry=new("Circle",x,z,OuterRadius:radius)};

    private static KnockbackPrediction Push(uint action,float x,float z,float distance,double at,double delay,double duration,bool wall=false)
        => new(new K.Knockback(new(x,z),distance,Zero.AddSeconds(at),kind:K.Kind.AwayFromOrigin,actionID:action),
                wall,false,.5f,0){Timing=new(delay,duration,action,0,true)};

    // These are observations, not fixed destinations. Only coordinates and
    // relative deadlines required to reconstruct the visible constraints.
    private static NavigationRequest Replay(int line)
    {
        switch (line)
        {
            // F70 Aeturna, simultaneous Shatter circles 0.5 s after the ring.
            case 22567:
            case 23473:
            case 17299:
            case 19068:
            case 20816:
            {
                var (p,at,xz)=line switch
                {
                    22567=>(new Vector2(-304.5f,-295f),5.905707,new Vector2[]{new(-287.00696f,-300.00763f),new(-307.51508f,-300.00763f),new(-300.00763f,-307.51508f),new(-300.00763f,-292.50018f)}),
                    23473=>(new Vector2(-299f,-318f),5.913356,new Vector2[]{new(-300.00763f,-287.00696f),new(-307.51508f,-300.00763f),new(-292.50018f,-300.00763f),new(-300.00763f,-307.51508f)}),
                    17299=>(new Vector2(-315f,-289f),5.965273,new Vector2[]{new(-300.00763f,-292.50018f),new(-292.50018f,-300.00763f),new(-300.00763f,-313.00833f),new(-307.51508f,-300.00763f)}),
                    19068=>(new Vector2(-317.5f,-300.5f),5.902951,new Vector2[]{new(-307.51508f,-300.00763f),new(-300.00763f,-292.50018f),new(-300.00763f,-313.00833f),new(-292.50018f,-300.00763f)}),
                    20816=>(new Vector2(-291.5f,-291.5f),5.948525,new Vector2[]{new(-300.00763f,-292.50018f),new(-300.00763f,-307.51508f),new(-313.00833f,-300.00763f),new(-292.50018f,-300.00763f)}),
                    _=>throw new ArgumentOutOfRangeException()
                };
                var zones=xz.Select(a=>Circle(a.X,a.Y,8,at+.5,true)).ToList();
                zones.Insert(0,new(new SDDonut(new(-300.0077f,-300.0077f),6,30),Zero.AddSeconds(at),EncounterHazardKind.Impact));
                return Request(1105,15643,p,new(-300,-300),new ArenaBoundsCircle(20),zones.ToArray(),[]);
            }
            case 15071:
            {
                WPos c=new(-600,-300);
                var a=Push(42128,-587.02985f,-292.50018f,21,4.805448,.533333333,.7);
                var b=Push(42128,-600,-315.02252f,21,7.423288,.533333333,.7);
                var d=Push(42128,-613.00073f,-292.50018f,21,9.989587,.533333333,.7);
                var zone=new SDKnockbackInCircleAwayFromOriginIntoDirection(c,a.Source.Origin,21,16.5f,
                    (b.Source.Origin-a.Source.Origin).Normalized(),15f.Degrees());
                return Request(1284,17931,new(-592.5616f,-298.4408f),new(-600,-300),
                    new ArenaBoundsCustom([new Polygon(c,16.777f,64)],MapResolution:.5f),
                    [new(zone,a.Source.Activation,EncounterHazardKind.Impact)],[a,b,d]);
            }
            case 10845:
            {
                var push=Push(43455,-300.00763f,-300.00763f,10,13.907881,.033333333,1);
                return Request(1282,18524,new(-299.996f,-292.005f),new(-300,-300),
                    new ArenaBoundsCustom([new Polygon(new(-300,-300),14.709f,72)]),
                    [new(new SDInvertedCircle(push.Source.Origin,4),push.Source.Activation,EncounterHazardKind.Impact)],[push]);
            }
            case 11876:
                return Request(1281,17933,new(-300.684f,-284.098f),new(-300,-300),
                    new ArenaBoundsCustom([new Polygon(new(-300,-300),19.5f,36)]),
                    [Circle(-289.41785f,-310.62793f,14,4.941433),Circle(-300.00763f,-315.02252f,14,4.941433),
                     Circle(-310.62793f,-289.41785f,14,4.941433)],[]);
            case 26255:
            case 27580:
            {
                WPos center=new(-600,-300);
                var zones=line==26255 ? new List<EncounterHazard>{
                    Circle(-597.0092f,-306.01968f,5,-1,true),
                    Circle(-600.0305f,-320.02747f,5,-1,true),
                    Circle(-592.5231f,-316.51788f,5,-1,true),
                    Circle(-586.02277f,-314.0154f,5,-1,true),
                    Circle(-586.51105f,-297.50516f,5,-1,true),
                    Circle(-583.52026f,-307.51508f,5,-1,true),
                    Circle(-580.0107f,-300.00763f,5,-1,true),
                    Circle(-616.51025f,-292.50018f,5,-1,true),
                    Circle(-620.01984f,-300.00763f,5,-1,true),
                    Circle(-614.00775f,-286.03036f,5,-1,true),
                    Circle(-597.528f,-286.51865f,5,-1,true),
                    Circle(-607.50745f,-283.5279f,5,-1,true),
                    Circle(-600.0305f,-280.0183f,5,-1,true),
                    Circle(-614.00775f,-314.0154f,5,-1,true),
                    Circle(-606.0121f,-297.01688f,5,-1,true),
                    Circle(-601.5869f,-313.98486f,5,1.512063,false),
                    Circle(-606.0121f,-317.52496f,5,3.516298,false),
                } : new List<EncounterHazard>{
                    Circle(-614.00775f,-286.03036f,5,-1,true),
                    Circle(-602.5025f,-313.52713f,5,-1,true),
                    Circle(-600.0305f,-320.02747f,5,-1,true),
                    Circle(-592.5231f,-316.51788f,5,-1,true),
                    Circle(-583.52026f,-307.51508f,5,-1,true),
                    Circle(-580.0107f,-300.00763f,5,-1,true),
                    Circle(-586.02277f,-314.0154f,5,-1,true),
                    Circle(-616.51025f,-292.50018f,5,-1,true),
                    Circle(-613.5195f,-302.5101f,5,-1,true),
                    Circle(-620.01984f,-300.00763f,5,-1,true),
                    Circle(-603.0213f,-294.0261f,5,-1,true),
                    Circle(-600.0305f,-280.0183f,5,-1,true),
                    Circle(-594.0185f,-303.02893f,5,-1,true),
                    Circle(-586.02277f,-286.03036f,5,-1,true),
                    Circle(-607.50745f,-283.5279f,5,-1,true),
                    Circle(-590.93616f,-308.49164f,5,0.324412,false),
                    Circle(-590.93616f,-308.49164f,5,2.329089,false),
                    Circle(-596.03265f,-311.02466f,5,4.298688,false),
                };
                var sectors=zones.Where(x=>x.Kind==EncounterHazardKind.Persistent)
                    .Select(x=>(ShapeDistance)new SDCone(center,20,
                        Angle.FromDirection(new WPos(x.Geometry!.OriginX,x.Geometry.OriginZ)-center),20f.Degrees())).ToList();
                sectors.Add(new SDInvertedCircle(center,5));
                var kb=Push(31467,-600,-300.00763f,15,line==26255?5.869971:5.981576,.9,line==26255?1:.75,true);
                zones.Add(new(new SDIntersection(sectors.ToArray()),kb.Source.Activation,EncounterHazardKind.Impact));
                return Request(1102,15645,line==26255 ? new(-606.0113f,-317.509f) : new(-599.9358f,-307.06445f),
                    new(-600,-300),new ArenaBoundsCircle(20),zones.ToArray(),[kb]);
            }
            default: throw new ArgumentOutOfRangeException(nameof(line));
        }
    }

    [Theory]
    [InlineData(22567)]
    [InlineData(23473)]
    [InlineData(17299)]
    [InlineData(19068)]
    [InlineData(20816)]
    [InlineData(15071)]
    [InlineData(10845)]
    [InlineData(11876)]
    [InlineData(26255)]
    [InlineData(27580)]
    public void Live_cases_are_safe_on_the_game_planner_grid(int line)
    {
        var q=Replay(line);
        var planner=new NavigationPlanner();
        planner.Plan(q,default);
        var grid=planner.CurrentTerrain;
        Assert.NotNull(grid);
        var noRoute=new EncounterRoute(23,Zero,EncounterRouteKind.NoRoute,[],1,0,9000,"hint-budget-exhausted");
        foreach (var route in new[]{noRoute,noRoute with {Kind=EncounterRouteKind.Ready,Reason="auto-sipp-escape-step"}})
        {
            var alt=BudgetEscape.Resolve(q,route,true,grid,default);
            Assert.Equal(BudgetEscape.Reason,alt.Reason);
            Assert.True(alt.Complete && !alt.AllowCorrection);
            Assert.InRange(alt.Expanded,1,12);
            var req=new EncounterRouteRequest(q.Encounter!,q.Now,q.PlayerId,q.Position,q.Goal,q.GoalRadius,q.Speed,default)
                {Observation=q.Observation,Grid=grid,Terrain=grid};
            var verdict=EncounterCandidateValidator.Evaluate(req,alt.Points,alt.Points[^1].Seconds);
            Assert.True(verdict.GeometryValid && verdict.Complete && !verdict.TimingUnresolved &&
                verdict.Violations==0 && verdict.Exposure<=0,verdict.ToString());
            var follower=new NavigationFollower();
            follower.Adopt(alt);
            var obs=q.Observation!.Value;
            var command=follower.Step(obs);
            Assert.True(NavigationPlanner.CanStart(alt,obs,command,q.Encounter,grid,q.Speed,.1,q.Encounter));
            Assert.True(BudgetEscape.Current(alt,q,obs with {At=Zero.AddMilliseconds(40)},q.Speed,q.Encounter,grid));
            Assert.False(BudgetEscape.Current(alt,q,obs with {At=Zero.AddMilliseconds(400)},q.Speed,q.Encounter,grid));
            Assert.False(BudgetEscape.Current(alt,q,obs,q.Speed,q.Encounter! with {Hazards=[]},grid));
            if(line==15071) Assert.Equal(3,alt.Points.Count(p=>p.GameDriven));
            if(q.Encounter!.BossOID==15643)
            {
                Assert.Equal(NavigationCommandKind.Move,command.Kind);
                var near=obs with {Position=command.Target+new Vector2(.09f,0)};
                var settled=BudgetEscape.Settle(q.Encounter,alt,near,new(NavigationCommandKind.Wait,near.Position),grid);
                Assert.Equal(NavigationCommandKind.Move,settled.Kind);
                Assert.Equal(command.Target,settled.Target);
                foreach(var h in q.Encounter.Hazards)
                    Assert.True(h.Shape.Distance(new(command.Target.X,command.Target.Y))>.64f);
            }
        }
    }

    [Fact]
    public void Leave_valid_or_out_of_scope_plans_alone()
    {
        var q=Replay(22567);
        var s=q.Encounter!;
        var risk=new EncounterRoute(23,Zero,EncounterRouteKind.Ready,[],1,0,9000,"risk");
        var good=risk with {PredictedHits=0};
        Assert.Same(good,BudgetEscape.Resolve(q,good,true,null,default));
        Assert.Same(risk,BudgetEscape.Resolve(q,risk,false,null,default));
        Assert.Same(risk,BudgetEscape.Resolve(q,risk,true,null,new CancellationToken(true)));
        Assert.Same(risk,BudgetEscape.Resolve(q with {Observation=q.Observation!.Value with {MovementLocked=true}},risk,true,null,default));
        Assert.Same(risk,BudgetEscape.Resolve(q with {Observation=q.Observation!.Value with {PendingDisplacement=true}},risk,true,null,default));
        foreach(var scene in new[]{s with {BossDead=true},s with {Territory=1290},s with {BossOID=0},
            s with {EncounterId=88},s with {Hazards=[Circle(-300,-300,40,.5)]},
            s with {CapturedAt=Zero.AddSeconds(-1)},s with {Hints=Normal with {KeepMoving=true}}})
            Assert.Same(risk,BudgetEscape.Resolve(q with {Encounter=scene},risk,true,null,default));
    }

    // Synthetic mixed-shape regression, distinct from the real cases above.
    [Theory]
    [InlineData(772,8785u)]
    [InlineData(1101,15770u)]
    [InlineData(1106,15640u)]
    [InlineData(1286,18910u)]
    [InlineData(1287,18508u)]
    [InlineData(1288,18525u)]
    public void Other_affected_profiles_keep_the_original_without_a_full_proof(int zone,uint oid)
    {
        WPos c=new(0,0);
        var rect=new EncounterHazard(new SDRect(c,default(Angle),14,14,2.5f),
            Zero.AddSeconds(2),EncounterHazardKind.Impact);
        var q=Request(zone,oid,new(.25f,8),default,new ArenaBoundsCircle(18.5f),
            [rect,Circle(-6,-5,5,2.7)],[]);
        var risk=new EncounterRoute(23,Zero,EncounterRouteKind.Ready,[],1,0,0,"auto-sipp-search");
        Assert.Same(risk,BudgetEscape.Resolve(q,risk,false,null,default));
        var alt=BudgetEscape.Resolve(q,risk,true,null,default);
        Assert.Equal(BudgetEscape.Reason,alt.Reason);
        var obs=q.Observation!.Value;
        Assert.True(BudgetEscape.Current(alt,q,obs,q.Speed,q.Encounter,null));
        Assert.False(BudgetEscape.Current(alt,q,obs,q.Speed,
            q.Encounter! with { Hazards=[rect,Circle(0,0,50,2.7)] },null));
        Assert.Same(risk,BudgetEscape.Resolve(q with { Encounter=q.Encounter! with
            { Hazards=[rect,Circle(0,0,50,2.7)] } },risk,true,null,default));
    }


    // The activation after landing cannot be settled by endpoint tests
    // on the pre-push position. Vary the width to exercise the search.
    private static NavigationRequest LandingLane(float halfWidth)
    {
        var push=Push(43455,0,0,10,3,.033333333,1);
        return Request(1282,18524,new(0,6),default,new ArenaBoundsCircle(14.7f),
            [new(new SDInvertedCircle(push.Source.Origin,4),push.Source.Activation,EncounterHazardKind.Impact),
             new(new SDRect(new(0,0),default(Angle),30,30,halfWidth),Zero.AddSeconds(4.2),EncounterHazardKind.Impact)],
            [push]);
    }


    [Theory]
    [InlineData(9f,13,32)]
    [InlineData(10f,13,32)]
    [InlineData(11f,33,64)]
    [InlineData(12f,33,64)]
    public void Use_the_next_candidates_when_a_post_push_hazard_blocks_the_first_twelve(float width,int min,int max)
    {
        var q=LandingLane(width);
        var planner=new NavigationPlanner();
        planner.Plan(q,default);
        var grid=planner.CurrentTerrain;
        var none=new EncounterRoute(23,Zero,EncounterRouteKind.NoRoute,[],1,0,0,"hint-budget-exhausted");
        var alt=BudgetEscape.ResolveMeasured(q,none,true,grid,default,out int simulations);
        Assert.Equal(BudgetEscape.Reason,alt.Reason);
        Assert.Equal(simulations,alt.Expanded);
        Assert.InRange(simulations,min,max);
        Assert.True(alt is {Complete:true, PredictedHits:0, Exposure:<=0});
        Assert.True(Math.Abs(alt.Points[^1].Position.X)>width+.6f);
        Assert.True(BudgetEscape.Current(alt,q,q.Observation!.Value with {At=Zero.AddMilliseconds(40)},q.Speed,q.Encounter,grid));
    }

    [Fact]
    public void Blocked_landing_is_bounded_and_neither_cancellation_nor_an_ordinary_safe_route_trigger_more_work()
    {
        var q=LandingLane(50);
        var none=new EncounterRoute(23,Zero,EncounterRouteKind.NoRoute,[],1,0,0,"hint-budget-exhausted");
        var safe=none with {Kind=EncounterRouteKind.Ready,PredictedHits=0,Exposure=0};
        Assert.Same(safe,BudgetEscape.ResolveMeasured(q,safe,true,null,default,out int skips));
        Assert.Equal(-1,skips);
        Assert.Same(none,BudgetEscape.ResolveMeasured(q,none,true,null,new CancellationToken(true),out int cancelled));
        Assert.Equal(-1,cancelled);
        Assert.Same(none,BudgetEscape.ResolveMeasured(q,none,true,null,default,out int used));
        Assert.Equal(64,BossSearchBudget.Total);
        Assert.Equal(BossSearchBudget.Total,used);
        Assert.Equal(Pt90MeteorRoute.TotalLimit,BossSearchBudget.Total);
    }

    // Simulate a geometry callback that takes longer than an entire render
    // frame. The primary follower must keep delivering its normal commands.
    private sealed class SlowGrid : INavigationGrid, IDisposable
    {
        internal readonly ManualResetEventSlim Entered=new();
        internal readonly ManualResetEventSlim Continue=new();
        public bool Fail;
        public int Width=>100;
        public int Height=>100;
        public (int x,int y) WorldToGrid(Vector3 v)=>((int)v.X+50,(int)v.Z+50);
        public Vector3 GridToWorld(int x,int y)=>new(x-50,0,y-50);
        public bool IsFree(int x,int y)=>true;
        public bool CanStand(Vector3 v)=>true;
        public bool CanTraverse(Vector3 a,Vector3 b)
        {
            Entered.Set();
            if(!Continue.Wait(5000)) throw new TimeoutException();
            if(Fail) throw new InvalidOperationException();
            return true;
        }
        public void Dispose()
        {
            Continue.Set();
            Entered.Dispose();
            Continue.Dispose();
        }
    }

    private static EncounterRoute InitialPlan(NavigationRequest q) =>
        new(23,Zero,EncounterRouteKind.Ready,
            [new(q.Position,0),new(q.Position-new Vector2(0,3),.5){CommandVelocity=new Vector2(0,-6)}],
            1,0,100,"auto-sipp-escape-step"){Complete=true,Timed=true,AllowCorrection=false};

    [Fact]
    public void The_primary_move_continues_while_the_optional_grid_is_blocked()
    {
        var q=LandingLane(9);
        var primary=InitialPlan(q);
        var follower=new NavigationFollower();
        var baseline=new NavigationFollower();
        baseline.Adopt(primary);
        follower.Adopt(primary);
        using var grid=new SlowGrid();
        using var extra=new BossRouteSupplement();
        Assert.True(extra.Start(3,1,q,primary,true,grid,primary));
        Assert.True(grid.Entered.Wait(4000));
        try
        {
            foreach(var ms in new[]{0,16,33,50,60,83})
            {
                var obs=q.Observation!.Value with {At=Zero.AddMilliseconds(ms), Position=q.Position-new Vector2(0,.006f*ms)};
                Assert.False(extra.TryTake(3,1,primary,out _,out _));
                Assert.True(extra.Pending);
                var expected=baseline.Step(obs);
                Assert.Equal(NavigationCommandKind.Move,expected.Kind);
                Assert.Equal(expected,follower.Step(obs));
            }
        }
        finally { grid.Continue.Set(); }
        BossRouteSupplement.Result result=default;
        Assert.True(SpinWait.SpinUntil(()=>extra.TryTake(3,1,primary,out _,out result),4000));
        Assert.NotNull(result.Route);
        Assert.InRange(result.Checks,13,BossSearchBudget.Total);
        Assert.False(extra.Pending);
    }

    [Theory]
    [InlineData("new-plan")]
    [InlineData("new-generation")]
    [InlineData("safe-replacement")]
    [InlineData("cancelled")]
    [InlineData("dropped-route")]
    [InlineData("fault")]
    public void Stale_or_failed_supplement_cannot_replace_the_active_route(string why)
    {
        var q=LandingLane(9);
        var primary=InitialPlan(q);
        var good=primary with {PredictedHits=0};
        using var grid=new SlowGrid{Fail=why=="fault"};
        using var extra=new BossRouteSupplement();
        Assert.False(extra.Start(3,1,q,primary,false,grid,null));
        Assert.False(extra.Start(3,1,q,good,true,grid,null));
        Assert.False(extra.Start(3,1,q,primary,true,grid,good));
        Assert.True(extra.Start(3,1,q,primary,true,grid,primary));
        Assert.True(grid.Entered.Wait(4000));
        if(why=="cancelled")extra.Cancel();
        Assert.False(extra.Start(4,1,q,primary,true,grid,primary));
        var active=why=="safe-replacement"?good:why=="dropped-route"?null:primary;
        grid.Continue.Set();
        bool applied=false;
        BossRouteSupplement.Result result=default;
        Assert.True(SpinWait.SpinUntil(()=>{
            applied=extra.TryTake(why=="new-plan"?4:3,why=="new-generation"?2:1,active,out _,out result);
            return !extra.Pending;
        },4000));
        Assert.Equal(why=="fault",applied);
        Assert.Null(result.Route);
        if(why=="fault") Assert.Equal("InvalidOperationException",result.Error);
    }

    [Fact]
    public void Late_handoff_after_new_attack_lock_or_displacement_is_not_safe()
    {
        var q=LandingLane(10);
        var risk=InitialPlan(q);
        var alt=BudgetEscape.Resolve(q,risk,true,null,default);
        Assert.Equal(BudgetEscape.Reason,alt.Reason);
        var obs=q.Observation!.Value with {At=Zero.AddMilliseconds(60)};
        Assert.True(BudgetEscape.Current(alt,q,obs,6,q.Encounter,null));
        Assert.False(BudgetEscape.Current(alt,q,obs with {MovementLocked=true},6,q.Encounter,null));
        Assert.False(BudgetEscape.Current(alt,q,obs with {ForcedMovement=true},6,q.Encounter,null));
        Assert.False(BudgetEscape.Current(alt,q,obs,1,q.Encounter,null));
        Assert.False(BudgetEscape.Current(alt,q,obs,6,q.Encounter! with {BossDead=true},null));
        var changed=q.Encounter!.Hazards.ToArray();
        changed[1]=changed[1] with { Shape=new SDRect(new(0,0),default(Angle),30,30,40) };
        Assert.False(BudgetEscape.Current(alt,q,obs,6,q.Encounter with {Hazards=changed},null));
    }
    // Exercise the real dispatch and handoff without attaching the game's
    // movement hooks, like HoardApproachTests. Hold a full simulator check
    // until after the normal planner has reported its result.
    [Theory]
    [InlineData(60,false,true)]
    [InlineData(60,true,false)]
    [InlineData(400,false,false)]
    public void Real_dispatch_does_not_hold_a_normal_plan_hostage(int elapsed,bool newAttack,bool use)
    {
        const BindingFlags Hidden=BindingFlags.Instance|BindingFlags.NonPublic;
        var type=typeof(NavigationSurface);
        var nav=(NavigationSurface)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(type);
        void Set(string n,object v)=>type.GetField(n,Hidden)!.SetValue(nav,v);
        object? Get(string n)=>type.GetField(n,Hidden)!.GetValue(nav);
        object Create(string n,params object?[] args)=>
            Activator.CreateInstance(type.GetNestedType(n,BindingFlags.NonPublic)!,args)!;
        var records=new List<string>();
        Set("_record",(Action<string,object>)((evt,_)=>records.Add(evt)));
        Set("_planSequence",3L);
        Set("_nextReplan",Zero.AddMilliseconds(100));
        Set("_remainingAtPoint",Array.Empty<float>());
        Set("_displayPath",new List<Vector3>());
        Set("_follower",new NavigationFollower());
        var q=LandingLane(9);
        var scene=q.Encounter!;
        Set("_observed",q.Observation!.Value);
        var none=new EncounterRoute(23,Zero,EncounterRouteKind.NoRoute,[],1,0,0,"hint-budget-exhausted");
        var diag=Create("PlannerDiagnostics","sipp","search",0,0,null,0d,0d,90,true,0);
        using var grid=new SlowGrid();
        var completion=Create("PlanCompletion",none,Zero,Zero.AddMilliseconds(16),16d,grid,Array.Empty<Vector3>(),diag,null);
        var ready=typeof(Task).GetMethod("FromResult")!.MakeGenericMethod(completion.GetType()).Invoke(null,[completion]);
        Set("_pendingPlan",Create("PendingPlan",3L,0,q,Vector2.Zero,new CancellationTokenSource(),ready));
        type.GetMethod("CompleteBackgroundPlan",Hidden)!.Invoke(nav,[Zero.AddMilliseconds(17),6f,scene,false,null,false]);
        Assert.False(nav.PlanningPending);
        Assert.Equal("coord-encounter-plan",Assert.Single(records));
        Assert.Equal("hint-budget-exhausted",Get("_failure"));
        using var work=Assert.IsType<BossRouteSupplement>(Get("_supplement"));
        Assert.True(grid.Entered.Wait(4000));
        var poll=type.GetMethod("CompleteSupplement",Hidden)!;
        poll.Invoke(nav,[Zero.AddMilliseconds(25),6f,scene]);
        Assert.True(work.Pending);
        Assert.Null(Get("_route"));
        grid.Continue.Set();
        if(newAttack)
        {
            var waves=scene.Hazards.ToArray();
            waves[1]=waves[1] with {Shape=new SDRect(new(0,0),default(Angle),30,30,40)};
            scene=scene with {Hazards=waves};
        }
        var now=Zero.AddMilliseconds(elapsed);
        Set("_observed",q.Observation.Value with {At=now});
        Assert.True(SpinWait.SpinUntil(()=>{
            poll.Invoke(nav,[now,6f,scene]);
            return !work.Pending;
        },4000));
        Assert.Equal(use,Get("_route") is EncounterRoute {Reason:BudgetEscape.Reason});
        Assert.Equal("coord-boss-supplement",records.Last());
        Assert.Equal(Zero.AddMilliseconds(100),Get("_nextReplan"));
    }

}
