#nullable enable
using System;
using System.Numerics;
using BossMod;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Coord;

// EO40 only. Never change the encounter's ground circles, casting or action
// policy. Issue an ordinary, revalidated walking command for a short window.
internal sealed class Eo40TwisterRoute
{
    internal string Reason { get; private set; }="idle";
    internal int Checked { get; private set; }
    internal Vector2? Nearest { get; private set; }
    private int _generation;
    private ulong _boss,_target;
    private Vector2 _heading,_last,_origin;
    private DateTime _at;
    private float _peak;
    private bool _started;
    internal void Reset()
    {
        _generation=0;
        _heading=default;
        _at=default;
        _peak=0;
        _started=false;
        Nearest=null;
    }

    private NavigationCommand? Pass(string reason)
    {
        Reason=reason;
        return null;
    }

    internal NavigationCommand? Select(BossCastWindows.Frame f,NavigationObservation o,ulong player,
        float speed,INavigationGrid? grid,NavigationCommand? planned,double latency=.10)
    {
        Checked=0;
        Nearest=null;
        var s=f.Snapshot;
        double remaining=(f.End-o.At).TotalSeconds;
        if (!BossCastWindows.Matches(3,40,s) || !BossCastWindows.CanMove(f,o,speed) ||
            f.Action is not (31468 or 31471) || s.Arena is not ArenaBoundsCircle arena ||
            player==0 || s.Knockbacks.Length!=0 || s.MovingObstacles.Length!=0 ||
            s.ChasingHazards.Length!=0 || s.Chasers.Length!=0 || s.Residence!=null ||
            remaining is < -1.20 or > 6 || !double.IsFinite(latency) || latency is <0 or >.28)
        {
            Reset();
            return Pass("inactive");
        }
        var p=o.Position;
        if (_generation!=f.Generation || _boss!=s.EncounterId || _target!=f.Target)
        {
            Reset();
            _generation=f.Generation;
            _boss=s.EncounterId;
            _target=f.Target;
        }
        float dt=(float)(o.At-_at).TotalSeconds;
        float measured=dt is >.004f and <.24f ? Vector2.Distance(p,_last)/dt : 0;
        _last=p; _at=o.At;
        if (measured>35 || !float.IsFinite(measured)) { Reset(); return Pass("discontinuity"); }
        float fast=Math.Max(speed,Math.Max(measured,o.Velocity.Length()));
        if (!float.IsFinite(fast) || fast is <1 or >30) return Pass("pace");
        _peak=Math.Max(fast,_peak*.96f);
        float initial=Math.Min(o.Velocity.Length(),speed);
        double startup=initial<.25f ? latency : 0;
        double lead=Math.Min(1.15,startup+o.Motion.TravelSeconds(2.6f,initial,speed)+Math.Clamp(dt,.02f,.10f));
        if (!_started && remaining>lead) return Pass("early");
        if (!_started && remaining<-.18) return Pass("late");
        if (f.Action==31471 && remaining>0 && !Array.Exists(s.Hazards,h=>h.Shape is SDRect))
            return Pass("missing-dive");

        float nearest=float.MaxValue;
        foreach (var twister in f.Twisters)
        {
            float distance=Vector2.DistanceSquared(p,twister);
            if (distance<nearest) { nearest=distance; Nearest=twister; }
        }
        foreach(var h in s.Hazards)
            if (h.Shape is SDCircle { Radius:1.5f } circle && h.Activation<=o.At)
            {
                Vector2 center=new(circle.Center.X,circle.Center.Z);
                float distance=Vector2.DistanceSquared(p,center);
                if (distance<nearest) { nearest=distance; Nearest=center; }
            }
        if (remaining<-.8 && nearest>2.75f*2.75f &&
            (Nearest.HasValue || remaining< -1.04)) return Pass("cleared");

        // Validate an uninterrupted corridor plus latency and stopping space.
        // Recompute after the first actual step, e.g. when a standing estimate
        // of 6 m/s changes to the player's real running speed.
        float overrun=Math.Max(.45f,_peak*(float)Math.Clamp(latency+.03,.09,.26));
        float travel=Math.Max(3.15f,_peak*(float)Math.Max(.24,remaining+.78));
        var check=new Corridor(f,o,arena,player,grid,speed,overrun,remaining,startup);
        if (planned is {Kind:NavigationCommandKind.Move,Correction:null} regular)
        {
            var delta=regular.Target-p;
            if (delta.Length()>=travel && Forward(delta,p) &&
                check.Allows(Vector2.Normalize(delta),delta.Length(),out _) &&
                check.Valid(regular.Target))
            {
                SetHeading(p,Vector2.Normalize(delta));
                return Pass("normal-moving");
            }
        }
        if (_heading!=default && Forward(_heading,p) &&
            check.Allows(_heading,travel,out _) && check.Valid(p+travel*_heading))
            return Drive(p,_heading,travel,"continue");

        // No hard-coded arena heading. Try straight continuations first, then
        // a shorter, fully checked leg to round a tight corner next frame.
        for (int pass=0;pass<2;pass++)
        {
            float length=pass==0 ? travel : Math.Max(3.15f,travel*.58f);
            if (pass==1 && length>=travel-.01f) break;
            Vector2 best=default;
            float score=float.NegativeInfinity;
            for(int i=0;i<32;i++)
            {
                float angle=MathF.Tau*i/32;
                Vector2 dir=new(MathF.Cos(angle),MathF.Sin(angle));
                if (!Forward(dir,p)) continue;
                Checked++;
                if (!check.Allows(dir,length,out float clearance)) continue;
                float rank=clearance+2*Vector2.Dot(_heading,dir);
                if (rank<=score) continue;
                score=rank;
                best=dir;
            }
            if (best!=default && check.Valid(p+best*length))
                return Drive(p,best,length,pass==0?"start":"turn");
        }
        return Pass("no-safe-corridor");
    }

    private bool Forward(Vector2 dir,Vector2 start) => !_started ||
        (Vector2.Dot(_heading,dir)>=0 && Vector2.Dot(start-_origin,dir)>=-.01f);
    private void SetHeading(Vector2 p,Vector2 dir)
    {
        if (!_started) _origin=p;
        _started=true;
        _heading=dir;
    }
    private NavigationCommand Drive(Vector2 p,Vector2 dir,float length,string reason)
    {
        SetHeading(p,dir);
        Reason=reason;
        return new(NavigationCommandKind.Move,p+dir*length);
    }

    private readonly struct Corridor(BossCastWindows.Frame frame,NavigationObservation obs,
        ArenaBoundsCircle arena,ulong player,INavigationGrid? grid,float speed,float overrun,
        double remaining,double startup)
    {
        // Positive distance means that the entire segment is outside. If the
        // player is inside a newly materialised vortex, allow only a monotone exit.
        private static float Margin(Vector2 from,Vector2 dir,float length,Vector2 center,float radius,bool canLeave)
        {
            Vector2 rel=from-center;
            float along=Vector2.Dot(rel,dir);
            if (canLeave && along>=0 && rel.LengthSquared()<=radius*radius &&
                (rel+dir*length).LengthSquared()>radius*radius) return 0;
            return (rel+dir*Math.Clamp(-along,0,length)).Length()-radius;
        }

        internal bool Allows(Vector2 dir,float travel,out float score)
        {
            var s=frame.Snapshot;
            var p=obs.Position;
            float length=travel+overrun;
            var stop=p+dir*length;
            var center=new Vector2(s.ArenaCenter.X,s.ArenaCenter.Z);
            score=arena.Radius-Vector2.Distance(stop,center);
            if (!float.IsFinite(score) || score<.65f ||
                grid!=null && !grid.CanTraverse(new(p.X,0,p.Y),new(stop.X,0,stop.Y))) return false;
            foreach(var ally in frame.Allies)
                if (!(Margin(p,dir,length,ally,2.45f,false)>=0)) return false;
            foreach(var twister in frame.Twisters)
                if (!(Margin(p,dir,length,twister,2.20f,true)>=0)) return false;
            foreach (var h in s.Hazards)
            {
                if (h.ExpiresAt<=obs.At) continue;
                if (h.Shape is SDCircle circle)
                {
                    bool vortex=Math.Abs(circle.Radius-1.5f)<.01f;
                    var c=new Vector2(circle.Center.X,circle.Center.Z);
                    float margin=Margin(p,dir,length,c,circle.Radius+.60f,vortex);
                    if (!(margin>=0)) return false;
                    score+=Math.Min(2,margin)*.15f;
                    continue;
                }
                // Current shape and direction, including the real dive rectangle.
                // A signed distance bounds clearance between adjacent samples.
                int samples=(int)MathF.Ceiling(length/.24f);
                if (samples>180) return false;
                for(int j=0;j<=samples;j++)
                {
                    var q=p+dir*(length*j/samples);
                    if (!(h.Shape.Distance(new WPos(q.X,q.Y))>=.73f)) return false;
                }
            }
            return true;
        }

        internal bool Valid(Vector2 end)
        {
            var start=obs.Position;
            var delta=end-start;
            var req=new EncounterRouteRequest(frame.Snapshot,obs.At,player,start,end,0,speed,default)
                {Grid=grid,Observation=obs};
            double travel=obs.Motion.TravelSeconds(delta.Length(),startup>0?0:obs.Velocity.Length(),speed);
            double arrive=startup+travel;
            if (!double.IsFinite(arrive) || arrive>5) return false;
            double horizon=Math.Max(arrive+.1,remaining+.85);
            Span<EncounterRoutePoint> path=stackalloc EncounterRoutePoint[4];
            int n=1;
            path[0]=new(start,0);
            if (startup>0) path[n++]=new(start,startup);
            path[n++]=new(end,arrive){CommandVelocity=Vector2.Normalize(delta)*speed};
            path[n++]=new(end,horizon){CommandVelocity=Vector2.Zero};
            var check=EncounterCandidateValidator.Evaluate(req,path[..n],horizon);
            if (check is not {GeometryValid:true,Complete:true,Violations:0,TimingUnresolved:false,StaleChase:false}) return false;
            if (check.Exposure<=0) return true;
            // A real vortex can appear while we are just inside the planner's
            // margin. Do not brake there. Only an immediate, monotone exit from
            // that very circle may account for any existing exposure.
            if (!check.StartsExposed || startup>0 || remaining>0) return false;
            bool exiting=false;
            foreach(var hazard in frame.Snapshot.Hazards)
            {
                if (hazard.Kind!=EncounterHazardKind.Persistent || hazard.Activation>obs.At ||
                    hazard.ExpiresAt<=obs.At || hazard.Shape.Distance(new WPos(start.X,start.Y))>=.6f) continue;
                if (hazard.Shape is not SDCircle { Radius:1.5f } circle) return false;
                var outward=start-new Vector2(circle.Center.X,circle.Center.Z);
                if (Vector2.Dot(outward,delta)<=0 || Vector2.Dot(outward,obs.Velocity)<=0) return false;
                exiting=true;
            }
            return exiting;
        }
    }
}
