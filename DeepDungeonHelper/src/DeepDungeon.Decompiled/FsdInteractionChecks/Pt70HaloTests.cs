#nullable enable
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Reflection;
using BossMod;
using DeepDungeon.Fsd.Dalamud.Coord;
using MasterPlayer.MechanicRuntime;
using K=BossMod.Components.GenericKnockback;
using Xunit;

namespace FsdInteractionChecks;

public sealed class Pt70HaloTests
{
    private static readonly DateTime Zero=DateTime.UnixEpoch.AddHours(1);
    private static readonly WPos C=new(-300,-300);
    private static readonly Vector2 Origin=new(-300,-300);
    // 034029523.jsonl, plans 683 & 1786. Local offsets fitted to the
    // recorded SDDonut signed distances. Not production routing coordinates.
    private static readonly Vector2[] Ring=[new(7.50f,-.01f),new(5.49f,-5.50f),new(-.01f,-7.52f),
        new(-5.5f,-5.50f),new(-7.52f,-.01f),new(-5.50f,5.49f),new(-.01f,7.50f),new(5.49f,5.49f)];
    private static readonly EncounterHintState Hints=new([],default,AIHints.SpecialMode.Normal,default,default,
        false,float.MaxValue,0,0,0,0,false,default) {ModuleName=Pt70HintGuard.Module};
    private static readonly ArenaBoundsCustom Arena=new([new BossMod.Polygon(C,10.0015f,72)]);
    private static WPos W(Vector2 p) => new(p.X,p.Y);
    private static NavigationObservation Observe(Vector2 pos,double t) =>
        new(pos,default,Zero.AddSeconds(t),NavigationMotion.Instant);

    private static KnockbackPrediction Push(double time,uint action=43431)
    {
        var source=new K.Knockback(C,7,Zero.AddSeconds(time),kind:K.Kind.AwayFromOrigin,actionID:action);
        object boxed=new KnockbackPrediction(source,false,false,.5f,0)
            { Timing=new(.03333333,.70,action,0,true) };
        typeof(KnockbackPrediction).GetProperty("UnsafeLanding",BindingFlags.NonPublic|BindingFlags.Instance)!
            .SetValue(boxed,new SDInvertedCircle(C,9.5f));
        return (KnockbackPrediction)boxed;
    }

    private static EncounterPlanningSnapshot Scene(double time,EncounterHazard[] hazards,KnockbackPrediction[] kb) =>
        new(1287,1073756845,0x484C,Zero.AddSeconds(time),new(-300,0,-300),7,true,false,
            C,Arena,hazards,[],[],[]) {Hints=Hints,Knockbacks=kb};

    private static EncounterHazard Ball(Vector2 offset,double at,bool forecast=false,ulong source=0) =>
        new(new SDDonut(W(Origin+offset),3,20),Zero.AddSeconds(at),EncounterHazardKind.Impact,source,forecast);
    private static EncounterHazard Center(double at) =>
        new(new SDInvertedCircle(C,2.5f),Zero.AddSeconds(at),EncounterHazardKind.Impact);

    [Fact]
    public void Forecast_is_available_without_a_push_and_existing_entries_are_not_duplicated()
    {
        var a=new AIHints();
        var list=Pt70HintGuard.Future(a);
        Assert.NotNull(list);
        for(int i=1;i<8;i++)
        {
            var h=Ball(Ring[i],4+i*2.5);
            list!.Add(new(h.Shape,h.Activation,(ulong)(100+i)){ SingleImpact=true });
        }
        var s=Scene(0,[Ball(Ring[0],4)],[]);
        var all=Pt70HintGuard.Apply(4,70,s,a);
        Assert.Equal(8,all.Hazards.Length);
        for(int i=0;i<8;i++)
        {
            var h=all.Hazards[i];
            Assert.Equal(i!=0,h.Predicted);
            Assert.NotNull(h.Geometry);
            Assert.True(Vector2.Distance(new(h.Geometry!.OriginX,h.Geometry.OriginZ),Origin+Ring[i])<.002f);
        }
        var again=Pt70HintGuard.Apply(4,70,all with { Knockbacks=[Push(24),Push(20,44266)] },a);
        Assert.Equal(8,again.Hazards.Length);
        Assert.Equal(44266u,Assert.Single(again.Knockbacks).Source.ActionID);
        Assert.Equal(7,list!.Count);
        Assert.Single(s.Hazards);
        var awaiting=Pt70HintGuard.Apply(4,70,Scene(0,[],[Push(4)]),new AIHints());
        Assert.Empty(awaiting.Knockbacks);
    }

    [Theory]
    [InlineData(0,6f)]
    [InlineData(1,6f)]
    [InlineData(0,18.54f)]
    [InlineData(1,18.54f)]
    [InlineData(0,3.5f)]
    [InlineData(1,3.5f)]
    public void Both_ring_waves_replay_through_every_impact_before_center(int wave,float speed)
    {
        // Actual eight cast times and first observations of the next active shape.
        double[] times=wave==0 ? [4.5834,7.1549,9.6153,12.1122,14.6093,17.0978,19.5965,22.1146]
            : [4.9153,7.4425,9.9333,12.4224,14.9581,17.4403,19.9253,22.4229];
        double[] change=wave==0 ? [4.6173,7.1207,9.6411,12.0761,14.5855,17.0723,19.5975,22.054]
            : [4.9258,7.4542,9.9834,12.4267,14.9564,17.4461,19.894,22.427];
        double pushAt=wave==0 ? 25.54908:25.84342;
        double observed=wave==0 ? 17.55898:17.852;
        var a=new AIHints();
        Vector2 start=wave==0?new(-298.3901f,-300.4026f):new(-298.56937f,-300.0898f);
        var p=start;
        var points=new List<EncounterRoutePoint>{new(start,0)};
        var handoff=new Pt70HintGuard.Handoff();
        int checkedHits=0,idx=0;
        double t=.75; // initial rotating-sector casts have ended
        points.Add(new(p,t));
        var push=Push(pushAt);
        var forecast=new EncounterHazard[8];
        for(int i=0;i<8;i++)forecast[i]=Ball(Ring[i],times[i],i!=0,(ulong)(101+i));
        double step=.05;
        while(t<pushAt)
        {
            while(idx<8&&change[idx]<=t)idx++;
            var list=Pt70HintGuard.Future(a)!;
            list.Clear();
            for(int k=idx+1;k<8;k++)list.Add(new(forecast[k].Shape,forecast[k].Activation,(ulong)(101+k)){SingleImpact=true});
            var raw=Scene(t,idx==8?[Center(pushAt)]:[forecast[idx] with {Predicted=false}], t>=observed?[push]:[]);
            var s=Pt70HintGuard.Apply(4,70,raw,a);
            Assert.Equal(idx==8?1:0,s.Knockbacks.Length);
            if(idx<8)Assert.Equal(8-idx,s.Hazards.Length);
            var obs=Observe(p,t);
            var candidate=Pt70HintGuard.Select(s,obs,speed,null,false);
            Assert.NotNull(candidate);
            var cmd=handoff.Resolve(s.EncounterId,obs,candidate!.Value);
            if (idx<8 && cmd.Kind==NavigationCommandKind.Move)
                Assert.True(forecast[idx].Shape.Distance(W(cmd.Target))>.6f);
            // Keep commanded velocity before rounding the world position. A
            // delta of two large float coordinates can exceed the speed cap.
            Vector2 input=default;
            if (cmd.Kind==NavigationCommandKind.Move)
            {
                Vector2 diff=cmd.Target-p;
                input=Vector2.Normalize(diff)*Math.Min(speed,diff.Length()/(float)step);
                p+=input*(float)step;
            }
            Assert.True(s.Arena.Contains(W(p)-C));
            if (checkedHits<8 && times[checkedHits]<=t+step)
            {
                float margin=forecast[checkedHits].Shape.Distance(W(p));
                Assert.True(margin>=.6f,$"wave {wave} ball {checkedHits+1} speed {speed} clearance {margin}");
                checkedHits++;
            }
            t+=step;
            points.Add(new(p,t){CommandVelocity=input});
        }
        Assert.Equal(8,checkedHits);
        Assert.True(Vector2.Distance(p,Origin)<=2.5f);
        Assert.True(Vector2.Distance(p,Origin)+7<10);
        var request=new EncounterRouteRequest(Scene(0,forecast,[]),Zero,1,start,start,0,speed,default)
            {Observation=Observe(start,0)};
        var check=EncounterCandidateValidator.Evaluate(request,points.ToArray(),t);
        Assert.True(check.GeometryValid && check.Complete && !check.TimingUnresolved,check.ToString());
        Assert.Equal(0,check.Violations);
        var withPush=Scene(0,[..forecast,Center(pushAt)],[push]);
        points.Add(new(p,t+1){CommandVelocity=Vector2.Zero});
        var all=EncounterCandidateValidator.Evaluate(request with {Snapshot=withPush},points.ToArray(),t+1);
        Assert.True(all.GeometryValid && all.Complete && !all.TimingUnresolved && all.Violations==0,all.ToString());
    }

    [Theory]
    [InlineData(0,-303.64783f,-294.47437f,-298.40393f,-299.71826f,2.0604597)]
    [InlineData(1,-302.67197f,-293.3562f,-297.42807f,-298.6001f,2.0867081)]
    public void Early_groan_never_selects_the_recorded_escape_or_a_recovery_backstep(
        int wave,float x,float z,float bx,float bz,double delay)
    {
        var here=new Vector2(x,z);
        var seventh=Ball(Ring[6],delay);
        var last=Ball(Ring[7],delay+2.5,true,884);
        Assert.True(seventh.Shape.Distance(new WPos(bx,bz))<0);
        var raw=Scene(0,[seventh,last],[Push(7.99)]);
        var s=Pt70HintGuard.Apply(4,70,raw,new AIHints());
        Assert.Empty(s.Knockbacks);
        var request=new EncounterRouteRequest(s,Zero,1,here,Origin,32,18.54f,default)
            {Observation=Observe(here,0)};
        var route=new EncounterHintPlanner(searchBudget:1,searchRounds:1).Plan(request,default);
        // The output guard runs independently of this plan and its budget.
        Assert.NotNull(route);
        var leg=Pt70HintGuard.Select(s,Observe(here,0),18.54f,null,false);
        Assert.True(leg.HasValue && leg.Value.Remaining==2);
        Assert.True(seventh.Shape.Distance(W(leg!.Value.Command.Target))>.6f);
        foreach (int number in new[]{6,7})
        {
            var inside=Origin+Ring[number];
            var expired=Pt70HintGuard.Apply(4,70,Scene(10,[Ball(Ring[number],9)],[Push(13)]),new AIHints());
            var obs=Observe(inside,10);
            var held=Pt70HintGuard.Select(expired,obs,6,null,false);
            Assert.True(held.HasValue && held.Value.Command.Kind==NavigationCommandKind.Wait);
            Assert.True(Pt70HintGuard.Select(expired,obs with {MovementLocked=true},6,null,false)!.Value.Phase=="yield");
            Assert.True(Pt70HintGuard.Select(expired,obs with {ForcedMovement=true},6,null,false)!.Value.Phase=="yield");
            Assert.True(Pt70HintGuard.Select(expired,obs,6,null,true)!.Value.Phase=="yield");
            Assert.Equal("blocked",Pt70HintGuard.Select(expired,Observe(Origin,10),6,new Walls(),false)!.Value.Phase);
        }
        Assert.InRange(wave,0,1);
    }

    [Fact]
    public void A_sphere_overlapping_prior_rotating_sectors_and_other_modules_stays_on_the_base_planner()
    {
        var raw=Scene(0,[Ball(Ring[0],5)],[Push(10)]);
        var a=new AIHints();
        foreach(var outside in new[]{raw with {BossOID=0x4872},raw with {Territory=1289},
            raw with {BossDead=true},raw with {Hints=Hints with {ModuleName="Other"}},raw with {Hints=null}})
        {
            Assert.Same(outside,Pt70HintGuard.Apply(4,70,outside,a));
            Assert.Null(Pt70HintGuard.Select(outside,Observe(Origin,0),6,null,false));
        }
        Assert.Same(raw,Pt70HintGuard.Apply(4,30,raw,a));
        Assert.Same(raw,Pt70HintGuard.Apply(3,70,raw,a));
        var s=Pt70HintGuard.Apply(4,70,raw with { Hazards=[raw.Hazards[0],
            new(new SDCircle(C,2),Zero.AddSeconds(1),EncounterHazardKind.Impact)] },a);
        Assert.Equal(2,s.Hazards.Length);
        Assert.Null(Pt70HintGuard.Select(s,Observe(Origin,0),6,null,false));
        Assert.False(Pt70HintGuard.Read(new SDDonut(C,2,20),C,out _));
        Assert.False(Pt70HintGuard.Read(new SDDonut(C,3,12),C,out _));
        var rim=Pt70HintGuard.Apply(4,70,Scene(0,[Ball(new(-10.02f,0),3)],[]),a);
        var move=Pt70HintGuard.Select(rim,Observe(Origin,0),6,null,false);
        Assert.True(move.HasValue && Vector2.Distance(move.Value.Command.Target,Origin)<9.5f);
    }

    private sealed class Walls : INavigationGrid
    {
        public int Width=>1;
        public int Height=>1;
        public bool CanStand(Vector3 position)=>false;
        public bool CanTraverse(Vector3 from,Vector3 to)=>false;
        public (int x,int y) WorldToGrid(Vector3 p)=>(0,0);
        public Vector3 GridToWorld(int x,int y)=>default;
        public bool IsFree(int x,int y)=>false;
    }

    [Theory]
    [InlineData(-1,6f)]
    [InlineData(1,6f)]
    [InlineData(-1,18.54f)]
    [InlineData(1,18.54f)]
    public void Ten_spheres_cross_the_arena_and_follow_cast_finish_instead_of_nominal_time(int sign,float speed)
    {
        // Real cross-shaped sequences include a 1.1s delay between the two lines.
        // Repeat mirrored as well. A rim sphere must remain inside arena bounds.
        var a=new AIHints();
        Vector2 p=Origin;
        var handoff=new Pt70HintGuard.Handoff();
        double start=0;
        var path=new List<EncounterRoutePoint>{new(p,0)};
        var all=new EncounterHazard[10];
        for(int k=0;k<10;k++)
        {
            var offset=k<5 ? new Vector2((k-2)*5*sign,0) : new Vector2(0,(k-7)*5*sign);
            all[k]=Ball(offset,3+k*2.5+(k>=5?1.1:0),k>0,(ulong)(k+1));
        }
        for(int k=0;k<all.Length;k++)
        {
            var list=Pt70HintGuard.Future(a)!;
            list.Clear();
            for(int j=k+1;j<all.Length;j++)
                list.Add(new(all[j].Shape,all[j].Activation,all[j].SourceId){SingleImpact=true});
            double end=(all[k].Activation-Zero).TotalSeconds;
            while(start<end-.001)
            {
                var live=all[k] with {Predicted=false};
                if(k==5 && start<end-1.5) live=live with {Activation=live.Activation.AddSeconds(-1.1)};
                var s=Pt70HintGuard.Apply(4,70,Scene(start,[live],[]),a);
                Assert.Equal(10-k,s.Hazards.Length);
                var o=Observe(p,start);
                var step=Pt70HintGuard.Select(s,o,speed,null,false);
                Assert.NotNull(step);
                var cmd=handoff.Resolve(s.EncounterId,o,step!.Value);
                Vector2 v=default;
                if(cmd.Kind==NavigationCommandKind.Move)
                {
                    var diff=cmd.Target-p;
                    v=Vector2.Normalize(diff)*Math.Min(speed,diff.Length()/.05f);
                    p+=v*.05f;
                }
                start+=.05;
                path.Add(new(p,start){CommandVelocity=v});
            }
            Assert.True(all[k].Shape.Distance(W(p))>=.6f,$"ball {k}, position {p}");
        }
        var r=new EncounterRouteRequest(Scene(0,all,[]),Zero,1,Origin,Origin,0,speed,default)
            {Observation=Observe(Origin,0)};
        var result=EncounterCandidateValidator.Evaluate(r,path.ToArray(),start);
        Assert.True(result.GeometryValid && result.Complete && result.Violations==0,result.ToString());
    }

}
