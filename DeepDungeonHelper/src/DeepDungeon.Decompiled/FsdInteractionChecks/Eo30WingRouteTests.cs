#nullable enable
using System;
using System.Collections.Generic;
using System.Numerics;
using BossMod;
using DeepDungeon.Fsd.Dalamud.Coord;
using MasterPlayer.MechanicRuntime;
using Xunit;
using Head = DeepDungeon.Fsd.Dalamud.Coord.Eo30HeadTracker.Head;

namespace FsdInteractionChecks;

public class Eo30WingRouteTests
{
    private static readonly DateTime Zero=DateTime.UnixEpoch;
    private static readonly ArenaBoundsSquare Arena=new(19.5f);
    private static readonly WPos Center=new(-300,-300);

    // Reconstructed from the moving instances in 20261229-190308 lines
    // 13843–13981 and 17033–17196. Keep positions out of the production code.
    private sealed record Sample(float Deadline,Vector2 Start,float[] Times,float[] X,float[][] Z,
        (float Time,float Speed)[] Speeds)
    {
        public float Speed(float t)
        {
            float speed=6;
            foreach(var entry in Speeds) if (entry.Time<=t) speed=entry.Speed;
            return speed;
        }

        public Vector2 Position(int index,float t)
        {
            int i=Math.Clamp(Array.FindLastIndex(Times,x=>x<=t),0,Times.Length-2);
            float k=(t-Times[i])/(Times[i+1]-Times[i]);
            var z=Z[index];
            return new(X[index],z[i]+(z[i+1]-z[i])*k);
        }

        public Head[] At(float t,bool mirror=false)
        {
            var result=new Head[X.Length];
            for(int i=0;i<X.Length;i++)
            {
                var p=Position(i,t);
                if (mirror) p.X=Center.X*2-p.X;
                result[i]=new((ulong)(i+1),p,Vector2.UnitY);
            }
            return result;
        }
    }

    private static readonly Sample[] Cases = [
        new(5.9578f,new(-298.776f,-282.967f),
            [-1.400961f, -0.396961f, 0.608039f, 1.618039f, 2.620039f, 3.628039f, 4.630039f, 5.634039f, 6.639039f],
            [-318.0133f, -314.01538f, -310.01758f, -302.0219f, -298.024f, -294.02612f, -286.0304f, -282.00208f],
            [
                [-303.7744f, -300.73108f, -297.7178f, -294.6951f, -291.69547f, -288.67523f, -285.65558f, -282.69864f, -280.3239f],
                [-303.7744f, -300.73108f, -297.7178f, -294.6951f, -291.69547f, -288.67523f, -285.65558f, -282.69864f, -280.3239f],
                [-303.7744f, -300.73108f, -297.7178f, -294.6951f, -291.69547f, -288.67523f, -285.65558f, -282.69864f, -280.3239f],
                [-303.7744f, -300.73108f, -297.7178f, -294.6951f, -291.69547f, -288.67523f, -285.65558f, -282.69864f, -280.3239f],
                [-303.7744f, -300.73108f, -297.7178f, -294.6951f, -291.69547f, -288.67523f, -285.65558f, -282.69864f, -280.3239f],
                [-303.7744f, -300.73108f, -297.7178f, -294.6951f, -291.69547f, -288.67523f, -285.65558f, -282.69864f, -280.3239f],
                [-303.7744f, -300.73108f, -297.7178f, -294.6951f, -291.69547f, -288.67523f, -285.65558f, -282.69864f, -280.3239f],
                [-303.7744f, -300.73108f, -297.7178f, -294.6951f, -291.69547f, -288.67523f, -285.65558f, -282.69864f, -280.3239f]
            ],
            [(0.0f,6f), (1.960649f,16.8f), (2.067336f,6f), (2.168837f,16.8f), (2.273077f,6f), (2.39475f,16.8f), (2.502866f,6f), (2.717145f,18.6f), (2.821678f,6f), (3.226469f,18.6f), (3.333563f,6f), (3.647198f,18.6f), (3.74913f,6f), (3.855041f,18.6f), (4.384739f,6f)]),
        new(5.9685f,new(-312f,-286f),
            [-0.99032f, 0.01968f, 1.02568f, 2.02668f, 3.02668f, 4.03468f, 5.03868f, 6.04568f, 7.04868f],
            [-318.0133f, -314.01538f, -310.01758f, -302.0219f, -298.024f, -294.02612f, -290.02832f, -286.0304f],
            [
                [-302.5409f, -299.52502f, -296.5148f, -293.51846f, -290.49026f, -287.4578f, -284.4595f, -281.499f, -280.20142f],
                [-302.5448f, -299.55292f, -296.49673f, -293.53467f, -290.4836f, -287.45468f, -284.53165f, -281.56924f, -280.20142f],
                [-302.5448f, -299.55292f, -296.49673f, -293.53467f, -290.4836f, -287.45468f, -284.53165f, -281.56924f, -280.20142f],
                [-302.5448f, -299.55292f, -296.49673f, -293.53467f, -290.4836f, -287.45468f, -284.53165f, -281.56924f, -280.20142f],
                [-302.5774f, -299.5053f, -296.4782f, -293.5004f, -290.53616f, -287.47583f, -284.55664f, -281.62662f, -280.20142f],
                [-302.5774f, -299.5053f, -296.4782f, -293.5004f, -290.53616f, -287.47583f, -284.55664f, -281.62662f, -280.20142f],
                [-302.5774f, -299.5053f, -296.4782f, -293.5004f, -290.53616f, -287.47583f, -284.55664f, -281.62662f, -280.20142f],
                [-302.58484f, -299.56296f, -296.47678f, -293.529f, -290.48755f, -287.43835f, -284.49158f, -281.49905f, -280.20142f]
            ],
            [(0.0f,6f), (0.100601f,18.6f), (0.630304f,6f), (1.533883f,18.6f), (1.848916f,6f), (1.951488f,18.6f), (2.057998f,6f), (2.161224f,18.6f), (2.263004f,6f), (2.372498f,18.6f), (2.478726f,6f), (2.684766f,18.6f), (2.789997f,6f), (3.304682f,16.8f), (3.415275f,6f), (3.622898f,18.6f), (4.289822f,6f)])
    ];

    private static EncounterPlanningSnapshot Scene(Head[] heads,float t,float deadline, bool tail=false)
    {
        DateTime at=Zero.AddSeconds(t);
        var hazards=new List<EncounterHazard>();
        var temp=new List<ShapeDistance>();
        foreach(var head in heads)
        {
            WPos origin=new(head.Position.X,head.Position.Y);
            WDir d=new(head.Facing.X,head.Facing.Y);
            foreach(var (length,seconds) in new[]{(3,1.1),(6,3d),(12,10d),(18,-1d)})
                hazards.Add(new(new SDCapsule(origin,d,length,2),seconds<0 ? DateTime.MaxValue :
                    at.AddSeconds(seconds),EncounterHazardKind.Persistent));
            var circle=new SDCircle(origin,2);
            temp.Add(circle);
            hazards.Add(new(circle,default,EncounterHazardKind.Persistent));
        }
        foreach(float x in tail ? new float[]{-300} : new float[]{-312,-288})
            hazards.Add(new(new SDRect(new WPos(x,-320),default(Angle),40,0,8),Zero.AddSeconds(deadline),EncounterHazardKind.Impact));
        return new EncounterPlanningSnapshot(1101,42,15770,at,new(-300,0,-320),19,true,false,
            Center,Arena,hazards.ToArray(),[],[],[]) { TemporaryObstacles=temp.ToArray() };
    }

    private static EncounterPlanningSnapshot Prime(Eo30HeadTracker tracker,Sample sample,float start,bool mirror=false)
    {
        for(int i=-6;i<0;i++)
        {
            float t=start+i*.1f;
            var heads=sample.At(t,mirror);
            tracker.Observe(Scene(heads,t,sample.Deadline),heads,0);
        }
        var active=sample.At(start,mirror);
        var s=Scene(active,start,sample.Deadline);
        tracker.Observe(s,active,2);
        Assert.NotNull(tracker.Current);
        return s;
    }

    private static NavigationObservation Observe(Vector2 p,float t) =>
        new(p,default,Zero.AddSeconds(t),new(20));

    [Theory]
    [InlineData(0,.4f,false)]
    [InlineData(0,.8f,false)]
    [InlineData(1,.4f,false)]
    [InlineData(1,.8f,false)]
    [InlineData(0,.4f,true)]
    [InlineData(1,.8f,true)]
    public void Moves_through_the_live_gap_and_returns_before_both_wings(int window,float delay,bool mirror)
    {
        var sample=Cases[window];
        foreach(int speedCase in new[]{0,1,2,3})
        {
            var tracker=new Eo30HeadTracker();
            var route=new Eo30WingRoute();
            var snap=Prime(tracker,sample,delay,mirror);
            var p=sample.Start;
            if (mirror) p.X=Center.X*2-p.X;
            var events=new List<string>();
            var phases=new HashSet<string>();
            float safeSince=-1, nearest=99;
            ulong? chosen=null;
            for(int i=0;;i++)
            {
                float t=delay+i/60f;
                if (t>=sample.Deadline) break;
                if (i>0 && i%6==0)
                {
                    var active=sample.At(t,mirror);
                    snap=Scene(active,t,sample.Deadline);
                    tracker.Observe(snap,active,2);
                }
                float speed=speedCase switch {0=>6,1=>sample.Speed(t),2=>t<1.8f?18.6f:6,_=>t<1.8f?6:18.6f};
                var cmd=route.Select(tracker,snap,Observe(p,t),speed,null,null,0,(tag,_)=>events.Add(tag));
                var from=p;
                float dt=Math.Min(1f/60,sample.Deadline-t);
                if (cmd is { } next)
                {
                    Assert.Equal(NavigationCommandKind.Move,next.Kind);
                    Assert.Null(next.Correction);
                    Assert.True(route.Selected.HasValue);
                    var pick=route.Selected.Value;
                    Assert.True(pick.Slack>=.8f);
                    Assert.True(pick.Nearest>=3.3f);
                    chosen??=pick.Left;
                    Assert.Equal(chosen.Value,pick.Left);
                    phases.Add(pick.Stage);
                    if (pick.Stage=="cross") Assert.Equal(mirror, next.Target.X>Center.X);
                    var v=next.Target-p;
                    p+=Vector2.Normalize(v)*Math.Min(v.Length(),speed*dt);
                }
                var result=EncounterHintEvaluator.EvaluateSegment(snap,from,p,0,dt,Zero.AddSeconds(t));
                Assert.True(result.GeometryValid);
                Assert.Equal(0,result.Hits);
                Assert.Equal(0,result.Exposure);
                var a=sample.At(t,mirror);
                var b=sample.At(t+dt,mirror);
                for(int k=0;k<a.Length;k++)
                    nearest=Math.Min(nearest,MathF.Sqrt(Eo30WingRoute.SeparationSquared(from-a[k].Position,p-b[k].Position)));
                if (Math.Abs(p.X-Center.X)>3 || !phases.Contains("return")) safeSince=-1;
                else if (safeSince<0) safeSince=t+dt;
            }
            Assert.Contains("align",phases);
            Assert.Contains("cross",phases);
            Assert.Contains("return",phases);
            Assert.InRange(safeSince,0,sample.Deadline-.8f);
            Assert.True(nearest>=3.3f);
            Assert.InRange(events.Count,2,7);
        }
    }

    [Fact]
    public void No_detour_if_stationary_or_current_route_already_clears_the_wave()
    {
        var tracker=new Eo30HeadTracker();
        var sample=Cases[0];
        var s=Prime(tracker,sample,.4f);
        var route=new Eo30WingRoute();
        Assert.Null(route.Select(tracker,s,Observe(new(-300,-308),.4f),6,null,null,0));
        Assert.Equal("already-safe",route.Reason);
        Assert.NotNull(route.Select(tracker,s,Observe(sample.Start,.4f),6,null,null,0));
        var c=route.Selected!.Value;
        EncounterRoutePoint[] legs=[new(sample.Start,0),new(c.Gap,1.25),new(c.Through,3.15),new(c.End,3.9)];
        var normal=new EncounterRoute(s.EncounterId,s.CapturedAt,EncounterRouteKind.Ready,legs,0,0,0,"test");
        var other=new Eo30WingRoute();
        Assert.Null(other.Select(tracker,s,Observe(sample.Start,.4f),6,null,normal,0));
        Assert.Equal("existing-route",other.Reason);
    }

    [Fact]
    public void Stop_using_the_gap_on_new_hazards_and_never_remove_their_hints()
    {
        var sample=Cases[0];
        foreach(var action in new[]{31844,31850,31847,31848})
        {
            var tracker=new Eo30HeadTracker();
            var route=new Eo30WingRoute();
            var s=Prime(tracker,sample,.4f);
            Assert.NotNull(route.Select(tracker,s,Observe(sample.Start,.4f),6,null,null,0));
            var heads=sample.At(.5f);
            var changed=Scene(heads,.5f,sample.Deadline,action==31844);
            if (action!=31844) changed=changed with { Hazards=[..changed.Hazards,
                new(new SDCircle(Center,6),Zero.AddSeconds(2),EncounterHazardKind.Impact)] };
            var original=changed.Hazards;
            tracker.Observe(changed,heads,action==31844 ? 0 : 2);
            Assert.Null(route.Select(tracker,changed,Observe(sample.Start,.5f),6,null,null,0));
            Assert.Same(original,changed.Hazards);
            Assert.Null(route.Selected);
        }
    }

    [Fact]
    public void Restrictions_and_lost_slack_cannot_preserve_an_old_command()
    {
        var tracker=new Eo30HeadTracker();var sample=Cases[0];
        var s=Prime(tracker,sample,.4f);var route=new Eo30WingRoute();
        var o=Observe(sample.Start,.4f);
        Assert.NotNull(route.Select(tracker,s,o,6,null,null,0));
        foreach(var blocked in new[]{o with { MovementLocked=true },o with { PendingDisplacement=true },
            o with { ForcedMovement=true },o with { At=Zero.AddSeconds(2) }})
            Assert.Null(route.Select(tracker,s,blocked,6,null,null,0));
        Assert.Null(route.Select(tracker,s,o,1,null,null,0));
        Assert.NotNull(route.Select(tracker,s,o,6,null,null,0));
        var a=sample.At(.5f);
        s=Scene(a,.5f,sample.Deadline);
        tracker.Observe(s,a,2,castRemaining:4);
        Assert.Null(route.Select(tracker,s,Observe(sample.Start,.5f),6,null,null,0));
        var late=Prime(tracker,sample,5.4f);
        Assert.Null(route.Select(tracker,late,Observe(sample.Start,5.4f),18.6f,null,null,0));
        Assert.Equal("late",route.Reason);
    }

    [Fact]
    public void Incoherent_or_closed_rows_and_non_Orthos_encounters_yield_to_the_original_planner()
    {
        foreach(string kind in new[]{"horizontal","opposed","stationary","closed","blink","wrong-zone","dead","wrong-boss","missing","extra-obstacle","other-cast"})
        {
            var tracker=new Eo30HeadTracker();
            var route=new Eo30WingRoute();
            for(int j=0;j<=6;j++)
            {
                float t=j*.1f;
                var heads=Cases[0].At(t);
                for(int i=0;i<heads.Length;i++)
                {
                    var h=heads[i];
                    if (kind=="stationary") heads[i]=Cases[0].At(0)[i];
                    if (kind=="horizontal" || kind=="opposed" && i%2==0)
                        heads[i]=h with { Position=new(-310+t*3,-316+i*4),Facing=Vector2.UnitX };
                    if (kind=="closed") heads[i]=h with { Position=new(-314+i*4,h.Position.Y) };
                }
                if (kind=="blink" && j==6) heads[2]=heads[2] with { Position=new(-301,-294) };
                var snap=Scene(heads,t,6);
                if (kind=="wrong-zone") snap=snap with { Territory=1290 };
                if (kind=="wrong-boss") snap=snap with { BossOID=15772 };
                if (kind=="dead") snap=snap with { BossDead=true };
                if (kind=="extra-obstacle") snap=snap with { TemporaryObstacles=[..snap.TemporaryObstacles,new SDCircle(Center,2)] };
                tracker.Observe(snap,kind=="missing" && j==6 ? heads[1..] : heads,2,kind=="other-cast");
                var cmd=route.Select(tracker,snap,Observe(Cases[0].Start,t),6,null,null,0);
                if (j==6) Assert.True(cmd==null,kind);
            }
        }
        Assert.Equal(0,Eo30WingRoute.SeparationSquared(new(-4,0),new(4,0)));
    }

    [Fact]
    public void Capture_requires_actual_helper_casts_and_active_animation_and_resets_on_exit()
    {
        // Use the runtime's real actor/party operations without constructing
        // ClientState, whose action registry requires live game sheets.
        var world=(WorldState)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(WorldState));
        world.CurrentZone=1101;
        world.Modified=new();
        var actors=new ActorState();
        typeof(WorldState).GetField(nameof(WorldState.Actors))!.SetValue(world,actors);
        typeof(WorldState).GetField(nameof(WorldState.Party))!.SetValue(world,new PartyState(actors));
        Actor Spawn(ulong id,uint oid,ActorType type)
        {
            var actor=(Actor)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(Actor));
            actor.InstanceID=id;
            actor.OID=oid;
            actor.Type=type;
            actor.Statuses=new ActorStatus[Actor.NumStatuses];
            actor.PendingStatuses=new();
            actors.Actors.Add(id,actor);
            return actor;
        }
        var player=Spawn(100,1,ActorType.Player);
        world.Execute(new PartyState.OpModify(0,new(1,100,false,"test")));
        world.Execute(new ActorState.OpCombat(100,true));
        var helper=Spawn(101,9020,ActorType.Helper);
        var second=Spawn(102,9020,ActorType.Helper);
        var wing=new ActorCastInfo { Action=new ActionID(ActionType.Spell,31846),TotalTime=6 };
        helper.CastInfo=second.CastInfo=wing;
        var parked=Spawn(103,15771,ActorType.Enemy);
        var sample=Cases[0];
        foreach(var h in sample.At(0))
        {
            Spawn(h.Id,15771,ActorType.Enemy);
            world.Execute(new ActorState.OpModelState(h.Id,new(0,1,0)));
        }
        var tracker=new Eo30HeadTracker();
        void Feed(float t)
        {
            var heads=sample.At(t);
            foreach(var h in heads)
                world.Execute(new ActorState.OpMove(h.Id,new(h.Position.X,0,h.Position.Y,0)));
            tracker.Capture(world,Scene(heads,t,6),3,30);
        }
        for(int j=0;j<6;j++) Feed(j*.1f);
        Assert.NotNull(tracker.Current);
        Assert.Equal(8,tracker.Current.Heads.Length);
        Assert.DoesNotContain(tracker.Current.Heads,h=>h.Id==parked.InstanceID);
        var effect=new ActorCastEvent(new ActionID(ActionType.Spell,31842),player.InstanceID,0,1,default,1,1,default);
        effect.Targets.Add(new(player.InstanceID,default));
        tracker.Effect(helper,effect,world);
        tracker.Effect(helper,effect,world);
        world.Execute(new ActorState.OpStatus(100,0,new(2213,1,Zero.AddSeconds(60),101)));
        Feed(.6f);
        Feed(.7f);
        world.Execute(new ActorState.OpStatus(100,0,new(2213,2,Zero.AddSeconds(60),101)));
        Feed(.8f);
        int notices=0;
        tracker.Drain((_,_)=>notices++);
        Assert.Equal(3,notices);
        second.CastInfo=new ActorCastInfo { Action=new ActionID(ActionType.Spell,31850) };
        Feed(.9f);
        Assert.Null(tracker.Current);
        second.CastInfo=wing;
        Feed(1f);
        Assert.NotNull(tracker.Current);
        world.Execute(new ActorState.OpCombat(100,false));
        Feed(1.1f);
        Assert.Null(tracker.Current);
    }

    [Theory]
    [InlineData(4f,false)]
    [InlineData(2.5f,true)]
    public void Clock_alone_cannot_complete_a_leg_and_falling_speed_prioritizes_wings(float actualAfterDrop,bool emergency)
    {
        var tracker=new Eo30HeadTracker();
        var sample=Cases[0];
        var route=new Eo30WingRoute();
        var s=Prime(tracker,sample,.8f);
        Assert.NotNull(route.Select(tracker,s,Observe(sample.Start,.8f),18.6f,null,null,0));
        for(int i=1;i<=5;i++)
        {
            float t=.8f+i*.1f;
            var a=sample.At(t);
            s=Scene(a,t,sample.Deadline);
            tracker.Observe(s,a,2);
            route.Select(tracker,s,Observe(sample.Start,t),18.6f,null,null,0);
            Assert.DoesNotContain(route.Reason,new[]{"cross","return"});
        }
        Assert.Null(route.Selected);

        tracker=new Eo30HeadTracker();
        route=new Eo30WingRoute();
        var pos=sample.Start;
        bool returned=false, diagonal=false;
        float nearest=99;
        for(int i=0;i<=300;i++)
        {
            float t=.8f+i/60f;
            if(i==0) s=Prime(tracker,sample,t);
            else if(i%6==0)
            {
                var a=sample.At(t);
                s=Scene(a,t,sample.Deadline);
                tracker.Observe(s,a,2);
            }
            var from=pos;
            float actual=t<1.8f?6:actualAfterDrop;
            var v=new Vector2(-actual,0);
            var state=Observe(pos,t) with { Velocity=v, DisplacementVelocity=v };
            if (route.Select(tracker,s,state,18.6f,null,null,0) is { } cmd)
            {
                var d=cmd.Target-pos;
                if(route.Reason=="wing-priority") returned=true;
                if(route.Selected is { Variant: >0 }) diagonal=true;
                pos+=Vector2.Normalize(d)*Math.Min(d.Length(),actual/60);
            }
            for (int h=0;h<sample.X.Length;h++)
                nearest=Math.Min(nearest,MathF.Sqrt(Eo30WingRoute.SeparationSquared(
                    from-sample.Position(h,t),pos-sample.Position(h,t+1f/60))));
        }
        Assert.Equal(emergency,returned);
        if (!emergency)
        {
            Assert.True(diagonal);
            Assert.True(nearest>=3.3f);
        }
        Assert.InRange(Math.Abs(pos.X-Center.X),0,3);
    }

    [Fact]
    public void Captured_side_wave_and_tail_controls_cannot_select_a_southbound_lane()
    {
        // 15587 and 15615: four diagonal paths after Whei Morn.
        Vector2[] positions=[new(-298.5f,-295.3f),new(-299.6f,-296.4f),new(-300.1f,-296.2f),new(-297,-294.2f)];
        Vector2[] deltas=[new(-3.1f,5.08f),new(-4.18f,4.29f),new(-4.35f,3.28f),new(-2.27f,5.49f)];
        var tracker=new Eo30HeadTracker();
        for(int i=0;i<=10;i++)
        {
            float time=i*.1f;
            Head[] heads=new Head[4];
            for (int j=0;j<heads.Length;j++)
                heads[j]=new((ulong)(j+1),positions[j]+deltas[j]*(time/2),Vector2.Normalize(deltas[j]));
            tracker.Observe(Scene(heads,time,6),heads,2);
            Assert.Null(tracker.Current);
            // 15150: front wave with a single tail rectangle.
            var front=Cases[0].At(time);
            tracker.Observe(Scene(front,time,6,true),front,0,true);
            Assert.Null(tracker.Current);
        }
    }
}
