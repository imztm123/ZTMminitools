#nullable enable
using System;
using System.Numerics;
using BossMod;
using DeepDungeon.Fsd.Core;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Coord;

// PT30 Divine Favor only. The chaser in the current encounter, not a visual
// cast or the name of an ability, identifies the marked player and impact clock.
internal sealed class Pt30ChaseRoute
{
    internal const uint First=44918, Repeat=44919;
    private const float Mid=16.5f, Inner=15.2f, Outer=17.8f;
    private const float AngleStep=.235f;
    private int _generation, _sense;
    private ulong _encounter;
    private Vector2? _next;
    private DateTime _issuedAt;
    private int _left;
    internal int Checked { get; private set; }
    internal string Reason { get; private set; }="idle";
    internal int Direction => _sense;
    internal int Remaining => _left;
    internal float Margin { get; private set; }
    internal int Lane { get; private set; }

    internal static bool Read(EncounterPlanningSnapshot s,ulong player,out EncounterChaser chase)
    {
        chase=default;
        if (!BossCastWindows.Matches(4,30,s) || player==0 || s.Arena is not ArenaBoundsCustom ||
            s.ChasingHazards.Length!=1 || s.Chasers.Length!=1) return false;
        chase=s.ChasingHazards[0];
        return chase==s.Chasers[0] && chase.TargetId==player &&
            chase.Remaining is >=1 and <=8 && chase.NextActivation!=default &&
            Math.Abs(chase.Radius-4)<.01f && Math.Abs(chase.StepDistance-3.5f)<.01f &&
            Math.Abs(chase.Interval-.6)<.01 &&
            Math.Abs(chase.NextStepDistance-(chase.Remaining==8?0:chase.StepDistance))<.01f &&
            float.IsFinite(chase.PreviousPosition.X+chase.PreviousPosition.Z);
    }

    internal void Reset()
    {
        _generation=_sense=_left=Lane=Checked=0;
        _encounter=0; _next=null; _issuedAt=default; Margin=0;
    }

    private NavigationCommand? Pass(string why)
    {
        Reason=why;
        _next=null;
        _issuedAt=default;
        _sense=0;
        return null;
    }

    private readonly record struct Option(Vector2 Aim,int Sign,int Lane,float Clearance,bool Normal);

    internal NavigationCommand? Select(BossCastWindows.Frame f, NavigationObservation o,ulong player,
        float speed,INavigationGrid? grid,NavigationCommand? normal,double delay)
    {
        var s=f.Snapshot;
        int priorLane=Lane is -3 or -1 or 1 or 3 ? Lane : 0;
        Checked=0; Lane=0; Margin=0;
        if (f.Action is not (First or Repeat) || f.Target!=player || f.Resolved ||
            !Read(s,player,out var chase) || !BossCastWindows.CanMove(f,o,speed) ||
            s.Knockbacks.Length!=0 || s.MovingObstacles.Length!=0 || s.Residence!=null ||
            !double.IsFinite(delay) || delay is <0 or >.25 || speed is <1 or >25)
        {
            Reset();
            return Pass("restricted");
        }
        double next=(chase.NextActivation-o.At).TotalSeconds;
        if (next is < -.12 or > 4.2) return Pass("stale-chase");
        if (_generation!=f.Generation || _encounter!=s.EncounterId || chase.Remaining>_left)
        {
            Reset();
            _generation=f.Generation;
            _encounter=s.EncounterId;
        }
        _left=chase.Remaining;
        var plan=new Trial(f,o,player,speed,grid,chase,next,delay);
        // Prefer a continuation that is safe through the last remaining impact.
        // A short endpoint alone never authorizes steering toward a platform.
        int first=_sense==0 ? plan.Sense(o.Velocity) : _sense;
        if (first==0 && normal is { Kind:NavigationCommandKind.Move } original)
            first=plan.Sense(original.Target-o.Position);
        if (first==0) first=1;
        if (_next is { } held && Vector2.DistanceSquared(held,o.Position)>.25f &&
            plan.Sense(held-o.Position)==first)
        {
            // Only the same command can consume its original startup budget.
            // A late, blocked or changed command must pay the full delay again.
            double elapsed=(o.At-_issuedAt).TotalSeconds;
            var continued=elapsed>=0 && elapsed<=delay && o.Velocity.LengthSquared()<.0625f
                ? new Trial(f,o,player,speed,grid,chase,next,delay-elapsed) : plan;
            if (Try(continued,first,priorLane,held,false,out var keep)) return Accept(keep,"continue");
        }
        _issuedAt=o.At;

        Option? best=null;
        for (int side=0;side<2;side++)
        {
            int sign=side==0?first:-first;
            if (normal is {Kind:NavigationCommandKind.Move,Correction:null} walk &&
                plan.OnRing(walk.Target) && plan.Sense(walk.Target-o.Position)==sign &&
                Vector2.DistanceSquared(walk.Target,o.Position)>=.25f &&
                Try(plan,sign,0,walk.Target,true,out var existing))
            {
                // An existing safe heading wins unless it needlessly reverses us.
                if (side==0 || best==null) return Accept(existing,"normal-ring");
            }
            if (Try(plan,sign,0,null,false,out var arc) && (!best.HasValue ||
                _sense==0 && arc.Clearance>best.Value.Clearance+.65f)) best=arc;
        }
        if (best is { } ring) return Accept(ring,"ring");
        if (Vector2.Distance(o.Position,plan.Center)<Inner)
        {
            // A sharp radial exit from the inside spoke can leave too little
            // lead. Try a diagonal onto the inner edge then ease outward;
            // the actual arena geometry still rejects cuts across the hole.
            var relative=o.Position-plan.Center;
            for (int side=0;side<2;side++)
            {
                int sign=side==0?first:-first;
                float theta=MathF.Atan2(relative.Y,relative.X)+sign*AngleStep*1.5f;
                Vector2 to=plan.Center+new Vector2(MathF.Cos(theta),MathF.Sin(theta))*(Inner+.2f);
                if (Try(plan,sign,1,to,false,out var exit)) return Accept(exit,"join-ring");
            }
        }

        // Shift tracks, then try a short bypass through a platform mouth. Every
        // bypass must make it back to the annulus and survive the whole chain.
        foreach (int lane in Lanes)
        {
            // At high speed a full lap can bring the player back to the fire.
            // Only an isolated chase can use the far side as a validated stop.
            if (lane==3 && (s.Hazards.Length!=0 || s.TemporaryObstacles.Length!=0 ||
                s.StaticObstacles.Length!=0 || !plan.OnRing(o.Position))) continue;
            for (int side=0;side<2;side++)
            {
                int sign=side==0?first:-first;
                if (Try(plan,sign,lane,null,false,out var alternate))
                    return Accept(alternate,lane==3?"far-side":lane==-3?"finish-arc":Math.Abs(lane)==1?"lane":"platform-return");
            }
        }
        return Pass("ordinary-planner");
    }

    private static readonly int[] Lanes=[1,-1,-3,3,2,-2];

    private bool Try(in Trial plan,int sign,int lane,Vector2? first,bool normal,out Option option)
    {
        ++Checked;
        return plan.Build(sign,lane,first,normal,out option);
    }

    private NavigationCommand? Accept(Option choice,string reason)
    {
        _sense=choice.Sign;
        _next=choice.Normal?null:choice.Aim;
        Margin=choice.Clearance;
        Lane=choice.Lane;
        Reason=reason;
        return choice.Normal?null:new NavigationCommand(NavigationCommandKind.Move,choice.Aim);
    }

    private readonly struct Trial(BossCastWindows.Frame f, NavigationObservation o, ulong player,
        float speed,INavigationGrid? grid,EncounterChaser chase,double next,double delay)
    {
        internal Vector2 Center => new(f.Snapshot.ArenaCenter.X,f.Snapshot.ArenaCenter.Z);
        internal bool OnRing(Vector2 p) => Vector2.Distance(p,Center) is >=Inner and <=Outer;
        internal int Sense(Vector2 v)
        {
            var p=o.Position-Center;
            float cross=p.X*v.Y-p.Y*v.X;
            return float.IsFinite(cross) && Math.Abs(cross)>.01f ? Math.Sign(cross) : 0;
        }

        internal bool Build(int sign,int lane,Vector2? first,bool normal,out Option option)
        {
            option=default;
            var start=o.Position;
            var s=f.Snapshot;
            var center=Center;
            double horizon=Math.Max(.15,next+(chase.Remaining-1)*chase.Interval+.18);
            float radius=lane switch {1 or 3=>Outer-.2f,-1=>Inner+.2f,_=>Mid};
            var previousFire=new Vector2(chase.PreviousPosition.X,chase.PreviousPosition.Z);
            var opposite=center-previousFire;
            float far=MathF.Atan2(opposite.Y,opposite.X);
            Span<EncounterRoutePoint> path=stackalloc EncounterRoutePoint[80];
            path[0]=new(start,0);
            int n=1;
            Vector2 from=start,aim=default,velocity=o.Velocity;
            double time=0;
            if (velocity.LengthSquared()<.0625f && delay>0)
            {
                time=delay;
                path[n++]=new(start,time);
                velocity=default;
            }
            bool viaPlatform=false;
            bool outside=!OnRing(start);
            int legs=0;
            while ((time<horizon || outside || legs==0) && n<path.Length)
            {
                Vector2 offset=from-center;
                float bearing=MathF.Atan2(offset.Y,offset.X);
                float theta=bearing+sign*AngleStep;
                bool endArc=false;
                if (lane==3)
                {
                    float gap=sign*MathF.IEEERemainder(far-bearing,MathF.Tau);
                    if (gap<0) gap+=MathF.Tau;
                    if (gap<=AngleStep) { theta=far; endArc=true; }
                }
                float track=radius;
                if (lane==-3)
                {
                    // In a close footrace, let the last two strides straighten
                    // across the width of the ring instead of cutting inward.
                    float progress=(float)((time-next-(chase.Remaining-3)*chase.Interval)/(2*chase.Interval));
                    track=Inner+.2f+(Outer-Inner-.4f)*Math.Clamp(progress,0,1);
                }
                if (Math.Abs(lane)==2 && !viaPlatform && !outside &&
                    Math.Abs(MathF.IEEERemainder(theta,MathF.PI/2))<AngleStep*.50f)
                {
                    // A shallow dogleg, never an endpoint against the back wall.
                    theta-=MathF.IEEERemainder(theta,MathF.PI/2);
                    track=Mid+Math.Sign(lane)*3.75f;
                    viaPlatform=true;
                }
                Vector2 to=legs==0 && first.HasValue?first.Value:
                    center+new Vector2(MathF.Cos(theta),MathF.Sin(theta))*track;
                if (legs++==0) aim=to;
                var delta=to-from;
                float length=delta.Length();
                if (!float.IsFinite(length) || length<.05f ||
                    grid!=null && !grid.CanTraverse(new(from.X,0,from.Y),new(to.X,0,to.Y))) return false;
                foreach (var ally in f.Allies)
                {
                    var rel=ally-from;
                    float t=Math.Clamp(Vector2.Dot(rel,delta)/delta.LengthSquared(),0,1);
                    if (!float.IsFinite(t) || (rel-delta*t).LengthSquared()<4.6f*4.6f) return false;
                }
                double duration=o.Motion.TravelSeconds(length,velocity.Length(),speed);
                if (!double.IsFinite(duration) || duration<=0) return false;
                time+=duration;
                velocity=delta*(speed/length);
                path[n++]=new(to,time){CommandVelocity=velocity};
                outside=!OnRing(to);
                from=to;
                if (endArc && n<path.Length && time<horizon)
                {
                    time=horizon;
                    path[n++]=new(from,time){CommandVelocity=Vector2.Zero};
                }
            }
            if (outside || time<horizon || Math.Abs(lane)==2 && !viaPlatform) return false;

            // Reject intersecting trajectories before the full terrain, motion,
            // timed hazards and collision simulation. Re-anchor to each real hit.
            var previous=chase.PreviousPosition;
            float clearance=float.MaxValue;
            int segment=1;
            for (int hit=0;hit<chase.Remaining;hit++)
            {
                double at=Math.Max(0,next+hit*chase.Interval);
                while(segment<n-1 && path[segment].Seconds<at) ++segment;
                var a=path[segment-1];
                var b=path[segment];
                var v=a.CommandVelocity ?? (segment==1 ? o.Velocity : default);
                Vector2 pos=a.Position+o.Motion.Advance(ref v,b.CommandVelocity??default,at-a.Seconds);
                var diff=new WPos(pos.X,pos.Y)-previous;
                float step=hit==0?chase.NextStepDistance:chase.StepDistance;
                previous=(diff.Length()>step? previous+diff.Normalized()*step:new WPos(pos.X,pos.Y)).Quantized();
                clearance=MathF.Min(clearance,Vector2.Distance(pos,new Vector2(previous.X,previous.Z))-chase.Radius);
                if (!(clearance>=.60f+speed*.15f)) return false;
            }
            var request=new EncounterRouteRequest(s,o.At,player,start,aim,0,speed,default)
                {Observation=o,Grid=grid};
            var result=EncounterCandidateValidator.Evaluate(request,path[..n],time);
            if (result is not {GeometryValid:true,Complete:true,Violations:0,TimingUnresolved:false,
                StaleChase:false,Exposure:<=0}) return false;
            option=new(aim,sign,lane,clearance,normal);
            return true;
        }
    }
}
