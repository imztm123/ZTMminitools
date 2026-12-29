#nullable enable
using System;
using System.Numerics;
using BossMod;
using MasterPlayer.MechanicRuntime;
using Wave = DeepDungeon.Fsd.Dalamud.Coord.Eo30HeadTracker.Wave;

namespace DeepDungeon.Fsd.Dalamud.Coord;

// Keep the normal planner running. Supply one checked movement command only
// while a complete passage AND return still fit before both wing impacts.
internal sealed class Eo30WingRoute
{
    private const float Clearance = 3.3f; // predicted centre distance, not the server hit radius
    private const float ReturnDepth = 3.8f;
    private const float Reserve = .8f;
    private const float Turn = .07f;
    private const float LaneMargin = 1.8f;

    internal readonly record struct Choice(ulong Left, ulong Right, Vector2 Gap, Vector2 Through,
        Vector2 End, string Stage, Vector2 Next, float Nearest, float Slack, int Variant=0);
    internal Choice? Selected { get; private set; }
    internal string Reason { get; private set; } = "inactive";
    private int _generation;
    private DateTime _lastLog;
    private (int, string, ulong, ulong) _logged;
    private ulong _encounter;
    private DateTime _motionAt, _window;
    private Vector2 _previous;
    private float _travel, _measured, _fast, _budget;
    private bool _returnOnly;
    private DateTime _lastAdvance, _lowUntil;
    private Vector2 _anchor;
    private float _low;

    // Target speed can differ from DDH's actual movement, particularly at
    // Sprint boundaries. Use a short arc-length sample, not a chord across a turn.
    private bool Pace(NavigationObservation self,float target,float? baseSpeed)
    {
        float dt=(float)(self.At-_motionAt).TotalSeconds;
        if (dt < 0 || dt > .25f || _motionAt==default)
        {
            _window=self.At;
            _lastAdvance=_lowUntil=default;
            _travel=_measured=0;
        }
        else if (dt>0)
        {
            _travel+=Vector2.Distance(self.Position,_previous);
            float duration=(float)(self.At-_window).TotalSeconds;
            if (duration>=.18f)
            {
                _measured=_travel/duration;
                _travel=0;
                _window=self.At;
            }
        }
        if (_lastAdvance==default || Vector2.DistanceSquared(self.Position,_anchor)>.04f)
        {
            _anchor=self.Position;
            _lastAdvance=self.At;
        }
        _previous=self.Position;
        _motionAt=self.At;
        float native=self.Velocity.Length(), actual=self.DisplacementVelocity.Length();
        if (!float.IsFinite(native+actual+_measured+target) || target<1) return false;
        _fast=Math.Max(target,Math.Max(native,actual));
        // Recheck a separate route at the sustainable pace. A burst is
        // never necessary for returning to the safe band.
        _budget=Math.Min(target,baseSpeed is >0 ? baseSpeed.Value : 6f);
        if (_measured>0) _budget=Math.Min(_budget,_measured);
        // Do not alternate between sprint and idle on a single missed frame.
        if (native>=1 && actual>=1)
        {
            _low=Math.Min(native,actual);
            _lowUntil=self.At.AddSeconds(.2);
        }
        if (self.At<_lowUntil) _budget=Math.Min(_budget,_low);
        return _budget>=1;
    }

    internal NavigationCommand? Select(Eo30HeadTracker tracker, EncounterPlanningSnapshot s,
        NavigationObservation self, float speed, INavigationGrid? terrain, EncounterRoute? normal,
        int index, Action<string,object>? record = null, float? baseSpeed = null)
    {
        var wave = tracker.Current;
        if (wave == null || !ReferenceEquals(s,wave.Snapshot))
        {
            bool report = Selected.HasValue || tracker.WingPair;
            Selected = null;
            Reason = wave == null ? tracker.Reason : "stale-snapshot";
            if (report) Report(record,self.At,null,Reason,s.EncounterId,tracker.HeadCount);
            return null;
        }
        if (_generation != wave.Generation || _encounter != s.EncounterId)
        {
            Selected = null;
            _generation = wave.Generation;
            _encounter = s.EncounterId;
            _motionAt=default;
            _returnOnly=false;
        }
        var prior = Selected;
        if (!prior.HasValue) _lastAdvance=default;
        var now = self.At;
        float age = (float)(now - s.CapturedAt).TotalSeconds;
        float remaining = (float)(wave.Impact - now).TotalSeconds;
        var hints = s.Hints;
        Selected = null;
        if (age < -.01f || age > .25f || !Pace(self,speed,baseSpeed) ||
            self.MovementLocked || self.PendingDisplacement || self.ForcedMovement ||
            hints?.HoldMovement(now)==true || hints?.RequireMovement(now)==true ||
            hints?.ForcedMovement != null || hints?.PendingKnockback == true ||
            hints?.StackGoals.Length > 0 || !Eo30HeadTracker.Applies(s))
            Reason = "restricted";
        else if ((now-_lastAdvance).TotalSeconds>.4 && _measured<.5f && prior.HasValue)
        {
            // A command to move is not proof of movement. Release the
            // detour when blocked and leave the ordinary planner in charge.
            _returnOnly=true;
            Reason="no-progress";
        }
        else
        {
            var query = new Passage(wave,self.Position,age,remaining,_fast,_budget,terrain);
            if (query.CanStay(prior.HasValue)) Reason = "already-safe";
            else if (!prior.HasValue && query.SafeContinuation(normal,index)) Reason = "existing-route";
            else
            {
                if (!_returnOnly && remaining>=Reserve) Selected = query.Pick(prior);
                // If we are outside the wing lane and the full detour no
                // longer fits, get back inside. Never re-enter a wing for
                // another gap after committing to this emergency return.
                if (Selected == null && query.ProtectWing(prior) is Choice retreat)
                {
                    _returnOnly=true;
                    Selected=retreat;
                }
                Reason = Selected?.Stage ?? (remaining<Reserve ? "late" : "no-safe-return");
            }
        }
        Report(record,now,wave,Reason,s.EncounterId,tracker.HeadCount);
        return Selected is Choice step ? new NavigationCommand(NavigationCommandKind.Move,step.Next) : null;
    }

    private void Report(Action<string,object>? record, DateTime now, Wave? wave, string reason, ulong encounter, int count)
    {
        if (record==null) return;
        var key=(_generation,reason,Selected?.Left??0,Selected?.Right??0);
        if (key==_logged || (now-_lastLog).TotalSeconds<.22) return;
        _lastLog=now;
        _logged=key;
        var plan=Selected;
        record("eo30-wing-route",new
        {
            encounter, waveId=_generation, decision=reason, active=count,
            dx=wave?.Forward.X, dz=wave?.Forward.Y, headSpeed=wave?.Heads[0].Velocity.Length(),
            playerSpeed=_fast, observedSpeed=float.IsFinite(_measured)?_measured:0, budgetSpeed=_budget,
            left=plan?.Left, right=plan?.Right, gapX=plan?.Gap.X, gapZ=plan?.Gap.Y,
            targetX=plan?.Next.X, targetZ=plan?.Next.Y, returnX=plan?.End.X, returnZ=plan?.End.Y,
            nearest=plan?.Nearest, slack=plan?.Slack, impact=wave?.Impact
        });
    }

    // Closest point of the relative segment, including both endpoints.
    internal static float SeparationSquared(Vector2 start, Vector2 end)
    {
        Vector2 step=end-start;
        float len2=step.LengthSquared();
        float t=len2<1e-8f ? 0 : Math.Clamp(-Vector2.Dot(start,step)/len2,0,1);
        return (start+step*t).LengthSquared();
    }

    private readonly struct Passage
    {
        private readonly Wave _wave;
        private readonly EncounterPlanningSnapshot _s;
        private readonly Vector2 _p, _center, _down, _side;
        private readonly float _age, _time, _fast, _slow, _delay;
        private readonly INavigationGrid? _terrain;

        internal Passage(Wave wave,Vector2 player,float age,float remaining,float speed,float budget,INavigationGrid? terrain)
        {
            _wave=wave;
            _s=wave.Snapshot;
            _p=player;
            _center=new(_s.ArenaCenter.X,_s.ArenaCenter.Z);
            _down=wave.Forward;
            _side=new(_down.Y,-_down.X);
            _time=remaining;
            _age=Math.Max(0,age);
            _fast=speed;
            _slow=budget;
            _delay=.1f+Math.Max(0,wave.CastRemaining-_age);
            _terrain=terrain;
        }

        private float Margin(Vector2 p)
        {
            var pos = new WPos(p.X,p.Y);
            return Math.Min(_wave.Left.Distance(pos),_wave.Right.Distance(pos));
        }

        private float Nearest(Vector2 a,Vector2 b,float start,float end)
        {
            float min=float.MaxValue;
            foreach (var h in _wave.Heads)
            {
                var from=a-(h.Position+h.Velocity*(_age+start));
                var to=b-(h.Position+h.Velocity*(_age+end));
                min=Math.Min(min,SeparationSquared(from,to));
            }
            return MathF.Sqrt(min);
        }

        internal bool CanStay(bool returning) => Margin(_p)>=(returning ? LaneMargin-.14f : 1f) && Nearest(_p,_p,0,_time+.5f)>=Clearance;

        internal bool SafeContinuation(EncounterRoute? route,int index) =>
            SafeAtSpeed(route,index,_slow) && (_slow==_fast || SafeAtSpeed(route,index,_fast));

        private bool SafeAtSpeed(EncounterRoute? route,int index,float speed)
        {
            if (route is not { Kind:EncounterRouteKind.Ready, PredictedHits:0, Exposure:0 } ||
                route.EncounterId!=_s.EncounterId || index<0 || index+1>=route.Points.Length) return false;
            Vector2 a=_p;
            float t=0;
            for (int i=index+1;i<route.Points.Length;i++)
            {
                var point=route.Points[i];
                if (point.GameDriven) return false;
                float next=t+Vector2.Distance(a,point.Position)/speed;
                if (route.Timed) next=Math.Max(next,(float)(route.OriginUtc-_s.CapturedAt).TotalSeconds-_age+(float)point.Seconds);
                if (next>_time-Reserve || Nearest(a,point.Position,t,next)<Clearance) return false;
                t=next;
                a=point.Position;
            }
            return Margin(a)>=1 && Nearest(a,a,t,_time+.5f)>=Clearance;
        }

        // Only reached with the two verified wing strips and their one
        // coherent head row. No other attacks or unknown obstacles allowed.
        // Do not wait for a perfect gap if this would miss the wing deadline.
        internal Choice? ProtectWing(Choice? prior)
        {
            if (Margin(_p)>=(prior.HasValue ? 1.6f : 1) || !Lane(_p,out var middle)) return null;
            float direct=Vector2.Distance(_p,middle);
            if (!prior.HasValue && _time>direct/_slow+_delay+1.45f) return null;
            Choice? best=null;
            float bestScore=float.MaxValue;
            for (int i=0;i<7;i++)
            {
                float offset=i==0 ? 0 : ((i+1)/2)*(i%2==1 ? 1f : -1f);
                var to=middle+offset*_down;
                float d=Vector2.Distance(_p,to);
                float slack=_time-_delay-d/_slow;
                if (slack<.12f || Margin(to)<1.4f || !Terrain(_p,to)) continue;
                // Compare the entire transit and the remaining stay, including
                // head contacts. This is not reported as a collision-free pass.
                float slow=Risk(to,_slow,_delay,out float minSlow);
                float fast=Risk(to,_fast,0,out float minFast);
                float score=Math.Max(slow,fast)+d*.12f;
                if (prior is { Stage:"wing-priority" } previous)
                    score+=.15f*Vector2.Distance(previous.Next,to);
                if (score>=bestScore) continue;
                bestScore=score;
                best=new(0,0,_p,_p,to,"wing-priority",to,Math.Min(minSlow,minFast),slack);
            }
            return best;
        }

        private float Risk(Vector2 to,float speed,float delay,out float closest)
        {
            float finish=delay+Vector2.Distance(_p,to)/speed;
            float score=0;
            closest=float.MaxValue;
            foreach (var h in _wave.Heads)
            {
                var p=h.Position+h.Velocity*_age;
                var a=_p-p;
                var b=a-h.Velocity*delay;
                var c=to-p-h.Velocity*finish;
                var d=to-p-h.Velocity*(_time+.25f);
                float distance=MathF.Sqrt(Math.Min(SeparationSquared(a,b),
                    Math.Min(SeparationSquared(b,c),SeparationSquared(c,d))));
                closest=Math.Min(closest,distance);
                if (distance<Clearance)
                    score+=10+(Clearance-distance)+Contact(a,b,delay)+Contact(b,c,finish-delay)+Contact(c,d,_time+.25f-finish);
            }
            return score;
        }

        private static float Contact(Vector2 from,Vector2 to,float duration)
        {
            var v=to-from;
            float a=v.LengthSquared(),b=Vector2.Dot(from,v),c=from.LengthSquared()-Clearance*Clearance;
            if (a<1e-6f) return c<0 ? duration : 0;
            float r=MathF.Sqrt(Math.Max(0,b*b-a*c));
            return duration*(Math.Clamp((-b+r)/a,0,1)-Math.Clamp((-b-r)/a,0,1));
        }

        internal Choice? Pick(Choice? prior)
        {
            Choice? best=null;
            float score=float.MinValue;
            var heads=_wave.Heads;
            float ahead=float.MaxValue;
            foreach (var h in heads)
                ahead=Math.Min(ahead,Vector2.Dot(h.Position+h.Velocity*_age-_p,_down));
            if (ahead >= ReturnDepth-.3f)
            {
                if (prior is not Choice old || !Lane(_p,out var end)) return null;
                return Assess(old.Left,old.Right,_p,_p,end,"return",end);
            }
            for(int i=1;i<heads.Length;i++)
            {
                var left=heads[i-1]; var right=heads[i];
                float width=Vector2.Dot(right.Position-left.Position,_side);
                if (width<2*Clearance) continue;
                var middle=(left.Position+right.Position)*.5f;
                float lateral=Vector2.Dot(middle-_p,_side);
                bool locked=prior is Choice oldGap && oldGap.Left==left.Id && oldGap.Right==right.Id;
                // Only shorten the approach when a square turn no longer fits.
                // Test the complete diagonal against the row at both speeds.
                int first=locked ? prior!.Value.Variant : 0;
                for(int option=0;option<3;option++)
                {
                    int variant=(first+option)%3;
                    float offset=variant==2 ? Math.Min(.4f,width*.5f-Clearance-.15f) : 0;
                    if (variant==2 && offset<=0) continue;
                    float aim=lateral+offset*Math.Sign(Vector2.Dot(_center-middle,_side));
                    if (TryGap(left.Id,right.Id,aim,variant) is not Choice route) continue;
                    route=route with { Variant=variant };
                    if (locked) return route;
                    float cost=Math.Min(5,route.Nearest)+.55f*route.Slack;
                    if (cost>score) { best=route; score=cost; }
                    break;
                }
            }
            return best;
        }

        private Choice? TryGap(ulong left,ulong right,float lateral,int variant)
        {
            bool aligned=Math.Abs(lateral)<=.24f;
            var gap=_p+_side*lateral;
            if (!aligned && variant>0) gap-=_down*(Math.Abs(lateral)*.85f);
            Vector2 align=aligned ? _p : gap;
            // A slow player meets the row sooner along the path than a
            // sprinting player. Solve and check both actual turn points.
            bool stay=Margin(gap)>=LaneMargin && Nearest(gap,gap,0,_time+.5f)>=Clearance;
            Vector2 through=stay ? gap : PassPoint(align,gap,_fast);
            if (!Lane(through,out var end)) return null;
            var candidate=Assess(left,right,align,through,end,
                aligned ? "cross" : "align",aligned ? through : gap);
            if (!stay && candidate.HasValue && _slow!=_fast)
            {
                // Already safe at the current speed. Validate the path if
                // Sprint expires now, including the earlier return lane.
                var slowTurn=PassPoint(align,gap,_slow);
                if (!Lane(slowTurn,out var slowEnd)) return null;
                var slowPlan=Assess(left,right,align,slowTurn,slowEnd,
                    aligned ? "cross" : "align",aligned ? slowTurn : gap,slower:true);
                if (!slowPlan.HasValue) return null;
                candidate=candidate.Value with
                {
                    Slack=Math.Min(candidate.Value.Slack,slowPlan.Value.Slack),
                    Nearest=Math.Min(candidate.Value.Nearest,slowPlan.Value.Nearest)
                };
            }
            return candidate;
        }

        private Vector2 PassPoint(Vector2 align,Vector2 gap,float speed)
        {
            float cross=0;
            float alignment=Vector2.Distance(_p,align)/speed;
            foreach(var h in _wave.Heads)
            {
                float v=Vector2.Dot(h.Velocity,_down);
                float need=Vector2.Dot(align-h.Position,_down)+ReturnDepth-v*(_age+alignment);
                cross=Math.Max(cross,need/(1+v/speed));
            }
            return gap-_down*cross;
        }

        // Find the nearest interior of the actual two wing rectangles at
        // the proposed crossing depth. No world-coordinate lanes are assumed.
        private bool Lane(Vector2 from,out Vector2 end)
        {
            end=from;
            if (Margin(from)>=LaneMargin) return true;
            var inside=from+_side*Vector2.Dot(_center-from,_side);
            if (!(Margin(inside)>=LaneMargin)) return false;
            for(int i=0;i<10;i++)
            {
                var test=(from+inside)*.5f;
                if (Margin(test)>=LaneMargin) inside=test; else from=test;
            }
            end=inside;
            return true;
        }

        private Choice? Assess(ulong left,ulong right,Vector2 gap,Vector2 through,Vector2 end,string phase,Vector2 next,bool slower=false)
        {
            float pace=slower || phase=="return" || through==end ? _slow : _fast;
            float d1=Vector2.Distance(_p,gap),d2=Vector2.Distance(gap,through),d3=Vector2.Distance(through,end);
            float turns=(d1>.01f && d2>.01f ? Turn : 0)+(d2>.01f && d3>.01f ? Turn : 0);
            float slack=_time-_delay-turns-(d1+d2+d3)/pace;
            if (!(slack>=Reserve) || Vector2.DistanceSquared(next,_p)<.01f || !(Margin(end)>=LaneMargin)) return null;
            float min=Math.Min(Sweep(gap,through,end,pace,_delay,Turn),Sweep(gap,through,end,slower?_slow:_fast,0,0));
            if (!(min>=Clearance) || !Terrain(_p,gap) || !Terrain(gap,through) || !Terrain(through,end)) return null;
            // The live short segment must also pass the unmodified runtime
            // checks. Later segments use predicted centers, not frozen circles.
            var travel=next-_p;
            float duration=Math.Min(.1f,travel.Length()/_fast);
            var until=_p+Vector2.Normalize(travel)*(_fast*duration);
            var check=EncounterHintEvaluator.EvaluateSegment(_s,_p,until,0,duration,_s.CapturedAt.AddSeconds(_age));
            if (!check.GeometryValid || check.Hits!=0 || check.Exposure>0) return null;
            return new(left,right,gap,through,end,phase,next,min,slack);
        }

        private float Sweep(Vector2 gap,Vector2 through,Vector2 end,float speed,float delay,float turn)
        {
            float t=delay;
            float min=Nearest(_p,_p,0,t);
            Vector2 from=_p;
            for(int i=0;i<3;i++)
            {
                Vector2 to=i==0 ? gap : i==1 ? through : end;
                float d=Vector2.Distance(from,to);
                if (d<.001f) continue;
                float arrival=t+d/speed;
                min=Math.Min(min,Nearest(from,to,t,arrival));
                t=arrival;
                if(i<2 && to!=end)
                {
                    min=Math.Min(min,Nearest(to,to,t,t+turn));
                    t+=turn;
                }
                from=to;
            }
            return Math.Min(min,Nearest(end,end,t,_time+.5f));
        }

        private bool Terrain(Vector2 from,Vector2 to)
        {
            if (from==to) return true;
            if (_terrain!=null && !_terrain.CanTraverseXZ(from,to)) return false;
            // Check the stationary geometry along this leg. Temporaries are
            // exclusively the validated heads and were evaluated in Sweep.
            int steps=Math.Max(1,(int)MathF.Ceiling(Vector2.Distance(from,to)/.25f));
            for(int i=0;i<=steps;i++)
            {
                var p=Vector2.Lerp(from,to,(float)i/steps);
                if (!_s.Arena.Contains(new WDir(p.X-_center.X,p.Y-_center.Y)) ||
                    !EncounterHintEvaluator.GeometryLegal(_s,p,p)) return false;
            }
            return true;
        }
    }
}
