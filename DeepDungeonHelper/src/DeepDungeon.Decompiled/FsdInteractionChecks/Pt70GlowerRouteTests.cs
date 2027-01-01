#nullable enable
using System;
using System.Linq;
using System.Numerics;
using BossMod;
using MasterPlayer.MechanicRuntime;
using DeepDungeon.Fsd.Dalamud.Coord;
using Xunit;
using K=BossMod.Components.GenericKnockback;

namespace FsdInteractionChecks;

public sealed class Pt70GlowerRouteTests
{
    private static readonly DateTime T=DateTime.UnixEpoch.AddDays(7);
    private static readonly WPos C=new(-300,-300);
    private static readonly Vector2 O=new(-300,-300);
    private static readonly EncounterHintState Normal=new([],default,AIHints.SpecialMode.Normal,default,default,
        false,float.MaxValue,0,0,0,0,false,default){ModuleName=Pt70HintGuard.Module};
    private static Vector2 Turn(Vector2 p,float angle)=>O+Vector2.Transform(p-O,Matrix3x2.CreateRotation(angle));
    private static Vector2 Start(float angle)=>Turn(new(-300.75f,-297.75f),angle);

    private static EncounterHazard Ball(float z,double t,float angle,bool predicted=false)
    {
        var p=Turn(new(-300.00763f,z),angle);
        return new(new SDDonut(new(p.X,p.Y),3,20),T.AddSeconds(t),EncounterHazardKind.Impact,0,predicted)
            {Geometry=new("PT70.Halo",p.X,p.Y,InnerRadius:3,OuterRadius:20)};
    }

    // Reconstruct the four five-by-ten strips from the published distances,
    // relative to the observed sphere change at 13:45:22.342. The raw ZIP
    // supplied signed distances rather than rectangle origins.
    private static EncounterPlanningSnapshot Scene(float angle=0)
    {
        var h=new EncounterHazard[6];
        for(int i=0;i<4;++i)
        {
            var at=Turn(new(-310.01764f+5.005f*i,-300.00763f),angle);
            h[i]=new(new SDRect(new(at.X,at.Y),new Angle(MathF.PI/2-angle),5,0,5),
                T.AddSeconds(1.31618+i*.5),EncounterHazardKind.Impact);
        }
        h[4]=Ball(-305.0126f,2.48,angle);
        h[5]=Ball(-310.01755f,5.073,angle,true);
        return new(1287,42,18508,T,new(-314,0,-300),7,true,false,C,new ArenaBoundsCustom([new Polygon(C,10.0015f,72)]),h,[],[],[])
            {Hints=Normal};
    }

    private static NavigationObservation Observe(Vector2 p,double t)=>new(p,default,T.AddSeconds(t),NavigationMotion.Instant);
    private static NavigationCommand Wait(Vector2 p)=>new(NavigationCommandKind.Wait,p);

    [Theory]
    [InlineData(0)]
    [InlineData(90)]
    [InlineData(180)]
    [InlineData(270)]
    public void Early_lane_survives_cast_delay_and_a_speed_change_without_crossing_the_other_strips(int rotation)
    {
        float angle=rotation*MathF.PI/180;
        var s=Scene(angle);var start=Start(angle);
        Assert.Null(Pt70HintGuard.Select(s,Observe(start,0),6,null,false));
        Assert.InRange(s.Hazards[1].Shape.Distance(new(start.X,start.Y)),-.75f,-.72f);
        var planner=new NavigationPlanner();
        planner.Plan(new NavigationRequest(T,start,O,32,6,null,s){PlayerId=1,Observation=Observe(start,0)},default);
        var grid=planner.CurrentTerrain;
        foreach(int fps in new[]{30,60,90})
        foreach(double delay in new[]{0,.35,.65})
        foreach(double lead in new[]{0,.25,.30})
        {
            var route=new Pt70GlowerRoute();
            var p=start;
            var target=default(Vector2);
            int tested=0;
            for(int frame=0;frame/(double)fps<2.98;frame++)
            {
                double t=frame/(double)fps;
                float speed=t>=1.65 && fps!=60 ? 10.2f : 6;
                var o=Observe(p,t);
                // Simulate live cast corrections and the removal of earlier attacks.
                var hazards=s.Hazards.Where(h=>(h.Activation-T).TotalSeconds-lead>t)
                    .Select(h=>h.Shape is SDDonut && !h.Predicted && t<.30 ? h with {Activation=h.Activation.AddSeconds(.093)} : h).ToArray();
                var live=s with {CapturedAt=o.At,Hazards=hazards};
                var step=route.Select(live,o,1,speed,6,grid,false,Wait(p));
                if(frame==0)
                {
                    Assert.True(step is {Kind:NavigationCommandKind.Move},$"no early move at {angle} checked={route.Checks}");
                    Assert.Equal(.65,route.Delay,3);
                    target=route.End;
                }
                var next=p;
                if(t>=delay && step is {Kind:NavigationCommandKind.Move} cmd)
                {
                    Vector2 d=cmd.Target-p;
                    if(d.LengthSquared()>.000001f)next+=Vector2.Normalize(d)*Math.Min(d.Length(),speed/fps);
                }
                foreach(var h in s.Hazards.Where(z=>!z.Predicted))
                {
                    var when=(h.Activation-T).TotalSeconds-lead;
                    if(t<=when && when<t+1.0/fps)
                    {
                        var at=Vector2.Lerp(p,next,(float)((when-t)*fps));
                        var gap=h.Shape.Distance(new(at.X,at.Y));
                        Assert.True(gap>=.6f,$"{rotation} {fps} {delay} {lead} t={when} gap={gap} pos={at} goal={target}");
                        tested++;
                    }
                }
                p=next;
                Assert.True(s.Arena.Contains(new WPos(p.X,p.Y)-C));
            }
            Assert.Equal(5,tested);
        }
    }

    [Fact]
    public void The_current_sphere_cannot_be_skipped_and_unsupported_combinations_stay_native()
    {
        var s=Scene();var p=Start(0);var o=Observe(p,0);var route=new Pt70GlowerRoute();
        var set=s.Hazards;
        var before=s with {Hazards=[..set.Take(4),Ball(-300,.2,0),set[4] with {Predicted=true},set[5]]};
        Assert.Null(route.Select(before,o,1,6,6,null,false,Wait(p)));
        Assert.Null(route.Select(s,o,1,6,6,null,true,Wait(p)));
        var kb=new KnockbackPrediction(new K.Knockback(C,7,T.AddSeconds(1),kind:K.Kind.AwayFromOrigin,actionID:43431),false,false,.5f,0);
        foreach(var live in new[]{s with {Territory=1288},s with {BossOID=0},s with {BossDead=true},
            s with {Hints=Normal with {ModuleName="other"}},s with {CapturedAt=T.AddSeconds(-1)},
            s with {Knockbacks=[kb]},s with {Hazards=[set[4]]},s with {Hazards=[..set.Take(4),set[5]]},
            s with {Hazards=[..set,set[4]]},
            s with {Hazards=[..set,new(new SDCircle(C,5),T.AddSeconds(1),EncounterHazardKind.Impact)]},
            s with {Hazards=[..set,new(new SDCone(C,15,default(Angle),45f.Degrees()),T.AddSeconds(1),EncounterHazardKind.Impact)]}})
            Assert.Null(route.Select(live,o,1,6,6,null,false,Wait(p)));
        foreach(var obs in new[]{o with {PendingDisplacement=true},o with {ForcedMovement=true},o with {MovementLocked=true}})
            Assert.Null(route.Select(s,obs,1,6,6,null,false,Wait(p)));
        Assert.Null(route.Select(s,o,1,6,6,new Eo10MineClearanceTests.SolidWall(),false,Wait(p)));
        route.Reset();
        Assert.Null(route.Select(s,o,1,1,1,null,false,Wait(p)));
        route.Reset();
        var command=route.Select(s,o,1,6,6,null,false,Wait(p));
        Assert.NotNull(command);
        var end=route.End;
        Assert.Null(route.Select(s with {Knockbacks=[kb]},o,1,6,6,null,false,command));
        Assert.Null(route.Select(s,Observe(end,0),1,6,6,null,false,Wait(end)));
        Assert.Null(route.Select(s with {Hazards=[set[4],set[5]]},o,1,6,6,null,false,Wait(p)));
        Assert.NotNull(Pt70HintGuard.Select(s with {Hazards=[set[4],set[5]]},o,6,null,false));
    }
    [Fact]
    public void Keep_the_current_hole_until_it_is_removed_even_if_the_crossing_strip_finishes_first()
    {
        var s=Scene();var start=Start(0);var route=new Pt70GlowerRoute();
        var command=route.Select(s,Observe(start,0),1,6,6,null,false,Wait(start));
        Assert.Equal(NavigationCommandKind.Move,command!.Value.Kind);
        Vector2 end=route.End;
        var o=Observe(end,2.36);
        var remaining=s with {CapturedAt=o.At,Hazards=[s.Hazards[3],s.Hazards[4],s.Hazards[5]]};
        var early=new NavigationCommand(NavigationCommandKind.Move,O);
        var stay=route.Select(remaining,o,1,6,6,null,false,early);
        Assert.Equal(NavigationCommandKind.Wait,stay!.Value.Kind);
        Assert.Equal(end,stay.Value.Target);
        var next=remaining with {Hazards=[s.Hazards[3],s.Hazards[5] with {Predicted=false}]};
        Assert.Null(route.Select(next,o,1,6,6,null,false,early));
    }

    [Fact]
    public void New_obstacles_manual_input_and_new_attack_invalidate_a_previously_safe_lane()
    {
        var s=Scene();var p=Start(0);var route=new Pt70GlowerRoute();
        var o=Observe(p,0);
        Assert.NotNull(route.Select(s,o,1,6,6,null,false,Wait(p)));
        Assert.Null(route.Select(s,o,1,6,6,new Eo10MineClearanceTests.SolidWall(),false,Wait(p)));
        route.Reset();
        Assert.NotNull(route.Select(s,o,1,6,6,null,false,Wait(p)));
        Assert.Null(route.Select(s,o,1,6,6,null,true,Wait(p)));
        Assert.NotNull(route.Select(s,o,1,6,6,null,false,Wait(p)));
        var closed=s with {Hazards=[s.Hazards[4],new(new SDRect(C,default(Angle),30,30,30),
            s.Hazards[4].Activation,EncounterHazardKind.Impact)]};
        Assert.Null(route.Select(closed,o,1,6,6,null,false,Wait(p)));
        Assert.Null(route.Select(s with {CapturedAt=T.AddSeconds(2.2)},Observe(p,2.2),1,6,6,null,false,Wait(p)));
    }

    [Theory]
    [InlineData(6f,6f)]
    [InlineData(10.2f,6f)]
    [InlineData(16.8f,6f)]
    [InlineData(18.6f,6f)]
    public void Accounts_for_different_speeds_and_does_not_replace_a_safe_direct_move(float speed,float baseSpeed)
    {
        var s=Scene();var p=Start(0);
        var o=Observe(p,0);var route=new Pt70GlowerRoute();
        var move=route.Select(s,o,1,speed,baseSpeed,null,false,Wait(p));
        Assert.True(move?.Kind==NavigationCommandKind.Move);
        Assert.InRange(route.Checks,2,64);
        Assert.True(route.Margin>=.6);
        route.Reset();
        // Stand to the west of the current hole in a path clear of
        // the last active strip. Keep the already safe native command.
        var simple=s with { Hazards=[s.Hazards[2],s.Hazards[4],s.Hazards[5]] };
        var from=Observe(new(-301,-300),0);
        var good=new NavigationCommand(NavigationCommandKind.Move,new(-301,-305));
        Assert.Null(route.Select(simple,from,1,speed,baseSpeed,null,false,good));
    }

    [Fact]
    public void Finite_acceleration_cannot_be_treated_as_an_instant_start()
    {
        var s=Scene();var p=Start(0);
        var route=new Pt70GlowerRoute();
        var o=Observe(p,0);
        Assert.Null(route.Select(s,o with {Motion=new NavigationMotion(.25f)},1,6,6,null,false,Wait(p)));
        route.Reset();
        Assert.NotNull(route.Select(s,o with {Motion=new NavigationMotion(50)},1,6,6,null,false,Wait(p)));
    }

}
