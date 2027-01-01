#nullable enable
using System;
using System.Linq;
using System.Numerics;
using BossMod;
using MasterPlayer.MechanicRuntime;
using DeepDungeon.Fsd.Dalamud.Coord;
using Xunit;

namespace FsdInteractionChecks;

public sealed class Eo10MineClearanceTests
{
    private static readonly DateTime T=DateTime.UnixEpoch.AddDays(4);
    private static readonly WPos Center=new(-300,-300);
    private static readonly EncounterHintState Normal=new([],default,AIHints.SpecialMode.Normal,default,default,
        false,float.MaxValue,0,0,0,0,false,default){ModuleName=Eo10MineClearance.Module};

    private static (EncounterPlanningSnapshot Snapshot,Vector2 Start,double At) Case(int line)
    {
        (Vector2 start, double at,Vector2[] mines)=line switch {
            13268=>(new Vector2(-295.5f,-280.5f),1.999325,new Vector2[]{new(-287.00696f,-300.00763f),new(-287.00696f,-313.0083f),new(-287.00696f,-287.00696f)}),
            13932=>(new Vector2(-304.5f,-293.5f),2.0200155,new Vector2[]{new(-313.0083f,-300.00763f),new(-313.0083f,-313.0083f),new(-313.0083f,-287.00696f)}),
            14098=>(new Vector2(-304.5f,-293.5f),4.8964423,new Vector2[]{new(-313.0083f,-300.00763f),new(-313.0083f,-287.00696f),new(-287.00696f,-313.0083f),new(-287.00696f,-300.00763f)}),
            _=>throw new ArgumentOutOfRangeException()
        };
        var h=mines.Select(m=>new EncounterHazard(new SDCircle(new(m.X,m.Y),10),T.AddSeconds(at),EncounterHazardKind.Impact)
            {Geometry=new("Circle",m.X,m.Y,OuterRadius:10)}).ToArray();
        return (new(1099,42,15700,T,new(-300,0,-300),1.8f,true,false,Center,new ArenaBoundsSquare(19.5f),h,[],[],[])
            {Hints=Normal},start,at);
    }

    private static NavigationObservation Observe(Vector2 p,double elapsed)=>
        new(p,default,T.AddSeconds(elapsed),NavigationMotion.Instant);

    [Theory]
    [InlineData(13268)]
    [InlineData(13932)]
    [InlineData(14098)]
    public void Stationary_edge_replays_clear_the_entire_wave_at_multiple_frame_rates(int line)
    {
        var (s,p,at)=Case(line);
        var pl=new NavigationPlanner();
        var baseline=pl.Plan(new NavigationRequest(T,p,p,26.8f,6,null,s){PlayerId=1,Observation=Observe(p,0)},default);
        var f=new NavigationFollower(); f.Adopt(baseline);
        var wait=f.Step(Observe(p,0));
        Assert.NotEqual(NavigationCommandKind.Move,wait.Kind);
        var target=pl.CurrentTerrain;
        foreach(int fps in new[]{30,60,90})
        foreach(double lag in new[]{0,.35,.65})
        {
            var route=new Eo10MineClearance();
            var current=p;
            Vector2? end=null;
            for(int frame=0;frame/(double)fps<at;frame++)
            {
                double elapsed=frame/(double)fps;
                var obs=Observe(current,elapsed);
                float speed=elapsed<.9?6:10.2f;
                var step=route.Select(s with {CapturedAt=obs.At},obs,1,speed,6,target,false,wait,baseline,f.Index);
                Assert.True(step.HasValue,$"{line} {frame}");
                if(frame==0)
                {
                    Assert.Equal(NavigationCommandKind.Move,step.Value.Kind);
                    Assert.InRange(route.FromGap,.68f,.72f);
                    Assert.True(route.ToGap>=2.5f);
                    end=step.Value.Target;
                }
                if(step.Value.Kind==NavigationCommandKind.Move && elapsed>=lag)
                {
                    Assert.Equal(end,step.Value.Target);
                    Vector2 delta=step.Value.Target-current;
                    current+=Vector2.Normalize(delta)*Math.Min(speed/fps,delta.Length());
                }
                Assert.True(s.Arena.Contains(new WPos(current.X,current.Y)-Center));
                Assert.All(s.Hazards,h=>Assert.True(h.Shape.Distance(new(current.X,current.Y))>=.60f));
            }
            Assert.True(Vector2.Distance(current,end!.Value)<.11f);
            Assert.All(s.Hazards,h=>Assert.True(h.Shape.Distance(new(current.X,current.Y))>2.3f));
        }
    }

    [Fact]
    public void Do_not_take_over_safe_positions_ordinary_moves_mixed_waves_or_other_encounters()
    {
        var (s,p,at)=Case(13932);
        var obs=Observe(p,0);
        var wait=new NavigationCommand(NavigationCommandKind.Wait,p);
        var route=new Eo10MineClearance();
        Assert.Null(route.Select(s,Observe(new(-300,-300),0),1,6,null,null,false,wait));
        Assert.Null(route.Select(s,obs,1,6,null,null,false,new(NavigationCommandKind.Move,new(-300,-300))));
        Assert.Null(route.Select(s,obs,1,6,null,null,false,wait with {Correction=p}));
        Assert.Null(route.Select(s,obs,1,6,null,null,false,wait,
            new(42,T,EncounterRouteKind.Ready,[new(p,0),new(p,1),new(new(-300,-300),1.8)],0,0,0,"future")));
        Assert.Null(route.Select(s,obs,1,6,null,null,true,wait));
        Assert.Null(route.Select(s,obs,1,6,null,new SolidWall(),false,wait));
        foreach(var other in new[]{s with {Territory=1105},s with {BossOID=15643},s with {BossDead=true},
            s with {Hints=Normal with {ModuleName="Other"}},s with {CapturedAt=T.AddSeconds(-1)},
            s with {Hazards=[..s.Hazards,s.Hazards[0] with {Activation=T.AddSeconds(at+1.9)}]},
            s with {Hazards=[new(new SDCircle(Center,20),T.AddSeconds(at),EncounterHazardKind.Impact)]},
            s with {Hazards=[..s.Hazards,new(new SDRect(Center,default(Angle),12,12,4),T.AddSeconds(at),EncounterHazardKind.Impact)]}})
            Assert.Null(route.Select(other,obs,1,6,6,null,false,wait));
        Assert.Null(route.Select(s,obs with {MovementLocked=true},1,6,null,null,false,wait));
        Assert.Null(route.Select(s,obs with {PendingDisplacement=true},1,6,null,null,false,wait));
        Assert.Null(route.Select(s,obs,1,1,1,null,false,wait));
        route.Reset();
        Assert.NotNull(route.Select(s,obs,1,6,null,null,false,wait));
        Assert.Null(route.Select(s with {Hazards=[]},obs,1,6,null,null,false,wait));
    }

    internal sealed class SolidWall : INavigationGrid
    {
        public int Width=>1;
        public int Height=>1;
        public bool IsFree(int x,int y)=>false;
        public (int x,int y) WorldToGrid(Vector3 p)=>(0,0);
        public Vector3 GridToWorld(int x,int y)=>default;
        public bool CanStand(Vector3 p)=>false;
        public bool CanTraverse(Vector3 a,Vector3 b)=>false;
    }
    [Theory]
    [InlineData(6)]
    [InlineData(10.2f)]
    [InlineData(18.6f)]
    public void A_changed_wave_or_user_takeover_cancels_an_active_adjustment(float speed)
    {
        var (s,p,at)=Case(14098);
        var route=new Eo10MineClearance();
        var wait=new NavigationCommand(NavigationCommandKind.Wait,p);
        var o=Observe(p,0);
        var first=route.Select(s,o,1,speed,6,null,false,wait);
        Assert.True(first?.Kind==NavigationCommandKind.Move);
        Assert.Null(route.Select(s,o,1,speed,6,null,true,wait));
        Assert.NotNull(route.Select(s,o,1,speed,6,null,false,wait));
        Assert.Null(route.Select(s,o,1,speed,6,new SolidWall(),false,wait));
        Assert.NotNull(route.Select(s,o,1,speed,6,null,false,wait));
        Assert.Null(route.Select(s with {Hazards=[..s.Hazards,s.Hazards[0] with {Activation=T.AddSeconds(at+.8)}]},
            o,1,speed,6,null,false,wait));
        Assert.Null(route.Select(s,o with {MovementLocked=true},1,speed,6,null,false,wait));
        Assert.NotNull(route.Select(s,o with {Motion=new NavigationMotion(50)},1,speed,6,null,false,wait));
    }

}
