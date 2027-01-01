#nullable enable
using System;
using System.Numerics;
using System.Threading;
using BossMod;
using MasterPlayer.MechanicRuntime;
using K=BossMod.Components.GenericKnockback;

namespace DeepDungeon.Fsd.Dalamud.Coord;

// Full trajectory simulations, distinct from the grid expansion count.
// Use further candidates only when the first pass fails. The two stages
// share unused capacity and never replace a safe primary route.
internal static class BossSearchBudget
{
    internal const int Primary=32;
    internal const int Total=Primary*2;
}

// Last, bounded pass independent of the primary planner. Keep the original
// route unless the same simulator verifies a complete replacement with
// no hits, no exposure and no unresolved events.
internal static class BudgetEscape
{
    internal const string Reason="ddh-budget-safe";
    private const float Buffer=.60f;
    private const int MaxChecks=BossSearchBudget.Total;
    private static bool Profile(EncounterPlanningSnapshot s) => (s.Territory,s.BossOID) is
        (772,8785) or (1101,15770) or (1102,15645) or (1105,15643) or (1106,15640) or
        (1281,17933) or (1282,18524) or (1284,17931) or (1286,18910) or (1287,18508) or (1288,18525);

    internal static bool Eligible(in NavigationRequest q,EncounterRoute original) =>
        q.Region==null && q.PlayerId!=0 && q.AttackApproachTarget==0 &&
        (original.Kind==EncounterRouteKind.NoRoute || original.PredictedHits>0 || original.Exposure>0) &&
        q.Encounter is {BossDead:false,EncounterId:not 0,UsesDutyTerrain:false} s &&
        Profile(s) && original.EncounterId==s.EncounterId;

    internal static EncounterRoute Resolve(in NavigationRequest q,EncounterRoute original,bool capped,
        INavigationGrid? terrain,CancellationToken cancel)
        => ResolveMeasured(q,original,capped,terrain,cancel,out _);

    // -1 = outside the supported profiles, 0 = all candidates rejected by geometry.
    internal static EncounterRoute ResolveMeasured(in NavigationRequest q,EncounterRoute original,bool capped,
        INavigationGrid? terrain,CancellationToken cancel,out int simulations)
    {
        simulations=-1;
        if (!capped || !Eligible(q,original) || q.Encounter is not { } s ||
            q.Observation is not { } o || !BossCastWindows.CanMove(s,o,q.Speed) ||
            o.Motion.HasInertia || s.Chasers.Length>0 || s.ChasingHazards.Length>0 ||
            s.MovingObstacles.Length>0 || s.Residence!=null || s.Hints is not {Mode:AIHints.SpecialMode.Normal} hints ||
            hints.StackGoals.Length!=0 || s.Hazards.Length>48 || s.Knockbacks.Length>3 ||
            s.Hazards.Length==0 && s.Knockbacks.Length==0 || cancel.IsCancellationRequested)
            return original;

        double until=.5;
        foreach (var h in s.Hazards)
        {
            if (h.Activation!=default && h.Activation!=DateTime.MaxValue)
                until=Math.Max(until,(h.Activation-q.Now).TotalSeconds);
            if (h.ExpiresAt is { } end && end!=DateTime.MaxValue) until=Math.Max(until,(end-q.Now).TotalSeconds);
        }
        foreach (var k in s.Knockbacks)
        {
            if(!k.Timing.Available || k.Source.Kind!=K.Kind.AwayFromOrigin ||
                k.PathDependentImmunityStatus!=0 || k.StopAfterWall || k.Source.SafeWalls is {Length:>0} ||
                (s.BossOID,k.Source.ActionID) is not ((15645,31467) or (18524,43455) or (17931,42128)) ||
                k.Source.Activation<=q.Now || k.Source.Distance<=0) return original;
            until=Math.Max(until,(k.Source.Activation-q.Now).TotalSeconds+k.Timing.ApplicationDelay+k.Timing.Duration);
        }
        if (!(until<=20)) return original;
        var req=new EncounterRouteRequest(s,q.Now,q.PlayerId,q.Position,q.Goal,q.GoalRadius,q.Speed,default)
            {Observation=o,Grid=terrain,Terrain=terrain};
        var search=new Search(req,until+.4,cancel);
        var route=search.Run();
        simulations=search.Checks;
        return route ?? original;
    }

    // The follower treats the last ten centimetres as arrived. At a
    // crystal intersection this can exceed the remaining safety margin.
    // Finish only this already validated leg, without position correction.
    internal static NavigationCommand Settle(EncounterPlanningSnapshot? s,EncounterRoute? route,
        NavigationObservation o,NavigationCommand command,INavigationGrid? grid)
    {
        if (route is not { Reason:Reason, Points.Length:>=2 } || s is not
            {Territory:1105,BossOID:15643,BossDead:false} || route.EncounterId!=s.EncounterId ||
            s.Knockbacks.Length!=0 || o.MovementLocked || o.ForcedMovement || o.PendingDisplacement ||
            s.Hints?.HoldMovement(o.At)==true || command.Kind is not (NavigationCommandKind.Wait or NavigationCommandKind.Complete) ||
            !CrystalTarget(s,out var goal) || Vector2.DistanceSquared(goal,route.Points[^1].Position)>.0001f)
            return command;
        float d=Vector2.Distance(o.Position,goal);
        if (d is <=.025f or >.12f || grid!=null && !grid.CanTraverse(new(o.Position.X,0,o.Position.Y),new(goal.X,0,goal.Y)))
            return command;
        return new(NavigationCommandKind.Move,goal);
    }

    // The first segment alone cannot prove a previously safe stationary
    // endpoint still survives a new wave. Verify the remaining timeline on
    // handoff with the live origin, speed, hazards and knockback timestamps.
    internal static bool Current(EncounterRoute route,in NavigationRequest previous,NavigationObservation o,
        float speed,EncounterPlanningSnapshot? s,INavigationGrid? grid)
    {
        if (route.Reason!=Reason) return true;
        double age=(o.At-route.OriginUtc).TotalSeconds;
        if (age is < -.01 or > .25 || s==null || previous.Encounter is not { } old ||
            s.EncounterId!=route.EncounterId || old.Territory!=s.Territory || old.BossOID!=s.BossOID ||
            s.Hazards.Length!=old.Hazards.Length || s.Knockbacks.Length!=old.Knockbacks.Length ||
            !BossCastWindows.CanMove(s,o,speed) || o.Motion.HasInertia || s.Chasers.Length!=0 ||
            s.ChasingHazards.Length!=0 || s.Residence!=null || s.MovingObstacles.Length!=0 ||
            s.Hints is not {Mode:AIHints.SpecialMode.Normal} || route.Points.Length is <2 or >14)
            return false;

        for(int i=0;i<old.Knockbacks.Length;i++)
        {
            var prior=old.Knockbacks[i]; var live=s.Knockbacks[i];
            if(prior.Source.ActionID!=live.Source.ActionID || prior.Source.Origin!=live.Source.Origin ||
                prior.Source.Activation!=live.Source.Activation || prior.Source.Kind!=live.Source.Kind ||
                prior.Source.Distance!=live.Source.Distance || !live.Timing.Available ||
                prior.Timing!=live.Timing || prior.StopAtWall!=live.StopAtWall ||
                live.Source.Activation<=o.At) return false;
        }
        for(int i=0;i<s.Hazards.Length;i++)
            if (s.Hazards[i].Activation!=old.Hazards[i].Activation ||
                s.Hazards[i].Kind!=old.Hazards[i].Kind || s.Hazards[i].Shape.GetType()!=old.Hazards[i].Shape.GetType())
                return false;
        var req=new EncounterRouteRequest(s,o.At,previous.PlayerId,o.Position,previous.Goal,previous.GoalRadius,speed,default)
            {Observation=o,Grid=grid,Terrain=grid};
        Span<EncounterRoutePoint> points=stackalloc EncounterRoutePoint[14];
        int n=1;
        points[0]=new(o.Position,0);
        for(int i=1;i<route.Points.Length;i++)
        {
            var pt=route.Points[i];
            if(pt.CommandVelocity is { } move && move!=Vector2.Zero)
            {
                var offset=pt.Position-points[n-1].Position;
                if(offset.LengthSquared()<.0001f) continue;
                if(grid!=null && !grid.CanTraverseXZ(points[n-1].Position,pt.Position)) return false;
                points[n]=new(pt.Position,points[n-1].Seconds+offset.Length()/speed)
                    {CommandVelocity=Vector2.Normalize(offset)*speed};
            }
            else
            {
                double at=pt.Seconds-age;
                if(at<=0 && n==1 && i==1) continue;
                if(at<=points[n-1].Seconds)return false;
                points[n]=pt with {Seconds=at};
            }
            ++n;
        }
        if(n<2)return false;
        var result=EncounterCandidateValidator.Evaluate(req,points[..n],points[n-1].Seconds);
        return result is {GeometryValid:true,Complete:true,TimingUnresolved:false,
            StaleChase:false,Violations:0,Exposure:<=0};
    }

    private static bool CrystalTarget(EncounterPlanningSnapshot s,out Vector2 target) =>
        Search.CrystalPocket(s,out target);

    private readonly record struct Candidate(Vector2 Target,float Score);
    private struct Search(EncounterRouteRequest req,double horizon,CancellationToken token)
    {
        private int _checks;
        internal readonly int Checks=>_checks;
        private Vector2 Center => new(req.Snapshot.ArenaCenter.X,req.Snapshot.ArenaCenter.Z);
        private bool Clear(Vector2 a,Vector2 b) =>
            float.IsFinite(b.LengthSquared()) &&
            req.Snapshot.Arena.Contains(new WPos(b.X,b.Y)-req.Snapshot.ArenaCenter) &&
            OrthosArenaGuard.Allows(req.Snapshot,a,new(NavigationCommandKind.Move,b)) &&
            (req.Grid==null || req.Grid.CanTraverse(new(a.X,0,a.Y),new(b.X,0,b.Y)));

        private bool Verified(ReadOnlySpan<EncounterRoutePoint> points)
        {
            if (_checks>=MaxChecks || token.IsCancellationRequested) return false;
            ++_checks;
            var result=EncounterCandidateValidator.Evaluate(req,points,horizon);
            return result is { GeometryValid:true,Complete:true,TimingUnresolved:false,
                StaleChase:false,Violations:0,Exposure:<=0 };
        }

        private EncounterRoute Ready(ReadOnlySpan<EncounterRoutePoint> points) =>
            new(req.Snapshot.EncounterId,req.Now,EncounterRouteKind.Ready,points.ToArray(),0,0,_checks,Reason)
                {AllowCorrection=false,Complete=true,Timed=true};

        internal EncounterRoute? Run()
        {
            var s=req.Snapshot;
            if(s.BossOID==17931 && s.Knockbacks.Length>=2)
                return Chain();
            if(s.Knockbacks.Length>1)return null;
            if(s.BossOID==15643 && s.Knockbacks.Length==0 && CrystalPocket(s,out var pocket))
            {
                var checkedPocket=Test(pocket);
                if (checkedPocket!=null) return checkedPocket;
            }

            Span<Candidate> options=stackalloc Candidate[MaxChecks];
            var center=Center;
            var radius=s.Arena.Radius;
            // Retain the entire old lattice first. Only on failure, sample
            // the gaps halfway between its rays. Unused checks roll over.
            for(int pass=0;pass<2;pass++)
            {
                int count=0;
                if(pass==0) Consider(req.Position,options,ref count);
                foreach(var ring in Rings)
                {
                    if(token.IsCancellationRequested) return null;
                    float r=ring*radius;
                    for(int j=0;j<32;++j)
                    {
                        float a=(j+pass*.5f)*(MathF.Tau/32);
                        var point=center+new Vector2(MathF.Cos(a),MathF.Sin(a))*r;
                        Consider(point,options,ref count,pass!=0);
                    }
                }
                int limit=pass==0 ? BossSearchBudget.Primary : MaxChecks;
                for(int j=0;j<count && _checks<limit;j++)
                {
                    if(token.IsCancellationRequested)return null;
                    if(Test(options[j].Target) is { } result) return result;
                }
            }
            return null;
        }

        private static ReadOnlySpan<float> Rings=>[.085f,.16f,.21f,.32f,.5f,.68f,.81f,.92f];
        private static float ToSegment(Vector2 start,Vector2 end,Vector2 point)
        {
            var leg=end-start;
            var amount=Math.Clamp(Vector2.Dot(point-start,leg)/Math.Max(.0001f,leg.LengthSquared()),0,1);
            return Vector2.DistanceSquared(point,start+leg*amount);
        }

        private void Consider(Vector2 point,Span<Candidate> choices,ref int count,bool refine=false)
        {
            var s=req.Snapshot;
            float length=Vector2.Distance(point,req.Position);
            double arrival=length/req.Speed+.18;
            double impact=s.Knockbacks.Length==0?horizon:(s.Knockbacks[0].Source.Activation-req.Now).TotalSeconds;
            if (arrival+.08>=impact || !s.Arena.Contains(new WPos(point.X,point.Y)-s.ArenaCenter))return;
            float gap=2.5f;
            foreach(var h in s.Hazards)
            {
                double t=(h.Activation-req.Now).TotalSeconds;
                if(t>impact || t<0 && h.Kind==EncounterHazardKind.Impact)continue;
                if(h.ExpiresAt is { } expires && expires<req.Now) continue;
                if(t<=0 && h.Kind==EncounterHazardKind.Persistent && h.ExpiresAt==null &&
                    h.Shape is SDCircle && h.Geometry is {Kind:"Circle",OuterRadius:>0} ring)
                {
                    // Static wind pools can reject a cut across the circle
                    // here, without repeatedly simulating the whole fight.
                    float radius=ring.OuterRadius+Buffer;
                    if(ToSegment(req.Position,point,new(ring.OriginX,ring.OriginZ))<radius*radius)return;
                }
                var at=t>0 && t<arrival
                    ? Vector2.Lerp(req.Position,point,Math.Clamp((float)((t-.18)*req.Speed)/Math.Max(.001f,length),0,1)) : point;
                float margin=h.Shape.Distance(new(at.X,at.Y))-Buffer;
                if(!float.IsFinite(margin) || margin<0)return;
                gap=Math.Min(gap,margin);
            }
            float score=gap-.045f*length;
            if (refine && s.Knockbacks is [{StopAtWall:false} push])
            {
                // Don't spend a second pass on the same attractive inner
                // ring when the opposite side of the knockback is occupied.
                // This only changes the order; the simulator decides safety.
                var src=push.Source;
                var delta=point-new Vector2(src.Origin.X,src.Origin.Z);
                if(delta.LengthSquared()<.04f)return;
                var landing=point+Vector2.Normalize(delta)*src.Distance;
                double finish=impact+push.Timing.ApplicationDelay+push.Timing.Duration;
                float post=2.5f;
                foreach(var h in s.Hazards)
                {
                    if(h.Kind!=EncounterHazardKind.Impact || (h.Activation-req.Now).TotalSeconds<finish) continue;
                    float d=h.Shape.Distance(new(landing.X,landing.Y))-Buffer;
                    if(float.IsFinite(d))post=Math.Min(post,d);
                }
                score=Math.Min(post,gap)-.045f*length;
                if(post<0)score-=3;
            }
            int atIndex=count;
            while(atIndex>0 && choices[atIndex-1].Score<score) --atIndex;
            if(atIndex>=choices.Length)return;
            for(int i=Math.Min(count,choices.Length-1);i>atIndex;--i)choices[i]=choices[i-1];
            choices[atIndex]=new(point,score);
            count=Math.Min(choices.Length,count+1);
        }

        private EncounterRoute? Test(Vector2 target)
        {
            var s=req.Snapshot;
            Vector2 start=req.Position;
            if (!Clear(start,target))return null;
            float distance=Vector2.Distance(start,target);
            if(distance<.10f) target=start;
            Span<EncounterRoutePoint> points=stackalloc EncounterRoutePoint[6];
            Vector2 landing=target;
            double impact=horizon,finish=horizon;
            if (s.Knockbacks.Length==1)
            {
                var kb=s.Knockbacks[0];var source=kb.Source;
                impact=(source.Activation-req.Now).TotalSeconds;
                finish=impact+kb.Timing.ApplicationDelay+kb.Timing.Duration;
                WPos w=new(target.X,target.Y);
                if (source.Shape!=null && !source.Shape.Check(w,source.Origin,source.Direction))return null;
                if ((w-source.Origin).LengthSq()<.04f)return null;
                var dir=(w-source.Origin).Normalized();
                var push=source.Distance;
                if (kb.StopAtWall)
                    push=Math.Min(push,s.Arena.IntersectRay(w-s.ArenaCenter,in dir)-Math.Max(.001f,kb.HitboxRadius-.499f));
                if (!(push>0))return null;
                landing+=new Vector2(dir.X,dir.Z)*push;
                if (!Clear(target,landing))return null;
            }
            // Verify both an immediate start and a modest late start.
            for (int pass=1;pass>=0;--pass)
            {
                int n=0;
                points[n++]=new(start,0);
                double delay=pass*.18;
                if(distance>=.1f)
                {
                    double arrival=distance/req.Speed+delay;
                    if(arrival+.08>=impact)return null;
                    if(delay>0) points[n++]=new(start,delay);
                    points[n++]=new(target,arrival){CommandVelocity=Vector2.Normalize(target-start)*req.Speed};
                }
                if(s.Knockbacks.Length==1)
                {
                    points[n++]=new(target,impact){CommandVelocity=Vector2.Zero};
                    points[n++]=new(landing,finish){CommandVelocity=Vector2.Zero,GameDriven=true};
                }
                points[n++]=new(landing,horizon){CommandVelocity=Vector2.Zero};
                if(!Verified(points[..n]))return null;
                if(pass==0 || distance<.10f)return Ready(points[..n]);
            }
            return null;
        }

        // Aeturna's four crystal circles leave a gap between normal grid
        // cells. Intersect their bisectors with the boss-to-crystal rays.
        internal static bool CrystalPocket(EncounterPlanningSnapshot s,out Vector2 target)
        {
            target=default;
            if(s.Hazards.Length!=5)return false;
            Span<Vector2> crystal=stackalloc Vector2[4];
            int n=0;
            var c=new Vector2(s.BossPosition.X,s.BossPosition.Z);
            foreach(var h in s.Hazards)
            {
                if(h.Shape is SDDonut && Math.Abs(h.Shape.Distance(new(c.X,c.Y))-6)<.05f) continue;
                if(n>=4 || h.Shape is not SDCircle || h.Geometry is not {Kind:"Circle",OuterRadius:8} g)return false;
                crystal[n++]=new Vector2(g.OriginX,g.OriginZ)-c;
            }
            if(n!=4)return false;
            float best=0;
            for(int i=0;i<n;i++)
            {
                var a=crystal[i];
                if (a.LengthSquared()<1)continue;
                var axis=Vector2.Normalize(a);
                for(int j=0;j<n;j++)
                {
                    if(i==j)continue;
                    var b=crystal[j];
                    float denom=2*Vector2.Dot(axis,a-b);
                    if(Math.Abs(denom)<.001f)continue;
                    float t=(a.LengthSquared()-b.LengthSquared())/denom;
                    if(!(t>0 && t<6-Buffer))continue;
                    var p=c+axis*t;
                    float score=float.PositiveInfinity;
                    foreach(var h in s.Hazards)
                        score=Math.Min(score,h.Shape.Distance(new(p.X,p.Y))-Buffer);
                    if(score>best){best=score;target=p;}
                }
            }
            return best>.04f;
        }

        // A single stop cannot solve successive Saltwater Shots. Stand just
        // beyond each origin along the direction of the next one, then move
        // again after the observed displacement. The validator applies each
        // forced transition; no game-driven leg is issued as a walk command.
        private EncounterRoute? Chain()
        {
            Span<EncounterRoutePoint> points=stackalloc EncounterRoutePoint[14];
            foreach(float angle in Angles)
            foreach(float offset in Offsets)
            {
                if(token.IsCancellationRequested || _checks>=MaxChecks)return null;
                var rotate=Matrix3x2.CreateRotation(angle*MathF.PI/180);
                var pushes=req.Snapshot.Knockbacks;
                int n=1;
                Vector2 from=req.Position;
                points[0]=new(from,0);
                double t=0;
                bool valid=true;
                for(int i=0;i<pushes.Length;i++)
                {
                    var k=pushes[i];
                    var src=k.Source;
                    var origin=new Vector2(src.Origin.X,src.Origin.Z);
                    var next=i+1<pushes.Length ? new Vector2(pushes[i+1].Source.Origin.X,pushes[i+1].Source.Origin.Z) : Center;
                    if(k.StopAtWall || (next-origin).LengthSquared()<1) {valid=false;break;}
                    var axis=Vector2.Transform(Vector2.Normalize(next-origin),rotate);
                    var pre=origin+offset*axis;
                    var post=pre+src.Distance*axis;
                    double at=(src.Activation-req.Now).TotalSeconds;
                    double duration=Vector2.Distance(pre,from)/req.Speed;
                    if(duration<.01 || t+duration+.28>at || !Clear(from,pre) || !Clear(pre,post) ||
                        src.Shape!=null && !src.Shape.Check(new WPos(pre.X,pre.Y),src.Origin,src.Direction) ||
                        Vector2.Distance(Center,post)>req.Snapshot.Arena.Radius-1)
                        {valid=false;break;}
                    points[n++]=new(from,t+.15){CommandVelocity=Vector2.Zero};
                    points[n++]=new(pre,t+.15+duration){CommandVelocity=Vector2.Normalize(pre-from)*req.Speed};
                    points[n++]=new(pre,at){CommandVelocity=Vector2.Zero};
                    t=at+k.Timing.ApplicationDelay+k.Timing.Duration+.001;
                    points[n++]=new(post,t){CommandVelocity=Vector2.Zero,GameDriven=true};
                    from=post;
                }
                if(!valid)continue;
                points[n++]=new(from,horizon){CommandVelocity=Vector2.Zero};
                if(Verified(points[..n]))return Ready(points[..n]);
            }
            return null;
        }
        private static ReadOnlySpan<float> Angles=>[0,3,-3,6,-6,9,-9,12,-12,13,-13];
        private static ReadOnlySpan<float> Offsets=>[4,3,5,2,6,7];
    }
}