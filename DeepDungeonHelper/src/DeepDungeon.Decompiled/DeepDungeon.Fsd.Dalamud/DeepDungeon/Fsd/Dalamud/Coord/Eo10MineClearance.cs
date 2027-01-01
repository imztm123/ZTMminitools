#nullable enable
using System;
using System.Numerics;
using BossMod;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Coord;

// Gancanagh, Mandrashock only. Do not resize the mines: improve a marginal
// stationary endpoint if a short leg is clear for the entire visible wave.
internal sealed class Eo10MineClearance
{
    internal const string Module="BossMod.Endwalker.DeepDungeon.EurekaOrthos.DD10Gancanagh.DD10Gancanagh";
    internal static bool Matches(EncounterPlanningSnapshot? s) => s is
        { Territory:1099, BossOID:15700, BossDead:false, EncounterId:not 0, Hints.ModuleName:Module };

    private ulong _encounter;
    private DateTime _wave, _next;
    private Vector2 _stop;
    private bool _active;
    internal float FromGap { get; private set; }
    internal float ToGap { get; private set; }
    internal DateTime Impact => _wave;
    internal void Reset() { _active=false; _encounter=0; _wave=_next=default; }

    private static float Gap(EncounterPlanningSnapshot s,Vector2 v)
    {
        float result=float.PositiveInfinity;
        foreach(var h in s.Hazards)result=Math.Min(result,h.Shape.Distance(new(v.X,v.Y)));
        return result;
    }

    private static bool PathClear(EncounterPlanningSnapshot s,Vector2 a,Vector2 b)
    {
        var move=b-a;
        float square=Math.Max(.00001f,move.LengthSquared());
        foreach(var h in s.Hazards)
        {
            var g=h.Geometry!;
            var mine=new Vector2(g.OriginX,g.OriginZ);
            var nearest=a+move*Math.Clamp(Vector2.Dot(mine-a,move)/square,0,1);
            if(h.Shape.Distance(new(nearest.X,nearest.Y))<.60f)return false;
        }
        return true;
    }

    private static bool Inside(ArenaBoundsSquare bounds,WPos arena,Vector2 p)
    {
        var axis=bounds.Rotation.ToDirection();
        float x=p.X-arena.X, z=p.Y-arena.Z;
        return Math.Max(Math.Abs(x*axis.X+z*axis.Z),Math.Abs(x*axis.Z-z*axis.X))<=bounds.HalfWidth-1;
    }

    internal NavigationCommand? Select(EncounterPlanningSnapshot s,NavigationObservation o,ulong player,
        float speed,float? baseSpeed,INavigationGrid? grid,bool manual,NavigationCommand? planned,
        EncounterRoute? route=null,int index=0)
    {
        if(!Matches(s) || manual || !BossStepProof.CanTry(s,o,player,speed) ||
            s.Arena is not ArenaBoundsSquare bounds || s.Hazards.Length is <1 or >9)
        { Reset(); return null; }
        var first=DateTime.MaxValue;
        var last=DateTime.MinValue;
        foreach(var h in s.Hazards)
        {
            if(h.Kind!=EncounterHazardKind.Impact || h.Predicted || h.Shape is not SDCircle c ||
                h.Geometry is not { Kind:"Circle",OuterRadius:10 } g || c.Radius!=10 ||
                !float.IsFinite(g.OriginX+g.OriginZ) ||
                Math.Abs(h.Shape.Distance(new(g.OriginX,g.OriginZ))+10)>.05f)
            { Reset(); return null; }
            if(h.Activation<first)first=h.Activation;
            if(h.Activation>last)last=h.Activation;
        }
        // Multiple columns still live: the native timed route owns the crossing.
        double left=(first-o.At).TotalSeconds;
        if((last-first).TotalSeconds>.18 || left is < -.16 or > 5.1)
        { Reset(); return null; }
        if(_encounter!=s.EncounterId || Math.Abs((_wave-first).TotalSeconds)>.18)
        {
            Reset();
            _encounter=s.EncounterId;
        }
        _wave=first;
        var here=o.Position;
        FromGap=Gap(s,here);
        if(_active)
        {
            ToGap=Gap(s,_stop);
            if(ToGap<2.25f || !PathClear(s,here,_stop) || !BossStepProof.Clear(s,grid,here,_stop))
            { Reset(); return null; }
            if(Vector2.DistanceSquared(here,_stop)<.10f*.10f)
                return new(NavigationCommandKind.Wait,here);
            return new(NavigationCommandKind.Move,_stop);
        }
        if(FromGap is <.60f or >=1.6f || left<.6 || o.At<_next ||
            planned is not { Kind:NavigationCommandKind.Wait or NavigationCommandKind.Complete, Correction:null })
            return null;
        if(route!=null)
        {
            // A timed wait can be a deliberate part of a later escape.
            for(int j=Math.Max(0,index+1);j<route.Points.Length;++j)
                if(route.Points[j].GameDriven || Vector2.DistanceSquared(route.Points[j].Position,here)>.16f)
                    return null;
        }
        _next=o.At.AddMilliseconds(100);
        float pace=BossStepProof.Pace(speed,baseSpeed);
        float best=float.NegativeInfinity;
        double travel=0;
        const double late=.65;
        for(int j=0;j<32;++j)
        {
            float a=j*(MathF.Tau/32);
            var direction=new Vector2(MathF.Cos(a),MathF.Sin(a));
            for(float length=1.5f;length<=4.5f;length+=.75f)
            {
                double dt=o.Motion.TravelSeconds(length,0,pace);
                if(dt+late+.15>left)break;
                Vector2 end=here+direction*length;
                if(!Inside(bounds,s.ArenaCenter,end))continue;
                float gap=Gap(s,end);
                float score=Math.Min(gap,3.5f)-.19f*length;
                if(gap<Math.Max(2.25f,FromGap+1.1f) || score<=best ||
                    !PathClear(s,here,end) || !BossStepProof.Clear(s,grid,here,end))continue;
                best=score; _stop=end; ToGap=gap; travel=dt;
            }
        }
        if(!float.IsFinite(best))return null;
        Span<EncounterRoutePoint> points=stackalloc EncounterRoutePoint[4];
        for(int pass=0;pass<2;++pass)
        {
            int n=0;
            double start=pass*late;
            points[n++]=new(here,0);
            if(start>0)points[n++]=new(here,start){CommandVelocity=Vector2.Zero};
            double dt=pass==0 ? o.Motion.TravelSeconds(Vector2.Distance(here,_stop),o.Velocity.Length(),pace) : travel;
            points[n++]=new(_stop,start+dt){CommandVelocity=Vector2.Normalize(_stop-here)*pace};
            points[n++]=new(_stop,(last-o.At).TotalSeconds+.10){CommandVelocity=Vector2.Zero};
            if(!BossStepProof.Verified(s,o,player,pace,grid,points[..n]))return null;
        }
        _active=true;
        return new(NavigationCommandKind.Move,_stop);
    }
}
