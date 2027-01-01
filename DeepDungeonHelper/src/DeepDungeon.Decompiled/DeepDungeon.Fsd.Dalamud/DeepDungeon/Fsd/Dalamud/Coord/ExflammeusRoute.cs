#nullable enable
using System;
using System.Numerics;
using BossMod;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Coord;

// EO99 Exflammeus (31344). Look for one straight leg that is already safe
// against earlier waves, so a delayed start cannot cut through a prior blast.
internal sealed class ExflammeusRoute
{
    internal const string Module="BossMod.Endwalker.DeepDungeon.EurekaOrthos.DD99Excalibur.DD99Excalibur";
    private const float Clearance=.65f;
    private DateTime _at,_lastProbe;
    private Vector2 _stop;
    private ulong _boss;
    private bool _active;
    internal double Slack { get; private set; }
    internal DateTime At => _at;
    internal string Reason { get; private set; }="idle";

    internal static bool Matches(EncounterPlanningSnapshot? s) => s is
        { Territory:1108, BossOID:15612, BossDead:false, EncounterId:not 0, Hints.ModuleName:Module };

    internal void Reset()
    {
        _at=_lastProbe=default;
        _active=false;
        _boss=0;
        Reason="idle";
    }

    private static float DistanceToLeg(Vector2 center,Vector2 a,Vector2 b)
    {
        var d=b-a;
        float f=d.LengthSquared()<.0001f ? 0 : Math.Clamp(Vector2.Dot(center-a,d)/d.LengthSquared(),0,1);
        return Vector2.Distance(center,a+f*d);
    }

    private static bool Clear(EncounterPlanningSnapshot s,INavigationGrid? grid,Vector2 a,Vector2 b)
    {
        if (!float.IsFinite(b.LengthSquared()) || Vector2.Distance(b,new(s.ArenaCenter.X,s.ArenaCenter.Z))>s.Arena.Radius-.85f ||
            !OrthosArenaGuard.Allows(s,a,new(NavigationCommandKind.Move,b))) return false;
        if(grid!=null && (!grid.CanStand(new(b.X,0,b.Y)) || !grid.CanTraverse(new(a.X,0,a.Y),new(b.X,0,b.Y))))return false;
        return true;
    }

    private static bool ValidLeg(EncounterPlanningSnapshot s,Vector2 from,Vector2 to,DateTime at,
        out float score)
    {
        score=2;
        foreach (var h in s.Hazards)
        {
            var g=h.Geometry!;
            var center=new Vector2(g.OriginX,g.OriginZ);
            var remaining=(h.Activation-at).TotalSeconds;
            // Check the full segment while a prior wave is still visible.
            // Protect the next wave too; distant waves will be replanned on
            // the following cycle and only affect the ranking here.
            float margin=(remaining<-.15 ? DistanceToLeg(center,from,to) : Vector2.Distance(center,to))-g.OuterRadius;
            if (!float.IsFinite(margin)) return false;
            if (remaining>1.75) { if(margin<Clearance) score=Math.Min(score,.8f); continue; }
            if(margin<Clearance || Math.Abs(remaining)<=.15 && margin<.95f) return false;
            if(remaining>=-.15) score=Math.Min(score,margin);
        }
        return true;
    }

    internal NavigationCommand? Select(EncounterPlanningSnapshot s,NavigationObservation o,ulong player,
        float speed,float baseSpeed,INavigationGrid? grid,bool manual,NavigationCommand? planned)
    {
        if (!Matches(s) || s.Arena is not ArenaBoundsCircle || s.Hazards.Length is <3 or >18 ||
            s.Hazards.Length%3!=0 || s.Knockbacks.Length!=0 || s.Chasers.Length!=0 ||
            s.ChasingHazards.Length!=0 || s.MovingObstacles.Length!=0 || s.Residence!=null ||
            s.TemporaryObstacles.Length!=0 || s.StaticObstacles.Length!=0 ||
            !BossCastWindows.CanMove(s,o,speed))
        {
            Reset();
            return null;
        }
        if(manual) {Reset();return new(NavigationCommandKind.Wait,o.Position);}
        if (_boss!=s.EncounterId) {Reset();_boss=s.EncounterId;}
        var here=o.Position;
        if(_active && o.At>_at.AddMilliseconds(100)) _active=false;
        var impact=DateTime.MaxValue;
        Vector2 center=default;
        float depth=0;
        bool activeWave=false;
        foreach(var h in s.Hazards)
        {
            if (h.Kind!=EncounterHazardKind.Impact || h.Shape is not SDCircle ||
                h.Geometry is not { Kind:"Circle",OuterRadius:8f } g || h.Predicted ||
                (h.Activation-o.At).TotalSeconds is < -.2 or > 6)
            {
                Reset();
                return null;
            }
            if (_active && Math.Abs((h.Activation-_at).TotalSeconds)<.15) activeWave=true;
            float margin=h.Shape.Distance(new WPos(here.X,here.Y));
            if (margin<Clearance && h.Activation<impact)
            {
                impact=h.Activation;
                center=new(g.OriginX,g.OriginZ);
                depth=1.1f-margin;
            }
        }
        float pace=baseSpeed>0 && baseSpeed<speed ? baseSpeed : speed;
        var dt=(impact-o.At).TotalSeconds;
        if (_active && (!activeWave ||
            !ValidLeg(s,here,_stop,_at,out _) || !Clear(s,grid,here,_stop) ||
            impact<_at.AddMilliseconds(-150))) _active=false;
        if(_active)
        {
            float distance=Vector2.Distance(here,_stop);
            Slack=(_at-o.At).TotalSeconds-o.Motion.TravelSeconds(distance,0,pace);
            if(distance<.18f)
            {
                Reason="hold-clear";
                return new(NavigationCommandKind.Wait,here);
            }
            Reason="continue";
            return new(NavigationCommandKind.Move,_stop);
        }
        if(impact==DateTime.MaxValue || dt<.12 || dt>Math.Min(4.3,1.85+depth/pace))return null;
        // Preserve an ongoing escape if it already has a safe direct path.
        if (planned is {Kind:NavigationCommandKind.Move,Correction:null} good &&
            o.Velocity.LengthSquared()>1 && Vector2.Dot(o.Velocity,good.Target-here)>0 &&
            ValidLeg(s,here,good.Target,impact,out _) && Clear(s,grid,here,good.Target) &&
            o.Motion.TravelSeconds(Vector2.Distance(here,good.Target),0,pace)+.16<dt) return null;
        if ((o.At-_lastProbe).TotalMilliseconds<80 && _at==impact) return null;
        _lastProbe=o.At;
        _at=impact;
        float best=float.PositiveInfinity;
        double duration=0;
        foreach(float radius in Radii)
        for(int n=0;n<72;n++)
        {
            float angle=n*(MathF.Tau/72);
            var point=center+new Vector2(MathF.Cos(angle),MathF.Sin(angle))*radius;
            float d=Vector2.Distance(point,here);
            if (d>best+.8f || !ValidLeg(s,here,point,impact,out float margin))continue;
            double time=o.Motion.TravelSeconds(d,0,pace);
            float cost=d-.35f*margin;
            if (cost>=best || !(time+.12<dt) || !Clear(s,grid,here,point))continue;
            best=cost;
            duration=time;
            _stop=point;
        }
        if (!float.IsFinite(best)) {Reason="no-early-leg";return null;}
        // Validate the winning path against the live mechanic DLL. Never hold
        // a cast or disable output in order to force a replacement.
        var request=new EncounterRouteRequest(s,o.At,player,here,here,0,pace,default){Observation=o,Grid=grid};
        double horizon=dt+.1;
        Span<EncounterRoutePoint> route=stackalloc EncounterRoutePoint[3];
        route[0]=new(here,0);
        route[1]=new(_stop,duration);
        route[2]=new(_stop,horizon);
        if(EncounterCandidateValidator.Evaluate(request,route,horizon) is not
            {GeometryValid:true,Complete:true,Violations:0,StaleChase:false,TimingUnresolved:false,Exposure:<=0})
            {Reason="validator";return null;}
        _active=true;
        Slack=dt-duration;
        Reason="early";
        return new(NavigationCommandKind.Move,_stop);
    }

    private static ReadOnlySpan<float> Radii=>[9.1f,9.7f,10.5f,11.5f,13.5f,16f];
}