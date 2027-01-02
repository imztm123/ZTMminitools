#nullable enable
using System;
using System.Numerics;

namespace DeepDungeon.Fsd.Dalamud.Movement;

// API 13 automatic boss orbit only. Latch the initial direction for one
// strategy and boss instance, including transient loss of movement control.
internal sealed class TwOrbit
{
    internal static readonly OrbitHistory History=new();
    private ulong _bound;
    private float _sign;
    internal float Bind(ulong target,float candidate)
    {
        if (_bound!=target || _sign==0)
        {
            _bound=target;
            _sign=candidate<0 ? -1 : 1;
        }
        Reset();
        History.Clear();
        _frames=_stableFrames=_unavailable=0;
        _longest=_max=0;
        _min=float.MaxValue;
        _nextReport=0;
        return _sign;
    }

    // The stable reference traces turn about 240 degrees/s. Estimate the
    // corresponding radius from measured horizontal travel, not the speed UI.
    private const float ReferenceTurn = 4 * MathF.PI / 3;
    private Vector2 _previous;
    private float _seconds, _length, _speed;
    private bool _sampling;
    internal bool Tracking { get; private set; }
    internal float Speed => _speed;

    internal void Reset()
    {
        _sampling = Tracking = false;
        _seconds = _length = _speed = 0;
    }

    internal float Radius(Vector2 player, float distance, float phase, float raw, double gapMs)
    {
        if (!(gapMs is > 0 and < 125) || !(distance is > 0.05f and <= 2.5f) ||
            !float.IsFinite(player.LengthSquared()) || !float.IsFinite(phase) || !float.IsFinite(raw))
        {
            Reset();
            return raw;
        }
        if (_sampling)
        {
            float dt=(float)gapMs/1000;
            float length=Vector2.Distance(_previous,player);
            if (length > 12*dt+0.15f) { Reset(); return raw; }
            _length+=length;
            _seconds+=dt;
            if (_seconds>=0.18f)
            {
                float speed=_length/_seconds;
                _length=_seconds=0;
                if (speed is < 3.5f or > 9f) { Reset(); return raw; }
                _speed=_speed==0 ? speed : _speed+0.2f*(speed-_speed);
            }
        }
        _sampling=true;
        _previous=player;
        if (_speed==0) return raw;

        float center=Math.Clamp(_speed/ReferenceTurn,0.85f,1.85f);
        // Acquire the rear arc normally. Do not smooth the fast entry or
        // override the original correction on the opposite side of the boss.
        if (MathF.Abs(distance-center)>0.65f || phase is <= 181 or >= 330) Tracking=false;
        if (phase is >= 195 and <= 265 && MathF.Abs(distance-center)<=0.16f) Tracking=true;
        if (!Tracking) return raw;

        // Preserve fine adjustments. Soften large swings of the requested
        // radius when successive boss-facing samples arrive in bursts.
        float delta=raw-center;
        float fine=Math.Clamp(delta,-0.018f,0.018f);
        float blend=Math.Clamp(MathF.Min((phase-181)/22,(330-phase)/40),0,1);
        return raw - 0.72f*blend*(delta-fine);
    }

    private long _nextReport, _nextGap, _nextPause;
    internal void Pause(ulong target, string reason)
    {
        Reset();
        History.Clear();
        long now=Environment.TickCount64;
        if (now<_nextPause) return;
        _nextPause=now+2000;
        TwTrace.Emit("tw-orbit",new {reason,target});
    }
    private int _frames, _stableFrames, _unavailable;
    private float _min=float.MaxValue, _max;
    private double _longest;
    private uint _cast;
    private bool _lastLock;
    private long _nextLockReport;

    internal void Observe(ulong target, Vector2 radial, float rotation, float phase, float sign,
        float raw, float applied, uint action, bool moving, bool locked, bool legacy,
        bool controls, double gap, string? owner)
    {
        float distance=radial.Length();
        if (!float.IsFinite(distance+rotation+phase+raw+applied)) return;
        _frames++;
        if (Tracking) _stableFrames++;
        if (!controls) _unavailable++;
        if (distance<=2.5f) { _min=Math.Min(_min,distance); _max=Math.Max(_max,distance); }
        _longest=Math.Max(_longest,gap);
        long now=Environment.TickCount64;
        History.Add(new OrbitPoint(now,target,distance,MathF.Atan2(radial.X,radial.Y),
            rotation,sign,applied,locked,moving,controls));
        string? reason=action!=_cast ? action!=0 ? "cast-start" : "cast-end" :
            gap>=125 && now>=_nextGap ? "update-gap" :
            locked!=_lastLock && now>=_nextLockReport ? "rotation-lock-change" :
            now>=_nextReport ? "sample" : null;
        if (locked!=_lastLock && reason!=null) _nextLockReport=now+500;
        _lastLock=locked;
        if (reason==null) return;
        _cast=action;
        _nextReport=now+3000;
        if (gap>=125) _nextGap=now+2000;
        TwTrace.Emit("tw-orbit",new { reason,target,action,distance,rotation,phase,sign,directionHeld=_bound==target && _sign==sign,raw,applied,
            moving,locked,legacy,controls,owner,gapMs=Math.Round(gap,2),peakGapMs=Math.Round(_longest,2),
            frames=_frames,stabilized=_stableFrames,controlMisses=_unavailable,measuredSpeed=_speed,
            minDistance=_min==float.MaxValue?(float?)null:_min, maxDistance=_max });
        _frames=_stableFrames=_unavailable=0;
        _min=float.MaxValue;
        _max=0;
        _longest=0;
    }
}
