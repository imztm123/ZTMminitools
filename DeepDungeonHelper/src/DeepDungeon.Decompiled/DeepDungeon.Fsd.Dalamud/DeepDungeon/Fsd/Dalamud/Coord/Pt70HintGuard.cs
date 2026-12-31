#nullable enable
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Reflection;
using BossMod;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Coord;

// The module advances its visible donut only on the Holy Sphere's cast finish.
// A nominal deadline, an async completion or a queued knockback cannot advance it.
internal static class Pt70HintGuard
{
    internal const string Module = "BossMod.Endwalker.DeepDungeon.PilgrimsTraverse.DD70ForgivenZeal.DD70ForgivenZeal";
    internal const uint Groan=43431;
    // API 13 and 15 expose the same public element type, but keep the
    // collection internal. Do not mutate it or retain it beyond this frame.
    private static readonly FieldInfo? Forecasts=typeof(AIHints).GetField("ImpactForecasts",
        BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public);
    internal static List<AIHints.ForbiddenZone>? Future(AIHints hints) =>
        Forecasts?.GetValue(hints) as List<AIHints.ForbiddenZone>;
    private const float Hole=3, PushZone=2.5f;
    private const string Tag="PT70.Halo";
    internal static bool Matches(EncounterPlanningSnapshot? s) => s is
        { Territory:1287, BossOID:0x484C, EncounterId:not 0, BossDead:false, Hints.ModuleName:Module };

    // SDDonut stores its centre privately. In this ten-yalm arena the inner
    // signed-distance branch applies at these three probes even for rim spawns.
    // Solve the squared ranges, then check both radii on the actual shape.
    internal static bool Read(ShapeDistance shape,WPos c,out Vector2 v)
    {
        v=default;
        if (shape is not SDDonut) return false;
        float d=Hole-shape.Distance(c);
        float x=Hole-shape.Distance(new(c.X+1,c.Z));
        float z=Hole-shape.Distance(new(c.X,c.Z+1));
        if (d is <0 or >10.15f || !float.IsFinite(d+x+z)) return false;
        v=new(c.X+(1+d*d-x*x)*.5f,c.Z+(1+d*d-z*z)*.5f);
        return Math.Abs(shape.Distance(new(v.X,v.Y))-Hole)<.002f &&
            Math.Abs(shape.Distance(new(v.X+20,v.Y)))<.002f;
    }

    private static EncounterHazard Mark(EncounterHazard h,Vector2 v) =>
        h with { Geometry=new(Tag,v.X,v.Y,InnerRadius:Hole,OuterRadius:20) };

    internal static EncounterPlanningSnapshot Apply(uint dungeon,int floor,EncounterPlanningSnapshot s,AIHints hints)
    {
        if (dungeon!=4 || floor!=70 || !Matches(s)) return s;
        int first=Array.FindIndex(s.Hazards,static h=>!h.Predicted && h.Shape is SDDonut);
        bool centre=Array.Exists(s.Hazards,static h=>!h.Predicted && h.Shape is SDInvertedCircle);
        if (first<0 && (centre || !Array.Exists(s.Knockbacks,static k=>k.Source.ActionID==Groan))) return s;

        // Preserve displacement receipts, party mechanics and unrelated knockbacks.
        var pushes=Array.Exists(s.Knockbacks,static k=>k.Source.ActionID==Groan)
            ? Array.FindAll(s.Knockbacks,static k=>k.Source.ActionID!=Groan) : s.Knockbacks;
        if (first<0) return s with {Knockbacks=pushes};
        var h0=s.Hazards[first];
        if (!Read(h0.Shape,s.ArenaCenter,out var from)) return s with { Knockbacks=pushes };
        var future=Future(hints);
        var zones=new List<EncounterHazard>(s.Hazards.Length+(future?.Count??0));
        foreach(var h in s.Hazards)
        {
            if (h.Predicted && h.Shape is SDDonut && Read(h.Shape,s.ArenaCenter,out var v))
                zones.Add(Mark(h,v));
            else if (!h.Predicted && h.Shape is SDDonut && h.Shape==h0.Shape)
                zones.Add(Mark(h,from));
            else zones.Add(h);
        }
        if (future!=null) foreach(var f in future)
        {
            if (!f.SingleImpact || f.activation==default || f.activation==DateTime.MaxValue ||
                !Read(f.shapeDistance,s.ArenaCenter,out var v)) continue;
            bool exists=false;
            foreach(var old in zones)
            {
                if (old.Shape==f.shapeDistance || f.Source!=0 && old.SourceId==f.Source && old.Shape is SDDonut ||
                    old.Activation==f.activation && old.Geometry is { Kind:Tag } g &&
                    Vector2.DistanceSquared(v,new(g.OriginX,g.OriginZ))<.001f) { exists=true; break; }
            }
            if (!exists) zones.Add(Mark(new(f.shapeDistance,f.activation,EncounterHazardKind.Impact,f.Source,true),v));
        }
        return s with { Hazards=zones.ToArray(), Knockbacks=pushes };
    }

    internal readonly record struct Step(NavigationCommand Command,Vector2 Center,int Remaining,DateTime At,
        string Phase,float Clearance,double Slack);

    // An incomplete or failed background plan cannot safely fall back to the
    // attack goal. Hold a safe point or steer directly to a verified inner point.
    // Other simultaneous mechanics keep the regular time-aware planner.
    internal static Step? Select(EncounterPlanningSnapshot? s,NavigationObservation o,
        float speed,INavigationGrid? grid,bool manual)
    {
        if (!Matches(s) || s==null || s.UsesDutyTerrain || s.Chasers.Length>0 || s.ChasingHazards.Length>0 ||
            s.MovingObstacles.Length>0 || s.Residence!=null ||
            s.Hints?.RequireMovement(o.At)==true || s.Hints?.ForcedMovement!=null ||
            s.Hints?.StackGoals.Length>0) return null;
        EncounterHazard? current=null, circle=null, next=null;
        int remaining=0;
        foreach (var h in s.Hazards)
        {
            if (h.Shape is SDInvertedCircle && !h.Predicted) { circle=h; continue; }
            if (h.Geometry is not {Kind:Tag}) return null;
            remaining++;
            if (!h.Predicted)
            {
                if (current.HasValue) return null;
                current=h;
            }
            else if (next==null || next.Value.Activation>h.Activation) next=h;
        }
        foreach(var kb in s.Knockbacks)
            if (kb.Source.ActionID!=Groan) return null;
        bool halo=current!=null;
        Vector2 arena=new(s.ArenaCenter.X,s.ArenaCenter.Z), center;
        if (halo && current!.Value.Geometry is { } g) center=new(g.OriginX,g.OriginZ);
        else if (circle.HasValue && remaining==0)
        {
            center=arena;
            if(s.Knockbacks.Length>0)
            {
                var src=s.Knockbacks[0].Source.Origin;
                center=new(src.X,src.Z);
            }
            if (Math.Abs(circle.Value.Shape.Distance(new(center.X,center.Y))-PushZone)>.1f) return null;
        }
        else return null;
        var hazard=(current??circle)!.Value;
        var here=o.Position;
        var at=hazard.Activation;
        float clearance=hazard.Shape.Distance(new(here.X,here.Y));
        var wait=new NavigationCommand(NavigationCommandKind.Wait,here);
        if(manual || o.MovementLocked || o.ForcedMovement || o.PendingDisplacement || o.Displacement.HasValue ||
            s.Displacement.HasValue || s.Hints?.PendingKnockback==true || s.Hints?.HoldMovement(o.At)==true ||
            (o.At-s.CapturedAt).TotalSeconds is < -0.02 or > .35 || !(speed>0 && speed<50) ||
            !float.IsFinite(here.LengthSquared()+o.Velocity.LengthSquared()))
            return new(wait,center,remaining,at,"yield",clearance,0);

        // Never move to the next sphere based on time. It may only influence
        // which part of the CURRENT hole to aim for during a long crossing.
        var offset=center-arena;
        float rim=s.Arena.Radius-.95f;
        var aim=offset.Length()>rim ? arena+Vector2.Normalize(offset)*rim : center;
        bool reachNext=true;
        if (halo && next?.Geometry is { } forecast)
        {
            var dest=new Vector2(forecast.OriginX,forecast.OriginZ);
            double span=(next.Value.Activation-at).TotalSeconds;
            double time=o.Motion.TravelSeconds(Math.Max(0,Vector2.Distance(here,dest)-1.8f),0,speed);
            reachNext=span<=0 || time+.23<=span;
            var dir=dest-center;
            if (!reachNext && dir.LengthSquared()>1)
            {
                var forward=center+Vector2.Normalize(dir)*1.25f;
                if(Vector2.Distance(forward,arena)<=rim) aim=forward;
            }
        }
        if (clearance>=.85f && (reachNext || (aim-here).LengthSquared()<.06f))
            return new(wait,center,remaining,at,halo?"hold-hole":"hold-center",clearance,0);
        if (!Clear(s,here,aim,grid,hazard.Shape))
        {
            var from=here-center;
            var near=from.LengthSquared()>.01f ? center+Vector2.Normalize(from)*(halo?1.8f:1.3f) : center;
            if(!Clear(s,here,near,grid,hazard.Shape))
                return new(wait,center,remaining,at,"blocked",clearance,0);
            aim=near;
        }
        float travel=Vector2.Distance(here,aim);
        double dt=o.Motion.TravelSeconds(travel,0,speed);
        double slack=(at-o.At).TotalSeconds-dt;
        if (travel<.12f || !double.IsFinite(dt))
            return new(wait,center,remaining,at,"hold",clearance,0);
        return new(new(NavigationCommandKind.Move,aim),center,remaining,at,halo?"enter-hole":"enter-center",clearance,slack);
    }

    private static bool Clear(EncounterPlanningSnapshot s, Vector2 a,Vector2 b,INavigationGrid? grid,ShapeDistance shape)
    {
        if (!float.IsFinite(b.LengthSquared()) || shape.Distance(new(b.X,b.Y))<.65f ||
            grid!=null && (!grid.CanStand(new(b.X,0,b.Y)) || !grid.CanTraverse(new(a.X,0,a.Y),new(b.X,0,b.Y)))) return false;
        int n=Math.Max(1,(int)MathF.Ceiling(Vector2.Distance(a,b)/.35f));
        for(int i=1;i<=n;i++)
        {
            Vector2 p=Vector2.Lerp(a,b,(float)i/n);
            var x=new WPos(p.X,p.Y);
            if(!s.Arena.Contains(x-s.ArenaCenter))return false;
            foreach(var wall in s.StaticObstacles) if(wall.Distance(x)<.35f)return false;
            foreach(var wall in s.TemporaryObstacles) if(wall.Distance(x)<.35f)return false;
        }
        return true;
    }

    // A new module snapshot can lead the recorded impact by a few frames.
    // Debounce that edge only while actually inside the last hole; never hold
    // a player outside it, and never use a timer as permission to switch early.
    internal struct Handoff
    {
        private ulong _id;
        private DateTime _at, _until;
        private bool _halo;
        private Vector2 _previous, _hold;

        internal NavigationCommand Resolve(ulong id, NavigationObservation o, Step next)
        {
            bool changing=_halo && (next.Remaining==0 ||
                Vector2.DistanceSquared(next.Center,_previous)>.1f);
            if (id!=_id) _until=default;
            else if (changing && _at>o.At.AddSeconds(-.08) && (next.At-o.At).TotalSeconds>.6)
            {
                _hold=_previous;
                _until=o.At.AddSeconds(Math.Min(.16,(_at-o.At).TotalSeconds+.08));
            }
            _id=id;
            _halo=next.Remaining>0;
            _previous=next.Center;
            _at=next.At;
            if (_until>o.At && Vector2.DistanceSquared(o.Position,_hold)<Hole*Hole)
                return new(NavigationCommandKind.Wait,o.Position);
            _until=default;
            return next.Command;
        }
    }

}
