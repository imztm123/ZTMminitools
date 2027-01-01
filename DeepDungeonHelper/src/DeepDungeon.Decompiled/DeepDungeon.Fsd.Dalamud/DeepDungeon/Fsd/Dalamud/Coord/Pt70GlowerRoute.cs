#nullable enable
using System;
using System.Numerics;
using BossMod;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Coord;

// Forgiven Zeal: only the live, tagged Brutal Halo crossed by Zealous
// Glower. The module, not a countdown, decides which sphere is current.
internal sealed class Pt70GlowerRoute
{
    private const float Cushion=.605f;
    private const double Early=.30;
    private const double Startup=.65;
    private readonly record struct Lane(Vector2 Via,Vector2 End);
    private readonly record struct Option(Lane Leg,float Score);
    private Lane _lane;
    private ulong _encounter;
    private Vector2 _hole;
    private DateTime _deadline,_retry,_issued;
    private bool _active;
    internal DateTime Impact=>_deadline;
    internal Vector2 End=>_lane.End;
    internal double Delay { get; private set; }
    internal int Checks { get; private set; }
    internal float Margin { get; private set; }
    internal void Reset()
    {
        _encounter=0; _active=false;
        _deadline=_retry=_issued=default;
        Checks=0;
    }

    private static Vector2 Center(EncounterHazard h) => new(h.Geometry!.OriginX,h.Geometry.OriginZ);

    private bool Mixed(EncounterPlanningSnapshot s,DateTime now,Span<int> later,out int count,
        out EncounterHazard current)
    {
        count=0; current=default;
        if (!Pt70HintGuard.Matches(s) || s.Arena is not ArenaBoundsCustom ||
            s.Hazards.Length is <2 or >12) return false;
        int strips=0, live=0;
        for(int i=0;i<s.Hazards.Length;i++)
        {
            var h=s.Hazards[i];
            if(h.Kind!=EncounterHazardKind.Impact || (h.Activation-now).TotalSeconds is < -.35 or > 22)return false;
            if(h.Shape is SDRect && !h.Predicted)
            {
                if(++strips>4)return false;
                continue;
            }
            if(h.Shape is not SDDonut || h.Geometry is not {Kind:"PT70.Halo",InnerRadius:3,OuterRadius:20} g ||
                !float.IsFinite(g.OriginX+g.OriginZ) || Math.Abs(h.Shape.Distance(new(g.OriginX,g.OriginZ))-3)>.01f)
                return false;
            if(!h.Predicted)
            {
                if(++live>1)return false;
                current=h;
            }
            else
            {
                if(count>=later.Length)return false;
                int j=count++;
                while(j>0 && s.Hazards[later[j-1]].Activation>h.Activation)
                { later[j]=later[j-1]; --j; }
                later[j]=i;
            }
        }
        if(live!=1 || strips==0 || count>0 && s.Hazards[later[0]].Activation<=current.Activation)return false;
        var center=Center(current);
        bool overlaps=false;
        foreach(var h in s.Hazards)
        {
            if(h.Shape is not SDRect)continue;
            double difference=(h.Activation-current.Activation).TotalSeconds;
            if(difference>.8)return false;
            if(difference>=-1.35 && h.Shape.Distance(new(center.X,center.Y))<3.3f)overlaps=true;
        }
        // A strip can disappear just before the ring resolves. If this
        // sphere is still current, keep validating our stop against the
        // remaining strips. Do not arm a new route for unrelated attacks.
        return overlaps || _active && _encounter==s.EncounterId &&
            Vector2.DistanceSquared(center,_hole)<=.01f && Math.Abs((current.Activation-_deadline).TotalSeconds)<=.45;
    }

    // The swept interval for a strip includes an early snapshot and a
    // late start. At higher movement speeds a strip can be reached sooner.
    private static float StripGap(ShapeDistance rect,Vector2 a,Vector2 b)
    {
        float span=Vector2.Distance(a,b);
        float gap=Math.Min(rect.Distance(new(a.X,a.Y)),rect.Distance(new(b.X,b.Y)));
        if (gap<Cushion || span<.001f || gap-span*.5f>=1.25f)return gap-span*.5f;
        // The signed distance to an SDRect is the maximum of its four
        // half-plane distances. Restrict the convex minimum to a small
        // interval, then subtract its remaining half length for safety.
        for(int i=0;i<18 && span>.008f;i++)
        {
            Vector2 x=Vector2.Lerp(a,b,1f/3), y=Vector2.Lerp(a,b,2f/3);
            float left=rect.Distance(new(x.X,x.Y)),right=rect.Distance(new(y.X,y.Y));
            if(Math.Min(left,right)<Cushion)return Math.Min(left,right);
            if(left<=right)b=y;else a=x;
            span*=2f/3;
        }
        return rect.Distance(new((a.X+b.X)*.5f,(a.Y+b.Y)*.5f))-span*.5f;
    }

    private static bool Screen(EncounterPlanningSnapshot s,NavigationObservation o,
        EncounterHazard halo,Lane leg,float slow,float fast,double delay,out float score)
    {
        Vector2 from=o.Position;
        float a=Vector2.Distance(from,leg.Via), b=Vector2.Distance(leg.Via,leg.End);
        float length=a+b;
        double time=(halo.Activation-o.At).TotalSeconds;
        score=0;
        double travel=o.Motion.TravelSeconds(length,delay>0 ? 0 : o.Velocity.Length(),slow);
        if (!float.IsFinite(length) || !double.IsFinite(travel) || length>21 || length>0 && travel+delay+Early>time ||
            !Inside(s,leg.Via) || !Inside(s,leg.End))return false;
        float gap=halo.Shape.Distance(new(leg.End.X,leg.End.Y));
        if(gap<.85f)return false;
        foreach(var h in s.Hazards)
        {
            if(h.Shape is not SDRect)continue;
            double at=(h.Activation-o.At).TotalSeconds;
            float lo=Math.Clamp((float)(at-Early-delay-(travel-length/slow))*slow,0,length);
            float hi=Math.Clamp((float)(at+.08)*fast,0,length);
            if(lo<=a)
            {
                var x=Vector2.Lerp(from,leg.Via,lo/Math.Max(.0001f,a));
                var y=Vector2.Lerp(from,leg.Via,Math.Min(hi,a)/Math.Max(.0001f,a));
                gap=Math.Min(gap,StripGap(h.Shape,x,y));
            }
            if(hi>a)
            {
                var x=Vector2.Lerp(leg.Via,leg.End,Math.Max(lo-a,0)/b);
                var y=Vector2.Lerp(leg.Via,leg.End,(hi-a)/b);
                gap=Math.Min(gap,StripGap(h.Shape,x,y));
            }
            if(!(gap>=Cushion))return false;
        }
        score=gap;
        return true;
    }

    private static bool Inside(EncounterPlanningSnapshot s,Vector2 v) =>
        Vector2.Distance(v,new(s.ArenaCenter.X,s.ArenaCenter.Z)) < s.Arena.Radius-.8f &&
        s.Arena.Contains(new WPos(v.X,v.Y)-s.ArenaCenter);

    // Prove a route through the forecast holes too. Only the first leg
    // will be issued, never a timed advance into an unconfirmed next hole.
    private bool Prove(EncounterPlanningSnapshot s, NavigationObservation o,ulong player,float speed,
        INavigationGrid? grid,EncounterHazard halo,ReadOnlySpan<int> future,Lane leg,double delay)
    {
        Span<EncounterRoutePoint> path=stackalloc EncounterRoutePoint[22];
        int n=0;
        path[n++]=new(o.Position,0);
        if(delay>0)path[n++]=new(o.Position,delay){CommandVelocity=Vector2.Zero};
        var from=o.Position;
        double t=delay;
        for(int i=-2;i<future.Length;i++)
        {
            var h=i<0?halo:s.Hazards[future[i]];
            var point=i==-2?leg.Via:i==-1?leg.End:Center(h);
            double at=(h.Activation-o.At).TotalSeconds;
            if(i>=0)
            {
                var edge=from-point;
                if(edge.LengthSquared()>4)point+=Vector2.Normalize(edge)*1.3f;
                var arena=new Vector2(s.ArenaCenter.X,s.ArenaCenter.Z);
                if(Vector2.Distance(point,arena)>s.Arena.Radius-1)
                    point=arena+Vector2.Normalize(point-arena)*(s.Arena.Radius-1);
                if(h.Shape.Distance(new(point.X,point.Y))<.85f)return false;
            }
            var offset=point-from;
            if(offset.LengthSquared()>.0001f)
            {
                if(!BossStepProof.Clear(s,grid,from,point))return false;
                float initial=i==-2 && delay<=0 ? o.Velocity.Length() : i==-1 && n>1 && path[n-1].CommandVelocity is { } v ? v.Length() : 0;
                t+=o.Motion.TravelSeconds(offset.Length(),initial,speed);
                if(t>at-.08)return false;
                path[n++]=new(point,t){CommandVelocity=Vector2.Normalize(offset)*speed};
                from=point;
            }
            if(i==-2)continue;
            // Include every remaining strip even if no subsequent sphere has
            // been announced. Future holes are only proof of reachability.
            double until=at+.14;
            if(i==future.Length-1)
                foreach(var x in s.Hazards)until=Math.Max(until,(x.Activation-o.At).TotalSeconds+.1);
            if(until<=t)return false;
            path[n++]=new(from,until){CommandVelocity=Vector2.Zero};
            t=until;
        }
        if(Checks>=BossSearchBudget.Total)return false;
        Checks++;
        return BossStepProof.Verified(s,o,player,speed,grid,path[..n]);
    }

    private static Lane NextLeg(Vector2 pos,Lane lane)
    {
        var after=lane.End-lane.Via;
        return after.LengthSquared()>.001f && (Vector2.DistanceSquared(pos,lane.Via)<.14f*.14f ||
            Vector2.Dot(pos-lane.Via,after)>=0 && Vector2.DistanceSquared(pos,lane.Via)<.6f*.6f)
            ? new(lane.End,lane.End) : lane;
    }

    internal NavigationCommand? Select(EncounterPlanningSnapshot s,NavigationObservation o,ulong player,float speed,
        float? baseSpeed,INavigationGrid? grid,bool manual,NavigationCommand? planned)
    {
        Span<int> later=stackalloc int[7];
        if(manual || !BossStepProof.CanTry(s,o,player,speed) ||
            !Mixed(s,o.At,later,out int count,out var halo))
        { Reset();return null; }

        var center=Center(halo);
        var here=o.Position;
        float pace=BossStepProof.Pace(speed,baseSpeed);
        double left=(halo.Activation-o.At).TotalSeconds;
        if(_encounter!=s.EncounterId || Vector2.DistanceSquared(center,_hole)>.01f ||
            Math.Abs((halo.Activation-_deadline).TotalSeconds)>.45)
        {
            Reset();
            _encounter=s.EncounterId;
            _hole=center;
        }
        _deadline=halo.Activation;
        if(_active)
        {
            var leg=NextLeg(here,_lane);
            double still=Math.Max(0,Delay-(o.At-_issued).TotalSeconds);
            if(Vector2.DistanceSquared(here,leg.End)<.10f*.10f)leg=new(here,here);
            if(Screen(s,o,halo,leg,pace,speed,still,out float retained) &&
                BossStepProof.Clear(s,grid,here,leg.Via) && BossStepProof.Clear(s,grid,leg.Via,leg.End))
            {
                _lane=leg;Margin=retained;
                return Command(here);
            }
            _active=false;
        }
        if(o.At<_retry || left is <.45 or >3.45)return null;
        // Leave a secure stationary player or a robust direct escape alone.
        if(Screen(s,o,halo,new(here,here),pace,speed,0,out _))return null;
        if(planned is {Kind:NavigationCommandKind.Move,Correction:null} move &&
            Screen(s,o,halo,new(move.Target,move.Target),pace,speed,Startup,out _) &&
            BossStepProof.Clear(s,grid,here,move.Target))return null;
        _retry=o.At.AddMilliseconds(80);
        Checks=0;
        Span<Option> best=stackalloc Option[16];
        foreach(double delay in StartupWindows)
        {
            int used=0;
            for(int j=0;j<24;j++)
            {
                float a=j*(MathF.Tau/24);
                var dir=new Vector2(MathF.Cos(a),MathF.Sin(a));
                foreach(float r in Radii)
                {
                    if(r==0 && j!=0)continue;
                    Vector2 end=center+dir*r;
                    var direct=end-here;
                    float distance=direct.Length();
                    if(distance<.1f || distance/pace+delay+Early>left)continue;
                    var side=new Vector2(-direct.Y,direct.X)/distance;
                    foreach(float turn in Turns)
                    {
                        Vector2 via=turn==0 ? end : Vector2.Lerp(here,end,.57f)+turn*side;
                        var lane=new Lane(via,end);
                        // A cast may release between two input frames.
                        if(!Screen(s,o,halo,lane,pace,speed,delay+1.0/60,out float gap))continue;
                        float score=gap-.016f*(Vector2.Distance(here,via)+Vector2.Distance(via,end))-.008f*Math.Abs(turn);
                        int slot=used;
                        while(slot>0 && best[slot-1].Score<score)--slot;
                        if(slot>=best.Length)continue;
                        for(int k=Math.Min(used,best.Length-1);k>slot;--k)best[k]=best[k-1];
                        best[slot]=new(lane,score);
                        used=Math.Min(best.Length,used+1);
                    }
                }
            }
            for(int i=0;i<used && Checks<BossSearchBudget.Total;i++)
            {
                var lane=best[i].Leg;
                if(!Prove(s,o,player,pace,grid,halo,later[..count],lane,delay) ||
                   !Prove(s,o,player,speed,grid,halo,later[..count],lane,0))continue;
                _issued=o.At;
                _active=true;
                _lane=lane;
                Delay=delay;
                Screen(s,o,halo,lane,pace,speed,delay,out float gap);
                Margin=gap;
                return Command(here);
            }
        }
        return null;
    }

    private NavigationCommand Command(Vector2 here) =>
        Vector2.DistanceSquared(here,_lane.End)<.10f*.10f ?
            new(NavigationCommandKind.Wait,here) : new(NavigationCommandKind.Move,_lane.Via);

    private static ReadOnlySpan<double> StartupWindows=>[Startup,.48,.30];
    private static ReadOnlySpan<float> Radii=>[0,1.1f,1.6f,1.85f,2.10f];
    private static ReadOnlySpan<float> Turns=>[0,.4f,-.4f,.5f,-.5f,.65f,-.65f,.75f,-.75f,1.25f,-1.25f];
}
