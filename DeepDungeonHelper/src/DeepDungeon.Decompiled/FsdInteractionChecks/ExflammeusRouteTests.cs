#nullable enable
using System;
using System.Numerics;
using System.Collections.Generic;
using BossMod;
using DeepDungeon.Fsd.Dalamud.Coord;
using MasterPlayer.MechanicRuntime;
using Xunit;

namespace FsdInteractionChecks;

public sealed class ExflammeusRouteTests
{
    private static readonly DateTime Zero=DateTime.UnixEpoch.AddDays(2);
    private static readonly EncounterHintState Hints=new([],default,AIHints.SpecialMode.Normal,default,default,
        false,float.MaxValue,0,0,0,0,false,default){ModuleName=ExflammeusRoute.Module};
    private static readonly WPos C=new(-600,-300);
    private static readonly Vector2[] Starts=[new(-595.5024f,-295.53558f),new(-596.00195f,-287.42667f)];
    private static readonly Vector2[] A=[new(-595.758f,-304.24963f),new(-617.02905f,-300.00763f),new(-588.0064f,-287.98352f)];
    private static readonly Vector2[] B=[new(-595.758f,-295.76562f),new(-612.0241f,-287.98352f),new(-600,-317.00616f)];
    private static readonly Vector2[] D=[new(-604.2725f,-295.76562f),new(-612.0241f,-312.03174f),new(-583.00146f,-300.00763f)];
    private static readonly Vector2[] E=[new(-604.2725f,-304.24963f),new(-600,-283.0091f),new(-588.0064f,-312.03174f)];

    internal static EncounterPlanningSnapshot Sample(int run,double t)
    {
        // 095539697, actual circles from plans at lines 1729 and 3467.
        var hazards=new List<EncounterHazard>();
        void Add(Vector2[] group,double at)
        {
            if(t>at) return;
            foreach(var v in group)hazards.Add(new(new SDCircle(new(v.X,v.Y),8),Zero.AddSeconds(at),EncounterHazardKind.Impact)
                {Geometry=new("Circle",v.X,v.Y,OuterRadius:8)});
        }
        if(run==0)
        {
            Add(A,1.60457);Add(B,3.02323);Add(D,4.50867);
            if(t>=1.1493)Add(E,6.04191);
        }
        else { Add(D,1.19775);Add(E,2.60354); }
        var scene=new EncounterPlanningSnapshot(1108,(ulong)(run==0?1073746024:1073746092),15612,Zero.AddSeconds(t),
            new(-600,0,-300),7,true,false,C,new ArenaBoundsCircle(20),hazards.ToArray(),[],[],[]){Hints=Hints};
        return OrthosArenaGuard.ProtectExcalibur(scene,null);
    }

    [Theory]
    [InlineData(0,6f,.99)]
    [InlineData(1,6f,1.38)]
    [InlineData(0,11.16f,.99)]
    [InlineData(1,11.16f,1.38)]
    [InlineData(0,6f,0)]
    [InlineData(1,6f,0)]
    public void Earlier_escape_uses_live_speed_and_survives_the_observed_start_delay(int run,float speed,double delay)
    {
        var planner=new ExflammeusRoute();
        Vector2 player=Starts[run],velocity=default;
        double first=-1,elapsed=0;
        int hits=0,waves=0;
        const double step=.025;
        double until=run==0?6.045:2.61;
        var points=new List<EncounterRoutePoint>{new(player,0)};
        while(elapsed<until)
        {
            var s=Sample(run,elapsed);
            var o=new NavigationObservation(player,velocity,s.CapturedAt,NavigationMotion.Instant);
            var cmd=planner.Select(s,o,1,speed,6,null,false,null);
            velocity=default;
            if(cmd is { Kind:NavigationCommandKind.Move } move)
            {
                Assert.True(OrthosArenaGuard.Allows(s,player,move));
                if(first<0) first=elapsed;
                if (elapsed-first>=delay)
                {
                    var dir=move.Target-player;
                    velocity=Vector2.Normalize(dir)*Math.Min(speed,dir.Length()/(float)step);
                    player+=velocity*(float)step;
                }
            }
            foreach(var h in s.Hazards)
            {
                var at=(h.Activation-Zero).TotalSeconds;
                if(at>elapsed && at<=elapsed+step)
                {
                    waves++;
                    if(h.Shape.Distance(new(player.X,player.Y))<.6f) hits++;
                }
            }
            elapsed+=step;
            points.Add(new(player,elapsed){CommandVelocity=velocity});
            Assert.True(s.Arena.Contains(new WPos(player.X,player.Y)-C));
        }
        Assert.True(first>=0 && first<(run==0?1.38:1.20), $"start {first} {planner.Reason}");
        Assert.Equal(run==0?12:6,waves);
        Assert.True(hits==0,$"{hits} contacts, started {first}, player {player}, {planner.Reason}");
        var all=Sample(run,0);
        if(run==0) all=all with { Hazards=Sample(0,1.15).Hazards };
        var req=new EncounterRouteRequest(all,Zero,1,Starts[run],Starts[run],0,speed,default)
            { Observation=new(Starts[run],default,Zero,NavigationMotion.Instant) };
        var check=EncounterCandidateValidator.Evaluate(req,points.ToArray(),elapsed);
        Assert.True(check.GeometryValid && check.Complete && check.Violations==0 && !check.TimingUnresolved,check.ToString());
    }

    [Fact]
    public void Rejects_early_departures_through_prior_waves_unrelated_shapes_and_manual_input()
    {
        var s=Sample(0,0);
        var r=new ExflammeusRoute();
        var o=new NavigationObservation(Starts[0],default,Zero,NavigationMotion.Instant);
        Assert.Null(r.Select(s,o with {MovementLocked=true},1,6,6,null,false,null));
        Assert.Null(r.Select(s,o with {ForcedMovement=true},1,6,6,null,false,null));
        Assert.Null(r.Select(s,o with {PendingDisplacement=true},1,6,6,null,false,null));
        Assert.Null(r.Select(s with {BossDead=true},o,1,6,6,null,false,null));
        Assert.Null(r.Select(s with {Territory=1102},o,1,6,6,null,false,null));
        Assert.Null(r.Select(s with {Hints=Hints with {ModuleName="other"}},o,1,6,6,null,false,null));
        Assert.Null(r.Select(s with {Hazards=[..s.Hazards,new(new SDCircle(C,5),Zero.AddSeconds(2),EncounterHazardKind.Impact)]},o,1,6,6,null,false,null));
        Assert.Equal(NavigationCommandKind.Wait,r.Select(s,o,1,6,6,null,true,null)!.Value.Kind);
        Assert.Null(r.Select(s,o,1,1,1,null,false,null));
        var safe=Sample(1,1.5);
        var inside=o with {Position=new(-596,-294),At=safe.CapturedAt};
        Assert.All(safe.Hazards,h=>Assert.True(h.Shape.Distance(new(-596,-294))>1));
        Assert.Null(r.Select(safe,inside,1,6,6,null,false,null));
        Assert.Null(r.Select(s,o with {At=o.At.AddSeconds(1)},1,6,6,null,false,null));
    }
}