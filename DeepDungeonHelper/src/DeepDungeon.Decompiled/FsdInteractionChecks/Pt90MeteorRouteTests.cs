#nullable enable
using System.Numerics;
using System.Reflection;
using BossMod;
using DeepDungeon.Fsd.Dalamud.Coord;
using MasterPlayer.MechanicRuntime;
using K=BossMod.Components.GenericKnockback;
using Xunit;

namespace FsdInteractionChecks;

public sealed class Pt90MeteorRouteTests
{
    private static readonly DateTime Zero=DateTime.UnixEpoch.AddHours(1);
    private static readonly Vector2 Start=new(-289.00122f,-298.49774f);
    private static readonly WPos Center=new(-300,-300);
    private static readonly Angle Axis=45f.Degrees();
    private static readonly ArenaBoundsSquare Arena=new(20f,Axis);
    // Log 070825, first seen and activation relative to request 511.
    private static readonly (double Seen,double At,Vector2[] Points)[] Waves=[
        (-4.121879,-1.185146,[new(-294.36182f,-316.97565f),new(-322.65204f,-300.00763f),new(-294.36182f,-283.0396f),new(-311.32983f,-300.00763f),new(-283.0396f,-294.36182f),new(-300.00763f,-311.32983f)]),
        (-2.138104,0.814701,[new(-300.00763f,-300.00763f),new(-311.32983f,-288.71594f),new(-288.71594f,-288.71594f),new(-294.36182f,-294.36182f),new(-305.68396f,-305.68396f),new(-305.68396f,-316.97565f),new(-277.39374f,-300.00763f)]),
        (-0.124068,2.823321,[new(-283.0396f,-305.68396f),new(-300.00763f,-277.39374f),new(-305.68396f,-294.36182f),new(-316.97565f,-305.68396f),new(-311.32983f,-311.32983f),new(-294.36182f,-305.68396f)]),
        (1.933438,4.855942,[new(-300.00763f,-300.00763f),new(-305.68396f,-283.0396f),new(-316.97565f,-294.36182f),new(-300.00763f,-288.71594f),new(-288.71594f,-300.00763f),new(-288.71594f,-311.32983f),new(-300.00763f,-322.65204f)])
    ];

    private static EncounterPlanningSnapshot Scene(double at,float angle=45,bool meteors=true,bool immune=false)
    {
        var zones=new List<EncounterHazard>();
        if (meteors)
            foreach(var wave in Waves)
                if (wave.Seen<=at && wave.At>=at)
                    foreach(var p in wave.Points)
                        zones.Add(new(new SDCircle(new(p.X,p.Y),6),Zero.AddSeconds(wave.At),EncounterHazardKind.Impact));
        var push=new K.Knockback(new(-314.16803f,-314.16803f),30,Zero.AddSeconds(4.9626581),
            direction:angle.Degrees(),kind:K.Kind.DirForward,actionID:44266);
        object boxed=new KnockbackPrediction(push,false,false,.5f,0)
            { Timing=new(.766666667,1,44266,0,true) };
        typeof(KnockbackPrediction).GetProperty("UnsafeLanding",BindingFlags.NonPublic|BindingFlags.Instance)!
            .SetValue(boxed,new SDInvertedRect(Center,Axis.ToDirection(),19,19,19));
        return new(1289,1073749948,18677,Zero.AddSeconds(at),new(-314.1421f,0,-314.1421f),4.5f,true,false,
            Center,Arena,zones.ToArray(),[],[],[]){Knockbacks=immune || at<0?[]:[(KnockbackPrediction)boxed]};
    }

    private static BossCastWindows.Frame Frame(EncounterPlanningSnapshot s,int gen=1) =>
        new(s,gen,44266,s.EncounterId,Zero.AddSeconds(4.96),0,[],[],false);

    [Fact]
    public void Waiting_510_is_unsafe_even_before_the_last_wave()
    {
        var s=Scene(0);
        Assert.Equal(13,s.Hazards.Length);
        var request=new EncounterRouteRequest(s,Zero,1,Start,Start,0,6,default);
        var unsafeWait=EncounterCandidateValidator.Evaluate(request,[new(Start,0),new(Start,7.05)],7.05);
        Assert.False(unsafeWait.GeometryValid);
        Assert.Equal(6,Scene(-4).Hazards.Length);
        Assert.Equal(13,Scene(1.94).Hazards.Length);
        Assert.True(!Scene(-.1).Knockbacks.Any());
    }

    private static NavigationObservation Observe(Vector2 pos,double t) => new(pos,default,Zero.AddSeconds(t),NavigationMotion.Instant);
    private static NavigationCommand Wait(Vector2 p) => new(NavigationCommandKind.Wait,p);

    [Theory]
    [InlineData(6f,6f,60,0.1)]
    [InlineData(13.8f,13.8f,60,0.1)]
    [InlineData(6f,13.8f,30,0.1)]
    [InlineData(6f,6f,24,0.08)]
    public void Actual_commands_clear_visible_impacts_and_land_inside_the_inner_square(float initial,float speed,int fps,double startup)
    {
        var plan=new Pt90MeteorRoute();
        var from=Start;
        bool moved=false;
        double first=99;
        float clearance=99;
        var dir=Axis.ToDirection();
        var push=new Vector2(dir.X,dir.Z)*30;
        var prior=from;
        var old=new EncounterRoute(1073749948,Zero.AddSeconds(-.1),EncounterRouteKind.Ready,
            [new(Start,0),new(Start,5.335)],0,0,0,"waiting-seg");
        for(int tick=0;tick<4.962658*fps;tick++)
        {
            double t=(double)tick/fps;
            var s=Scene(t);
            var obs=Observe(from,t) with {Velocity=(from-prior)*fps};
            var next=plan.Select(Frame(s),obs,1,moved?speed:initial,null,Wait(from),old,0);
            prior=from;
            if (next is { Kind:NavigationCommandKind.Move } cmd)
            {
                Assert.Null(cmd.Correction);
                first=Math.Min(first,t);
                if (t+1e-7>=startup)
                {
                    var delta=cmd.Target-from;
                    from+=Vector2.Normalize(delta)*MathF.Min(delta.Length(),speed/fps);
                    moved=true;
                }
            }
            foreach (var w in Waves)
            {
                if (w.At<t || w.At>=t+1d/fps) continue;
                var at=Vector2.Lerp(prior,from,(float)((w.At-t)*fps));
                foreach(var c in w.Points)clearance=Math.Min(clearance,Vector2.Distance(c,at)-6);
            }
            Assert.True(plan.Checked<=12);
        }
        Assert.Equal(0d,first);
        Assert.True(moved && Vector2.Distance(Start,from)>19);
        Assert.True(clearance>=.59f,$"min={clearance}, stop={from}");
        foreach (var p in new[]{from,from+push})
            Assert.True(new ArenaBoundsSquare(19,Axis).Contains(new WPos(p.X,p.Y)-Center),$"stop={from}, point={p}");
    }

    [Fact]
    public void Available_safe_original_or_displacement_is_not_overridden()
    {
        var plan=new Pt90MeteorRoute();
        var s=Scene(0);
        var o=Observe(Start,0);
        var move=new NavigationCommand(NavigationCommandKind.Move,new(-304.94974f,-316.26346f));
        Assert.Null(plan.Select(Frame(s),o,1,6,null,move,null,0));
        Assert.Equal("normal-safe",plan.Reason);
        foreach (var bad in new[]{o with {ForcedMovement=true},o with {MovementLocked=true},
            o with {PendingDisplacement=true},o with {At=Zero.AddSeconds(.5)}})
            Assert.Null(plan.Select(Frame(s),bad,1,6,null,Wait(Start),null,0));
        foreach (var scene in new[]{s with {BossDead=true}, s with {BossOID=15772},s with {Territory=1290},
            s with {Knockbacks=[]}, s with {Knockbacks=[s.Knockbacks[0] with {PathDependentImmunityStatus=3054}]}})
            Assert.Null(plan.Select(Frame(scene),o,1,6,null,Wait(Start),null,0));
        Assert.Null(plan.Select(Frame(s) with {Resolved=true},o,1,6,null,Wait(Start),null,0));
        Assert.Null(plan.Select(Frame(Scene(4.7)),Observe(Start,4.7),1,6,null,Wait(Start),null,0));
        Assert.Null(plan.Stop);
    }

    [Theory]
    [InlineData(45)]
    [InlineData(135)]
    [InlineData(225)]
    [InlineData(315)]
    public void Rotation_and_next_cast_rebuild_the_destination(float degrees)
    {
        var plan=new Pt90MeteorRoute();
        var s=Scene(0,degrees,false);
        Vector2 p=new(-300,-300);
        var cmd=plan.Select(Frame(s),Observe(p,0),1,6,null,Wait(p),null,0);
        Assert.True(cmd is {Kind:NavigationCommandKind.Move});
        Assert.True(plan.Landing!=null);
        var direction=degrees.Degrees().ToDirection();
        var landing=cmd.Value.Target+30*new Vector2(direction.X,direction.Z);
        Assert.True(Vector2.Distance(landing,plan.Landing!.Value)<.01);
        Assert.True(new ArenaBoundsSquare(19,Axis).Contains(new WPos(landing.X,landing.Y)-Center));
        var next=Scene(.2f,degrees+180,false);
        Assert.NotNull(plan.Select(Frame(next,2),Observe(p,.2),1,6,null,Wait(p),null,0));
        Assert.True(Vector2.Distance(plan.Stop!.Value,cmd.Value.Target)>20);
    }

    [Fact]
    public void Newly_seen_rectangles_or_no_solution_invalidate_the_previous_stop()
    {
        var plan=new Pt90MeteorRoute();
        var s=Scene(0,45,false);
        var cmd=plan.Select(Frame(s),Observe(Start,0),1,6,null,Wait(Start),null,0);
        Assert.NotNull(cmd);
        var hit=plan.Landing!.Value;
        var stripe=new EncounterHazard(new SDRect(new(hit.X,hit.Y),Axis.ToDirection(),50,50,5),Zero.AddSeconds(6.95),EncounterHazardKind.Impact);
        var next=Scene(.1,45,false) with {Hazards=[stripe]};
        var changed=plan.Select(Frame(next),Observe(Start,.1),1,6,null,Wait(Start),null,0);
        Assert.NotNull(changed);
        Assert.True(stripe.Shape.Distance(new WPos(plan.Landing!.Value.X,plan.Landing.Value.Y))>.59);
        next=next with { Hazards=[new(new SDCircle(Center,50),Zero.AddSeconds(2),EncounterHazardKind.Impact)] };
        Assert.Null(plan.Select(Frame(next),Observe(Start,.1),1,6,null,Wait(Start),null,0));
        Assert.Null(plan.Stop);
    }


    [Fact]
    public void Delayed_departure_slow_start_and_failed_handoff_are_not_assumed_safe()
    {
        var s=Scene(0);
        var plan=new Pt90MeteorRoute();
        var late=Observe(Start,0);
        var direct=new NavigationCommand(NavigationCommandKind.Move,new(-304.94974f,-316.26346f));
        plan.Select(Frame(s),late,1,6,null,direct,null,0,.4);
        Assert.NotEqual("normal-safe",plan.Reason);
        plan.Select(Frame(s),late with {Motion=new NavigationMotion(20)},1,6,null,direct,null,0);
        Assert.NotEqual("normal-safe",plan.Reason);
        Assert.Null(plan.Select(Frame(s),late,1,2,null,Wait(Start),null,0));
        var windows=new BossCastWindows();
        windows.Observe(s,44267,1,3,0,[],[]);
        Assert.Null(windows.Current);
        windows.Observe(s,44266,1,4.9f,0,[],[]);
        Assert.NotNull(windows.Current);
        windows.Effect(s.EncounterId,44266,Zero.AddSeconds(4.96));
        Assert.Null(windows.Current);
        Assert.False(BossCastWindows.Matches(4,99,s));
        Assert.False(BossCastWindows.Matches(2,90,s));
        Assert.False(BossCastWindows.Matches(4,90,s with {BossDead=true}));
    }


    [Fact]
    public void A_short_valid_planned_wait_can_finish_but_a_game_driven_leg_is_not_an_escape()
    {
        var s=Scene(0,45,false);
        var plan=new Pt90MeteorRoute();
        Vector2 before=new(-304.94974f,-316.26346f);
        var normal=new EncounterRoute(s.EncounterId,Zero,EncounterRouteKind.Ready,
            [new(Start,0),new(Start,.1),new(before,4.4)],0,0,0,"ready");
        var obs=Observe(Start,0);
        Assert.Null(plan.Select(Frame(s),obs,1,6,null,Wait(Start),normal,0));
        Assert.Equal("normal-timed",plan.Reason);
        var forced=normal with { Points=[new(Start,0),new(Start,.1),new(before,4.4){GameDriven=true}] };
        Assert.True(plan.Select(Frame(s),obs,1,6,null,Wait(Start),forced,0)
            is {Kind:NavigationCommandKind.Move,Correction:null});
    }


    // CN 1.0.5.4. Local session 210259, plans 555/558 and the fourth
    // push. All three returned no-safe-path after twelve checks.
    [Theory]
    [InlineData(0,-307.21133f,-290.687f,2.618086,1.0)]
    [InlineData(1,-307.21133f,-290.687f,2.33288,1.0)]
    [InlineData(2,-310.9054f,-287.1544f,2.336398,0.5)]
    public void Late_meteors_do_not_consume_the_entire_budget_before_testing_a_safe_lane(int sample,float x,float z,double hit,double duration)
    {
        EncounterHazard[] circles=sample switch
        {
            0=>[new(new SDCircle(new(-300.00763f,-300.00763f),6f),Zero.AddSeconds(0.9631115),EncounterHazardKind.Impact),
                new(new SDCircle(new(-305.68396f,-283.0396f),6f),Zero.AddSeconds(0.9631115),EncounterHazardKind.Impact),
                new(new SDCircle(new(-300.00763f,-288.71594f),6f),Zero.AddSeconds(0.9631115),EncounterHazardKind.Impact),
                new(new SDCircle(new(-316.97565f,-305.68396f),6f),Zero.AddSeconds(0.9631115),EncounterHazardKind.Impact),
                new(new SDCircle(new(-288.71594f,-300.00763f),6f),Zero.AddSeconds(0.9631115),EncounterHazardKind.Impact),
                new(new SDCircle(new(-305.68396f,-316.97565f),6f),Zero.AddSeconds(0.9631115),EncounterHazardKind.Impact),
                new(new SDCircle(new(-277.39374f,-300.00763f),6f),Zero.AddSeconds(0.9631115),EncounterHazardKind.Impact),
                new(new SDCircle(new(-300.00763f,-277.39374f),6f),Zero.AddSeconds(2.9597812),EncounterHazardKind.Impact),
                new(new SDCircle(new(-311.32983f,-288.71594f),6f),Zero.AddSeconds(2.9597812),EncounterHazardKind.Impact),
                new(new SDCircle(new(-311.32983f,-300.00763f),6f),Zero.AddSeconds(2.9597812),EncounterHazardKind.Impact),
                new(new SDCircle(new(-300.00763f,-311.32983f),6f),Zero.AddSeconds(2.9597812),EncounterHazardKind.Impact),
                new(new SDCircle(new(-283.0396f,-305.68396f),6f),Zero.AddSeconds(2.9597812),EncounterHazardKind.Impact),
                new(new SDCircle(new(-294.36182f,-316.97565f),6f),Zero.AddSeconds(2.9597812),EncounterHazardKind.Impact)],
            1=>[new(new SDCircle(new(-300.00763f,-300.00763f),6f),Zero.AddSeconds(0.6779053),EncounterHazardKind.Impact),
                new(new SDCircle(new(-305.68396f,-283.0396f),6f),Zero.AddSeconds(0.6779053),EncounterHazardKind.Impact),
                new(new SDCircle(new(-300.00763f,-288.71594f),6f),Zero.AddSeconds(0.6779053),EncounterHazardKind.Impact),
                new(new SDCircle(new(-316.97565f,-305.68396f),6f),Zero.AddSeconds(0.6779053),EncounterHazardKind.Impact),
                new(new SDCircle(new(-288.71594f,-300.00763f),6f),Zero.AddSeconds(0.6779053),EncounterHazardKind.Impact),
                new(new SDCircle(new(-305.68396f,-316.97565f),6f),Zero.AddSeconds(0.6779053),EncounterHazardKind.Impact),
                new(new SDCircle(new(-277.39374f,-300.00763f),6f),Zero.AddSeconds(0.6779053),EncounterHazardKind.Impact),
                new(new SDCircle(new(-300.00763f,-277.39374f),6f),Zero.AddSeconds(2.674575),EncounterHazardKind.Impact),
                new(new SDCircle(new(-311.32983f,-288.71594f),6f),Zero.AddSeconds(2.674575),EncounterHazardKind.Impact),
                new(new SDCircle(new(-311.32983f,-300.00763f),6f),Zero.AddSeconds(2.674575),EncounterHazardKind.Impact),
                new(new SDCircle(new(-300.00763f,-311.32983f),6f),Zero.AddSeconds(2.674575),EncounterHazardKind.Impact),
                new(new SDCircle(new(-283.0396f,-305.68396f),6f),Zero.AddSeconds(2.674575),EncounterHazardKind.Impact),
                new(new SDCircle(new(-294.36182f,-316.97565f),6f),Zero.AddSeconds(2.674575),EncounterHazardKind.Impact)],
            2=>[new(new SDCircle(new(-277.39374f,-300.00763f),6f),Zero.AddSeconds(0.9193352),EncounterHazardKind.Impact),
                new(new SDCircle(new(-305.68396f,-283.0396f),6f),Zero.AddSeconds(0.9193352),EncounterHazardKind.Impact),
                new(new SDCircle(new(-300.00763f,-288.71594f),6f),Zero.AddSeconds(0.9193352),EncounterHazardKind.Impact),
                new(new SDCircle(new(-316.97565f,-305.68396f),6f),Zero.AddSeconds(0.9193352),EncounterHazardKind.Impact),
                new(new SDCircle(new(-288.71594f,-300.00763f),6f),Zero.AddSeconds(0.9193352),EncounterHazardKind.Impact),
                new(new SDCircle(new(-305.68396f,-316.97565f),6f),Zero.AddSeconds(0.9193352),EncounterHazardKind.Impact),
                new(new SDCircle(new(-300.00763f,-277.39374f),6f),Zero.AddSeconds(2.9149712),EncounterHazardKind.Impact),
                new(new SDCircle(new(-311.32983f,-288.71594f),6f),Zero.AddSeconds(2.9911014),EncounterHazardKind.Impact),
                new(new SDCircle(new(-311.32983f,-300.00763f),6f),Zero.AddSeconds(2.9911014),EncounterHazardKind.Impact),
                new(new SDCircle(new(-300.00763f,-311.32983f),6f),Zero.AddSeconds(2.9911014),EncounterHazardKind.Impact),
                new(new SDCircle(new(-283.0396f,-305.68396f),6f),Zero.AddSeconds(2.9911014),EncounterHazardKind.Impact),
                new(new SDCircle(new(-294.36182f,-316.97565f),6f),Zero.AddSeconds(2.9911014),EncounterHazardKind.Impact),
                new(new SDCircle(new(-300.00763f,-300.00763f),6f),Zero.AddSeconds(2.9911014),EncounterHazardKind.Impact)],
            _=>throw new ArgumentException()
        };
        Vector2 pos=new(x,z);
        var t=Zero.AddSeconds(hit);
        var push=new K.Knockback(new(-314.16803f,-285.87775f),30,t,
            direction:135f.Degrees(),kind:K.Kind.DirForward,actionID:44266);
        object boxed=new KnockbackPrediction(push,false,false,.5f,0)
            {Timing=new(.766666667,duration,44266,0,true)};
        typeof(KnockbackPrediction).GetProperty("UnsafeLanding",BindingFlags.NonPublic|BindingFlags.Instance)!
            .SetValue(boxed,new SDInvertedRect(Center,Axis.ToDirection(),19,19,19));
        var s=Scene(0) with {Hazards=circles,Knockbacks=[(KnockbackPrediction)boxed]};
        var frame=Frame(s) with {End=t.AddSeconds(-.3)};
        var p=new Pt90MeteorRoute();
        var cmd=p.Select(frame,Observe(pos,0),1,6,null,Wait(pos),null,0,.1);
        Assert.True(cmd is {Kind:NavigationCommandKind.Move},p.Reason);
        Assert.InRange(p.Checked,1,12);
        Assert.True(p.Landing.HasValue);
        float distance=Vector2.Distance(pos,cmd!.Value.Target)+Vector2.Distance(cmd.Value.Target,p.Stop!.Value);
        Assert.True(hit-.1-distance/6>=.25,"Prefer the available lane with reaction margin");
        Assert.True(s.Arena.Contains(new WPos(p.Landing.Value.X,p.Landing.Value.Y)-Center));
        foreach (var h in circles)
            if (h.Activation>t && h.Activation<t.AddSeconds(.76))
                Assert.True(h.Shape.Distance(new WPos(p.Stop!.Value.X,p.Stop.Value.Y))>.6f);
    }


    // A beam only intersecting the forced part of the trajectory passes
    // the cheap endpoint screen. This exercises the full simulation budget.
    private static Pt90MeteorRoute MidFlightStripe(float halfWidth)
    {
        var s=Scene(0,45,false) with {Hazards=[
            new(new SDRect(Center,Axis.ToDirection(),40,40,halfWidth),Zero.AddSeconds(6.1),EncounterHazardKind.Impact)
        ]};
        var start=new Vector2(-310.6066f,-310.6066f);
        var p=new Pt90MeteorRoute();
        p.Select(Frame(s),Observe(start,0),1,6,null,Wait(start),null,0,.10);
        return p;
    }

    [Fact]
    public void Impossible_pushes_can_use_the_whole_direct_and_bend_budget_without_forcing_a_move()
    {
        var p=MidFlightStripe(50);
        Assert.Equal("no-safe-path",p.Reason);
        Assert.Null(p.Stop);
        Assert.True(Pt90MeteorRoute.DirectLimit>=32);
        Assert.True(Pt90MeteorRoute.TotalLimit-Pt90MeteorRoute.DirectLimit>=32);
        Assert.Equal(Pt90MeteorRoute.TotalLimit,p.Checked);
    }


    [Theory]
    [InlineData(12f)]
    [InlineData(14f)]
    public void A_stripe_mid_push_can_require_more_than_twelve_checks(float halfWidth)
    {
        var p=MidFlightStripe(halfWidth);
        Assert.Equal("direct",p.Reason);
        Assert.NotNull(p.Stop);
        Assert.True(p.Landing.HasValue);
        Assert.InRange(p.Checked,13,BossSearchBudget.Primary);
    }


    [Fact]
    public void Guarded_landing_must_also_be_safe_without_displacement()
    {
        var p=new Vector2(-310,-310);
        var wave=new EncounterHazard(new SDCircle(new WPos(p.X,p.Y),6), Zero.AddSeconds(5.4), EncounterHazardKind.Impact);
        var s=Scene(0) with {Hazards=[wave]};
        Assert.False(Pt90MeteorRoute.SafeWithoutPush(s,p,Zero,4.96,7));
        Assert.True(Pt90MeteorRoute.SafeWithoutPush(s,p+new Vector2(8,0),Zero,4.96,7));
        Assert.True(Pt90MeteorRoute.SafeWithoutPush(s,p,Zero,5.5,7));
        Assert.Single(s.Knockbacks);
    }

    [Fact]
    public void Guarded_meteor_replay_keeps_native_landing_and_other_AOEs()
    {
        var s=Scene(0);
        var route=new Pt90MeteorRoute();
        var cmd=route.Select(Frame(s),Observe(Start,0),1,6,null,Wait(Start),null,0,.1,true);
        Assert.NotNull(cmd);
        Assert.NotNull(route.Landing);
        Assert.NotNull(route.Stop);
        Assert.True(Pt90MeteorRoute.SafeWithoutPush(s,route.Stop.Value,Zero,4.9626581,7));
        Assert.True(Vector2.Distance(route.Landing.Value,route.Stop.Value)>29);
        Assert.Single(s.Knockbacks);
        Assert.Equal(13,s.Hazards.Length);
    }

}
