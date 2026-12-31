#nullable enable
using System.Numerics;
using System.Reflection;
using BossMod;
using DeepDungeon.Fsd.Dalamud.Coord;
using MasterPlayer.MechanicRuntime;
using Xunit;

namespace FsdInteractionChecks;

public sealed class Pt30ChaseRouteTests
{
    private static readonly DateTime Zero=DateTime.UnixEpoch.AddHours(1);
    private static readonly (WPos Center,ArenaBoundsCustom Bounds) Field=ReadArena();
    private static (WPos,ArenaBoundsCustom) ReadArena()
    {
        var type=typeof(NavigationPlanner).Assembly.GetType(
            "BossMod.Endwalker.DeepDungeon.PilgrimsTraverse.DD30ForgivenTreachery.DD30ForgivenTreachery",true)!;
        return ((WPos,ArenaBoundsCustom))type.GetMethod("BuildArena",BindingFlags.NonPublic|BindingFlags.Static)!
            .Invoke(null,null)!;
    }

    private static Vector2 Center=>new(Field.Center.X,Field.Center.Z);
    private static Vector2 Polar(float angle,float radius=16.5f) =>
        Center+radius*new Vector2(MathF.Sin(angle),MathF.Cos(angle));

    private static EncounterPlanningSnapshot Scene(Vector2 start,double first=1.5,ulong target=1,int count=8)
    {
        var pos=new WPos(start.X,start.Y);
        var chase=new EncounterChaser(target,pos,pos,4,count==8?0:3.5f,3.5f,count,Zero.AddSeconds(first),.6);
        return new EncounterPlanningSnapshot(1283,40,0x4609,Zero,new(Center.X,0,Center.Y),14,true,false,
            Field.Center,Field.Bounds,[],[],[],[chase]){ChasingHazards=[chase]};
    }

    // Same starting position and speed. The branch into the spoke is legal
    // terrain, but runs out of space before both of the final two activations.
    [Fact]
    public void Deep_platform_loses_the_last_two_hits_while_the_ring_stays_clear()
    {
        const float speed=6,first=1.5f,duration=first+4.2f+.15f,turn=duration-2.8f;
        Vector2 At(float t,bool branch) => branch && t>turn
            ? Center+new Vector2(0,Math.Min(26,16.5f+(t-turn)*speed))
            : Polar((t-turn)*speed/16.5f);
        var start=At(0,false);
        var request=new EncounterRouteRequest(Scene(start,first),Zero,1,start,Center,29,speed,default);
        foreach(bool branch in new[]{false,true})
        {
            List<EncounterRoutePoint> points=[new(start,0)];
            for(int j=1;j<=Math.Ceiling(duration*25);++j)
            {
                float t=MathF.Min(duration,j/25f);
                var next=At(t,branch);
                var v=(next-points[^1].Position)/(float)(t-points[^1].Seconds);
                if(v.Length()>speed)v=Vector2.Normalize(v)*(speed-.0001f);
                points.Add(new(next,t){CommandVelocity=v});
            }
            var assessment=EncounterCandidateValidator.Evaluate(request,points.ToArray(),duration);
            Assert.True(assessment.GeometryValid && assessment.Complete);
            Assert.Equal(branch?2:0,assessment.Violations);
            if (branch) Assert.InRange(assessment.FirstViolation,5.09,5.11);
        }
    }

    private static BossCastWindows.Frame Window(EncounterPlanningSnapshot s,Vector2[]? allies=null) =>
        new(s,1,s.Chasers[0].Remaining==8?44918u:44919u,1,Zero.AddSeconds(5.7),0,allies??[],[],false);

    private static NavigationObservation Obs(Vector2 p)=>new(p,default,Zero,NavigationMotion.Instant);

    [Fact]
    public void Only_the_live_marked_player_in_this_encounter_is_eligible()
    {
        var p=Polar(0);
        var s=Scene(p);
        var w=new BossCastWindows();
        Assert.True(BossCastWindows.Matches(4,30,s));
        Assert.False(BossCastWindows.Matches(3,30,s));
        Assert.False(BossCastWindows.Matches(4,90,s));
        foreach(var scene in new[]{s with {Territory=1284},s with {BossOID=15770},s with {BossDead=true},
            s with {ChasingHazards=[]},s with {Chasers=[]},s with {EncounterId=0},Scene(p,1,2), Scene(p,1,1,0)})
        {
            w.ObserveChase(scene,1,0,[]);
            Assert.Null(w.Current);
        }
        w.ObserveChase(s,1,0,[]);
        Assert.NotNull(w.Current);
        int gen=w.Current!.Generation;
        w.ObserveChase(Scene(p,.6,1,7),1,0,[]);
        Assert.Equal(gen,w.Current!.Generation);
        w.ObserveChase(s,1,0,[]);
        Assert.True(w.Current!.Generation>gen);
        w.ObserveChase(Scene(p,1,2),1,0,[]);
        Assert.Null(w.Current);
    }

    [Fact]
    public void No_override_during_other_forced_behaviour_or_unknown_timing()
    {
        var plan=new Pt30ChaseRoute();
        var p=Polar(0);
        var s=Scene(p);
        var f=Window(s);
        foreach(var o in new[]{Obs(p) with {ForcedMovement=true},Obs(p) with {PendingDisplacement=true},
            Obs(p) with {MovementLocked=true},Obs(p) with {At=Zero.AddSeconds(.4)}})
            Assert.Null(plan.Select(f,o,1,6,null,null,.10));
        Assert.Null(plan.Select(Window(s with {Knockbacks=[default]}),Obs(p),1,6,null,null,.1));
        Assert.Null(plan.Select(Window(Scene(p,-.5)),Obs(p),1,6,null,null,.1));
        Assert.Null(plan.Select(f with {Target=2},Obs(p),1,6,null,null,.1));
        Assert.Null(plan.Select(f,Obs(p),1,float.NaN,null,null,.1));
        Assert.Null(plan.Select(f,Obs(p),1,6,null,null,.45));
        Assert.True(plan.Select(f,Obs(p),1,6,null,null,.1) is {Kind:NavigationCommandKind.Move,Correction:null});
    }

    [Fact]
    public void Safe_normal_movement_is_preserved_and_each_side_can_be_excluded()
    {
        var p=Polar(0);
        var s=Scene(p,2);
        var plan=new Pt30ChaseRoute();
        var normal=new NavigationCommand(NavigationCommandKind.Move,Polar(.22f));
        Assert.Null(plan.Select(Window(s),Obs(p),1,6,null,normal,.1));
        Assert.Equal("normal-ring",plan.Reason);
        foreach(float side in new[]{1f,-1f})
        {
            var blocked=Polar(.43f*side);
            var scene=s with {Hazards=[new(new SDCircle(new(blocked.X,blocked.Y),4),default,EncounterHazardKind.Persistent)]};
            var cmd=plan.Select(Window(scene),Obs(p),1,6,null,normal,.1) ?? normal;
            Assert.NotEqual("ordinary-planner",plan.Reason);
            Assert.True(cmd is {Kind:NavigationCommandKind.Move,Correction:null});
            Assert.True((cmd.Target.X-p.X)*side<0,$"side={side} cmd={cmd} reason={plan.Reason}");
            var avoidParty=plan.Select(Window(s,[blocked]),Obs(p),1,6,null,normal,.1) ?? normal;
            Assert.NotEqual("ordinary-planner",plan.Reason);
            Assert.True((avoidParty.Target.X-p.X)*side<0);
        }
        var noExit=s with {Hazards=[new(new SDCircle(Field.Center,40),Zero.AddSeconds(1),EncounterHazardKind.Impact)]};
        Assert.Null(plan.Select(Window(noExit),Obs(p),1,6,null,normal,.1));
        Assert.Equal("ordinary-planner",plan.Reason);
        Assert.Equal(0,plan.Direction);
    }

    [Theory]
    [InlineData(1.5f,2.8f,6f,60)]
    [InlineData(2f,3.4f,6f,30)]
    [InlineData(1.5f,3.4f,7.8f,60)]
    public void Repeated_commands_actually_avoid_all_eight_and_do_not_enter_the_dead_end(float first,float turn,float speed,int fps)
    {
        float total=first+4.2f+.15f;
        var p=Polar(-(total-turn)*speed/16.5f);
        var org=p;
        var previous=new WPos(p.X,p.Y);
        var plan=new Pt30ChaseRoute();
        int seen=0,sign=0;
        Vector2 velocity=default;
        for (int tick=0;tick<fps*total && seen<8;tick++)
        {
            double t=tick/(double)fps;
            var at=Zero.AddSeconds(t);
            double hitAt=first+seen*.6;
            var chase=new EncounterChaser(1,new WPos(p.X,p.Y),previous,4,seen==0?0:3.5f,3.5f,8-seen,Zero.AddSeconds(hitAt),.6);
            var s=Scene(org,first) with {CapturedAt=at,Chasers=[chase],ChasingHazards=[chase]};
            var cmd=plan.Select(Window(s),new(p,velocity,at,NavigationMotion.Instant),1,speed,null,
                new(NavigationCommandKind.Move,Center+new Vector2(0,26)),.1);
            Assert.True(cmd is {Kind:NavigationCommandKind.Move,Correction:null},$"{t:F3} {plan.Reason} {p} remaining={8-seen}");
            if (sign==0) sign=plan.Direction;
            Assert.Equal(sign,plan.Direction);
            if (t>=.1)
            {
                velocity=Vector2.Normalize(cmd.Value.Target-p)*speed;
                p+=velocity/fps;
            }
            Assert.True(Field.Bounds.Contains(new WPos(p.X,p.Y)-Field.Center));
            Assert.InRange(Vector2.Distance(p,Center),15.1f,17.9f);
            if (hitAt<t+1d/fps+1e-7)
            {
                var player=new WPos(p.X,p.Y);
                var diff=player-previous;
                if (seen>0) previous=(previous+diff.Normalized()*Math.Min(3.5f,diff.Length())).Quantized();
                Assert.True((player-previous).Length()>4.6f,$"hit {seen+1}: {(player-previous).Length()}");
                ++seen;
            }
        }
        Assert.Equal(8,seen);
    }

    [Fact]
    public void Unsafe_full_lap_at_high_speed_cannot_overrule_the_original_planner()
    {
        var p=Polar(-3.5f);
        var s=Scene(p,3);
        var plan=new Pt30ChaseRoute();
        var move=plan.Select(Window(s),Obs(p),1,18.6f,null,null,.1);
        Assert.True(move==null || plan.Margin>=.6f+.15f*18.6f);
        Assert.InRange(plan.Checked,1,14);
    }


    [Fact]
    public void Mechanic_assembly_and_the_ring_filter_agree_on_all_impact_parameters()
    {
        var type=typeof(NavigationPlanner).Assembly.GetType(
            "BossMod.Endwalker.DeepDungeon.PilgrimsTraverse.DD30ForgivenTreachery.DivineFavor",true)!;
        var definition=(BossMod.Components.StandardChasingAOEs)Activator.CreateInstance(type,new object?[]{null})!;
        Assert.Equal(44918u,definition.ActionFirst);
        Assert.Equal(44919u,definition.ActionRest);
        Assert.Equal(8,definition.MaxCasts);
        Assert.Equal(3.5f,definition.MoveDistance);
        Assert.Equal(.6,definition.SecondsBetweenActivations,4);
        Assert.Equal(4f,Assert.IsType<AOEShapeCircle>(definition.Shape).Radius);
    }

    [Fact]
    public void Temporary_obstacles_and_half_room_cleaves_force_an_immediate_recheck()
    {
        var p=Polar(0);
        var scene=Scene(p,1.75);
        var plan=new Pt30ChaseRoute();
        var current=plan.Select(Window(scene),Obs(p),1,6,null,null,.1);
        Assert.True(current.HasValue);
        int sign=plan.Direction;
        var q=Polar(-.44f*sign);
        var wheel=new SDCircle(new(q.X,q.Y),4);
        var blocked=scene with {TemporaryObstacles=[wheel]};
        var next=plan.Select(Window(blocked),Obs(p),1,6,null,null,.1);
        Assert.True(next.HasValue);
        Assert.Equal(-sign,plan.Direction);
        var wall=new SDRect(Field.Center,new WDir(0,1),30,30,30);
        var both=blocked with {Hazards=[new(wall,Zero.AddSeconds(1),EncounterHazardKind.Impact)]};
        Assert.Null(plan.Select(Window(both),Obs(p),1,6,null,current,.1));
    }

    [Theory]
    [InlineData(25f)]
    [InlineData(11f)]
    public void Return_to_ring_from_a_platform_without_crossing_the_hole(float radius)
    {
        Vector2 p=Polar(0,radius);
        var scene=Scene(p,2.5);
        var cmd=new Pt30ChaseRoute().Select(Window(scene),Obs(p),1,6,null,null,.1);
        Assert.True(cmd is {Kind:NavigationCommandKind.Move});
        Assert.InRange(Vector2.Distance(cmd.Value.Target,Center),15.2f,17.8f);
        Assert.True(EncounterGeometry.GeometryLegal(scene,p,cmd.Value.Target));
    }


    [Fact]
    public void Route_enters_only_the_mouth_of_a_platform_when_a_ring_segment_is_blocked()
    {
        var p=Polar(.235f);
        var obstacle=Polar(0);
        var other=Polar(.785f);
        var s=Scene(p,2.5) with {Hazards=[
            new(new SDCircle(new(obstacle.X,obstacle.Y),1.3f),default,EncounterHazardKind.Persistent),
            new(new SDCircle(new(other.X,other.Y),4f),default,EncounterHazardKind.Persistent)]};
        var plan=new Pt30ChaseRoute();
        var move=plan.Select(Window(s),Obs(p),1,6,null,null,.1);
        Assert.True(move is {Kind:NavigationCommandKind.Move, Correction:null});
        Assert.Equal("platform-return",plan.Reason);
        var entry=move.Value.Target;
        Assert.InRange(Vector2.Distance(entry,Center),19.1f,21f);
        Assert.True(EncounterGeometry.GeometryLegal(s,p,entry));
        var now=Zero.AddSeconds(Vector2.Distance(entry,p)/6+.1);
        var snap=s with {CapturedAt=now};
        var exit=plan.Select(Window(snap),new(entry,default,now,NavigationMotion.Instant),1,6,null,null,.1);
        Assert.True(exit is {Kind:NavigationCommandKind.Move});
        Assert.InRange(Vector2.Distance(Center,exit.Value.Target),15.2f,17.8f);
        Assert.True(EncounterGeometry.GeometryLegal(s,entry,exit.Value.Target));
    }

    [Theory]
    [InlineData(6f,1.2f)]
    [InlineData(7.8f,1.5f)]
    [InlineData(13.8f,3f)]
    [InlineData(18.6f,3f)]
    public void Revalidate_short_lead_and_fast_laps_without_reversing_into_a_hit(float speed,float first)
    {
        var p=Polar(-(first+4.35f-2.2f)*speed/16.5f);
        var plan=new Pt30ChaseRoute();
        var frame=Scene(p,first);
        var prev=new WPos(p.X,p.Y);
        Vector2 velocity=default;
        int hit=0;
        const int rate=20;
        for(int i=0;i<rate*(first+4.35f) && hit<8;i++)
        {
            double t=i/(double)rate;
            var at=Zero.AddSeconds(t);
            double fireAt=first+hit*.6;
            var chase=new EncounterChaser(1,new(p.X,p.Y),prev,4,hit==0?0:3.5f,3.5f,8-hit,
                Zero.AddSeconds(fireAt),.6);
            var scene=frame with {CapturedAt=at,Chasers=[chase],ChasingHazards=[chase]};
            var cmd=plan.Select(Window(scene),new(p,velocity,at,NavigationMotion.Instant),1,speed,null,null,.1);
            Assert.True(cmd is {Kind:NavigationCommandKind.Move,Correction:null},$"{t}: {plan.Reason}");
            if (t>=.1)
            {
                velocity=Vector2.Normalize(cmd.Value.Target-p)*speed;
                var next=p+velocity/speed*Math.Min(speed/rate,Vector2.Distance(cmd.Value.Target,p));
                Assert.True(EncounterGeometry.GeometryLegal(scene,p,next));
                p=next;
            }
            if (fireAt<t+1d/rate+1e-7)
            {
                var player=new WPos(p.X,p.Y);
                var diff=player-prev;
                if (hit>0) prev=(prev+diff.Normalized()*Math.Min(3.5f,diff.Length())).Quantized();
                Assert.True((player-prev).Length()>4.6f,$"{hit} distance={(player-prev).Length()}");
                hit++;
            }
        }
        Assert.Equal(8,hit);
    }

}
