#nullable enable
using System;
using System.Numerics;
using BossMod;
using MasterPlayer.MechanicRuntime;
using K=BossMod.Components.GenericKnockback;

namespace DeepDungeon.Fsd.Dalamud.Coord;

// Malacoda only. Every retained stop and waypoint is rechecked against the
// current forecast. The original follower continues to own a safe route.
internal sealed class Pt90MeteorRoute
{
    // One common budget across boss searches. Use at most the first
    // half for direct approaches so bends cannot be starved.
    internal const int DirectLimit=BossSearchBudget.Primary, TotalLimit=BossSearchBudget.Total;
    private readonly record struct Leg(Vector2 Via,Vector2 Stop,bool Bend=false);
    private Leg? _old;
    private int _generation;
    private ulong _encounter;
    private DateTime _push;
    internal Vector2? Landing { get; private set; }
    internal Vector2? Stop => _old?.Stop;
    internal int Checked { get; private set; }
    internal string Reason { get; private set; }="idle";
    internal void Reset()
    {
        _old=null; Landing=null; _encounter=0; _push=default; Checked=0;
    }

    // An installed guard is not proof of immunity. Keep the native landing
    // simulation and also reject a late circle/beam on the pre-push tile.
    internal static bool SafeWithoutPush(EncounterPlanningSnapshot s,Vector2 stop,DateTime now,
        double impact,double horizon)
    {
        foreach (var h in s.Hazards)
        {
            if (h.Kind!=EncounterHazardKind.Impact) continue;
            double t=(h.Activation-now).TotalSeconds;
            if (t<impact || t>horizon) continue;
            if (!(h.Shape.Distance(new WPos(stop.X,stop.Y))>=EncounterHintPlanner.HintMargin)) return false;
        }
        return true;
    }

    private readonly struct Trial
    {
        internal readonly EncounterRouteRequest Request;
        internal readonly Vector2 Start,Center,Direction,Side;
        internal readonly float Width;
        internal readonly double Impact,Delay,Horizon;
        private readonly Vector2 _axis;
        private readonly INavigationGrid? _grid;
        private readonly float _speed,_initial;
        private readonly bool _checkStationary;

        internal Trial(EncounterPlanningSnapshot s,NavigationObservation o,ulong player,float speed,
            INavigationGrid? grid,double delay,ArenaBoundsSquare square,bool checkStationary)
        {
            _checkStationary=checkStationary;
            var k=s.Knockbacks[0];
            var dir=k.Source.Direction.ToDirection();
            var axis=square.Rotation.ToDirection();
            _axis=new(axis.X,axis.Z);
            Start=o.Position;
            Center=new(s.ArenaCenter.X,s.ArenaCenter.Z);
            Direction=new Vector2(dir.X,dir.Z)*k.Source.Distance;
            Side=new(dir.Z,-dir.X);
            Width=square.HalfWidth-1;
            _grid=grid;
            _speed=speed;
            _initial=o.Velocity.Length();
            Impact=(k.Source.Activation-o.At).TotalSeconds;
            Delay=_initial<.15f ? delay : 0;
            Horizon=Impact+k.Timing.ApplicationDelay+k.Timing.Duration+.2;
            foreach(var h in s.Hazards)
            {
                double at=(h.Activation-o.At).TotalSeconds;
                if (at>Horizon && at<=Impact+6) Horizon=at+.1;
            }
            Request=new EncounterRouteRequest(s,o.At,player,Start,Start,0,speed,default)
                { Observation=o,Grid=grid };
        }

        internal float Edge(Vector2 point)
        {
            var d=point-Center;
            return Width-MathF.Max(MathF.Abs(Vector2.Dot(d,_axis)),MathF.Abs(d.X*_axis.Y-d.Y*_axis.X));
        }

        private bool Clear(Vector2 a,Vector2 b) => _grid==null ||
            _grid.CanTraverse(new(a.X,0,a.Y),new(b.X,0,b.Y));

        // Recheck the entire unconsumed timed suffix, including any remaining
        // waits. A received/native segment cannot prove that walking got us there.
        internal bool Existing(EncounterRoute? route,int index,NavigationCommand? command,ref int evaluated)
        {
            if (route is not { Kind:EncounterRouteKind.Ready,Complete:true,PredictedHits:0,Timed:true } ||
                route.EncounterId!=Request.Snapshot.EncounterId || index<0 || index+1>=route.Points.Length ||
                command is not { Correction:null, Kind:NavigationCommandKind.Move or NavigationCommandKind.Wait } first ||
                route.Points.Length-index>22) return false;
            Span<EncounterRoutePoint> p=stackalloc EncounterRoutePoint[24];
            p[0]=new(Start,0);
            int n=1;
            Vector2 from=Start;
            double t=0;
            var velocity=Request.Velocity;
            double offset=(Request.Now-route.OriginUtc).TotalSeconds;
            if (offset<-.01) return false;
            for(int i=index+1;i<route.Points.Length;i++)
            {
                var point=route.Points[i];
                if (point.GameDriven || point.Seconds-offset>=Impact) break;
                if (point.Seconds-offset<=t) continue;
                var v=point.Position-from;
                if (!float.IsFinite(v.LengthSquared()) || Edge(point.Position)<.08f || !Clear(from,point.Position)) return false;
                bool wait=v.LengthSquared()<.0025f;
                if (n==1 && (wait != (first.Kind==NavigationCommandKind.Wait) ||
                    !wait && Vector2.DistanceSquared(first.Target,point.Position)>.05f)) return false;
                if (!wait)
                {
                    double dt=Request.Motion.TravelSeconds(v.Length(),velocity.Length(),_speed);
                    if (velocity.LengthSquared()<.02f) dt+=.1;
                    if (t+dt>point.Seconds-offset+.02) return false;
                }
                t=point.Seconds-offset;
                velocity=wait?Vector2.Zero:Vector2.Normalize(v)*_speed;
                p[n++]=new(point.Position,t);
                from=point.Position;
            }
            if (n<2 || Edge(from+Direction)<.08f || !Clear(from,from+Direction)) return false;
            if (_checkStationary && !SafeWithoutPush(Request.Snapshot,from,Request.Now,Impact,Horizon)) return false;
            p[n++]=new(from,Horizon);
            evaluated++;
            return EncounterCandidateValidator.Evaluate(Request,p[..n],Horizon) is
                { GeometryValid:true, Complete:true, Violations:0, TimingUnresolved:false, StaleChase:false, Exposure:<=0 };
        }

        // Rebuild the trajectory from the observed player, including any startup
        // and acceleration. The validator applies the knockback exactly once.
        internal bool Safe(Leg leg,ref int evaluated,out float margin,bool preview=false)
        {
            var end=leg.Stop;
            var landing=end+Direction;
            margin=MathF.Min(Edge(end),Edge(landing));
            if (!float.IsFinite(margin) || margin<.08f || leg.Bend && Edge(leg.Via)<0) return false;
            var s=Request.Snapshot;
            var shape=s.Knockbacks[0].Source.Shape;
            if (shape!=null && !shape.Check(new WPos(end.X,end.Y),s.Knockbacks[0].Source.Origin,
                s.Knockbacks[0].Source.Direction)) return false;
            Span<EncounterRoutePoint> points=stackalloc EncounterRoutePoint[5];
            points[0]=new(Start,0);
            int n=1;
            double time=0;
            Vector2 from=Start,velocity=Request.Velocity;
            for (int i=leg.Bend?0:1;i<2;i++)
            {
                Vector2 to=i==0?leg.Via:end, move=to-from;
                float length=move.Length();
                if (length<=.001f) continue;
                if (n==1 && Delay>0) { time=Delay; points[n++]=new(Start,time); velocity=default; }
                double duration=Request.Motion.TravelSeconds(length,velocity.Length(),_speed);
                double arrival=time+duration;
                if (!double.IsFinite(arrival) || arrival>Impact-.05 || !Clear(from,to)) return false;
                var command=move*(_speed/length);
                // A one-shot constrains its impact window only. Use the local
                // speed bound to pad the sampled position by 35 ms of travel.
                foreach (var zone in s.Hazards)
                {
                    if (zone.Kind!=EncounterHazardKind.Impact) continue;
                    double at=(zone.Activation-Request.Now).TotalSeconds;
                    if (at<time || at>arrival) continue;
                    var v=velocity;
                    Vector2 p=from+Request.Motion.Advance(ref v,command,at-time);
                    float clearance=zone.Shape.Distance(new WPos(p.X,p.Y))-.6f-.035f*_speed;
                    if (clearance<0) return false;
                    margin=Math.Min(margin,clearance);
                }
                Request.Motion.Advance(ref velocity,command,duration);
                time=arrival;
                points[n++]=new(to,time){CommandVelocity=command};
                from=to;
            }
            // Also check just before the impact if a new wave coincides
            // with the change from walking to waiting.
            if (_checkStationary && !SafeWithoutPush(s,end,Request.Now,Impact,Horizon)) return false;
            if (!Clear(end,landing)) return false;
            foreach (var h in s.Hazards)
            {
                if (h.Kind!=EncounterHazardKind.Impact) continue;
                double at=(h.Activation-Request.Now).TotalSeconds;
                if (at<time || at>Horizon) continue;
                // 44266 snapshots before the forced travel begins. A late
                // meteor may still hit the departure point during that delay.
                // Check the landing too, including any later beam. Leave the
                // moving part to the actual displacement simulator.
                var push=s.Knockbacks[0].Timing;
                bool landed=at>=Impact+push.ApplicationDelay+push.Duration;
                if (!landed && at>Impact+push.ApplicationDelay) continue;
                Vector2 atImpact=landed ? landing : end;
                float clearance=h.Shape.Distance(new WPos(atImpact.X,atImpact.Y))-.6f;
                if (clearance<0) return false;
                margin=Math.Min(margin,clearance);
            }
            if (preview)
            {
                // Score the weaker of spatial clearance and time left to
                // reach the lane. A slightly wider lane is not worth arriving
                // with only one frame to spare. Preserve a tight sole exit.
                margin=Math.Min(margin,(float)(Impact-time-.05)*_speed);
                return true;
            }
            points[n++]=new(end,Horizon){CommandVelocity=Vector2.Zero};
            ++evaluated;
            var result=EncounterCandidateValidator.Evaluate(Request,points[..n],Horizon);
            return result is {GeometryValid:true,Complete:true,Violations:0,TimingUnresolved:false,StaleChase:false} &&
                result.Exposure<=0;
        }
    }

    private static Leg Continued(Leg leg,Vector2 p) =>
        leg.Bend && Vector2.DistanceSquared(leg.Via,p)<=.12f ? new(leg.Stop,leg.Stop) : leg;

    internal NavigationCommand? Select(BossCastWindows.Frame f,NavigationObservation o,ulong player,
        float speed,INavigationGrid? grid,NavigationCommand? planned,EncounterRoute? route,int index,
        double delay=.10,bool checkStationary=false)
    {
        Checked=0;
        Landing=null;
        var s=f.Snapshot;
        if (f.Action!=44266 || f.Resolved || !BossCastWindows.Matches(4,90,s) ||
            !BossCastWindows.CanMove(f,o,speed) || s.Arena is not ArenaBoundsSquare square ||
            s.Knockbacks.Length!=1 || player==0 || !double.IsFinite(delay) || delay<0)
            return Skip("inactive");
        var k=s.Knockbacks[0];
        if (k.Source.ActionID!=44266 || k.Source.Kind!=K.Kind.DirForward || k.PathDependentImmunityStatus!=0 ||
            Math.Abs((f.End-k.Source.Activation).TotalSeconds)>1 ||
            k.StopAtWall || k.StopAfterWall || !k.Timing.Available || k.Source.Distance is not (>0 and <50) ||
            k.Timing.ApplicationDelay+k.Timing.Duration>4 ||
            (k.Source.Activation-o.At).TotalSeconds is <=.02 or >6) return Skip("no-live-push");

        if (_generation!=f.Generation || _encounter!=s.EncounterId ||
            Math.Abs((_push-k.Source.Activation).TotalSeconds)>.3)
        {
            Reset();
            _generation=f.Generation; _encounter=s.EncounterId;
        }
        _push=k.Source.Activation;
        var trial=new Trial(s,o,player,speed,grid,delay,square,checkStationary);
        int checkedCount=0;
        if (!float.IsFinite(trial.Direction.LengthSquared())) return Skip("direction");

        // Let a feasible native command keep running. Waiting at a point must
        // remain safe through the impact, movement, landing and follow-up.
        bool standable=trial.Safe(new(o.Position,o.Position),ref checkedCount,out _);
        bool moving=planned is {Kind:NavigationCommandKind.Move};
        if (!moving && standable && planned?.Correction==null ||
            moving && planned is {Correction:null} move &&
            trial.Safe(new(move.Target,move.Target),ref checkedCount,out _))
        {
            Checked=checkedCount;
            return Skip("normal-safe");
        }
        if (trial.Existing(route,index,planned,ref checkedCount))
        {
            Checked=checkedCount;
            return Skip("normal-timed");
        }
        if (standable) return Accept(new(o.Position,o.Position),trial,checkedCount,"hold-safe");
        if (_old is { } last)
        {
            var kept=Continued(last,o.Position);
            if (trial.Safe(kept,ref checkedCount,out _)) return Accept(kept,trial,checkedCount,"continue");
        }
        // Centre of the intersection of the square with its translation
        // by the inverse push. Neither the player nor the boss is a fixed anchor.
        var mid=trial.Center-trial.Direction*.5f;
        var back=Vector2.Normalize(trial.Direction);
        float depth=MathF.Max(0,trial.Width-.5f*trial.Direction.Length());
        float side=Vector2.Dot(o.Position-mid,trial.Side);
        float increment=trial.Width/8;
        // Rank the whole strip before invoking the simulator. Unused
        // capacity from the direct stage is available to bent approaches.
        Span<Leg> shortlist=stackalloc Leg[TotalLimit];
        Span<float> scores=stackalloc float[TotalLimit];
        Leg? selected=null;
        for(int step=0;step<2 && selected==null;step++)
        {
            int used=0;
            int limit=step==0 ? DirectLimit : TotalLimit;
            for(int i=0;i<60;i++)
            {
                int j=i/3;
                float v=j==0?side:j==1?0:side+((j%2==0?1:-1)*(j/2))*increment;
                float u=(i%3==0?0:i%3==1?1:-1)*(depth*.69f);
                var end=mid+trial.Side*v+back*u;
                var via=step==0?end:Vector2.Lerp(o.Position,end,.46f)+trial.Side*((j%2==0?1:-1)*increment*1.2f);
                var leg=new Leg(via,end,step!=0);
                if (!trial.Safe(leg,ref checkedCount,out float margin,preview:true)) continue;
                // The centre ray and player ray can coincide. Do not spend
                // two full simulations on the same geometry and timeline.
                if (shortlist[..used].Contains(leg)) continue;
                float score=margin-.035f*(Vector2.Distance(o.Position,via)+Vector2.Distance(via,end));
                int slot=used;
                while(slot>0 && scores[slot-1]<score) --slot;
                if (slot>=shortlist.Length) continue;
                for(int a=Math.Min(used,shortlist.Length-1);a>slot;--a)
                {
                    shortlist[a]=shortlist[a-1];
                    scores[a]=scores[a-1];
                }
                shortlist[slot]=leg;
                scores[slot]=score;
                used=Math.Min(used+1,shortlist.Length);
            }
            for(int i=0;i<used && checkedCount<limit;++i)
                if (trial.Safe(shortlist[i],ref checkedCount,out _))
                {
                    selected=shortlist[i];
                    break;
                }
        }
        Checked=checkedCount;
        if (selected is { } safe) return Accept(safe,trial,checkedCount,safe.Bend?"bend":"direct");
        return Skip("no-safe-path");
    }

    private NavigationCommand Accept(Leg leg,in Trial trial,int count,string reason)
    {
        _old=leg;
        Reason=reason;
        Checked=count;
        Landing=leg.Stop+trial.Direction;
        return new(Vector2.DistanceSquared(trial.Start,leg.Via)<.001f ?
            NavigationCommandKind.Wait : NavigationCommandKind.Move,leg.Via);
    }

    private NavigationCommand? Skip(string reason)
    {
        _old=null; Reason=reason;
        return null;
    }
}
