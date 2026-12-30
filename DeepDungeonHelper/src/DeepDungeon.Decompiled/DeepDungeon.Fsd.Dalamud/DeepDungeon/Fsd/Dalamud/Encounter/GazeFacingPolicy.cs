#nullable enable
using System;
using DeepDungeon.Fsd.Dalamud.Coord;

namespace DeepDungeon.Fsd.Dalamud.Encounter;

// Pure feedback loop. A successful request is never used as evidence that
// the following frame (let alone the server snapshot) was safe.
internal sealed class GazeFacingPolicy
{
    internal readonly record struct Step(bool Correct, bool Native, bool CounterRebound, bool RefreshFear);

    private DateTime _nextNative, _nextWrite;
    private float? _afterMargin, _lastHeading;
    private bool _requested, _refreshedFear;
    private long _window;
    private int _unsafeStreak;
    internal int Rebounds { get; private set; }
    internal int UnsafeFrames { get; private set; }
    internal int CheckedFrames { get; private set; }
    internal float? FollowingFrame { get; private set; }
    internal float? FollowingMargin { get; private set; }
    internal bool Rebounded { get; private set; }

    internal void Clear()
    {
        _nextNative = _nextWrite = default;
        _window = 0;
        _afterMargin = _lastHeading = FollowingFrame = FollowingMargin = null;
        _requested = _refreshedFear = Rebounded = false;
        _unsafeStreak = Rebounds = UnsafeFrames = CheckedFrames = 0;
    }

    internal Step Observe(long window, DeepDungeonGaze.Turn turn, DateTime now, float actual, float margin,
        bool manual, bool awaitingFear)
    {
        if (_window != window)
        {
            Clear();
            _window = window;
        }
        Rebounded = false;
        if (!float.IsFinite(actual) || !float.IsFinite(margin) || !float.IsFinite(turn.Heading))
        {
            _requested = false;
            return default;
        }
        CheckedFrames++;
        if (margin <= 0) UnsafeFrames++;
        if (_requested)
        {
            FollowingFrame = actual;
            FollowingMargin = margin;
            Rebounded = !manual && _afterMargin > 0 && margin <= 0 &&
                _lastHeading is float last && DeepDungeonGaze.Difference(last, turn.Heading) <= .25f;
            if (Rebounded) ++Rebounds;
        }
        _requested = false;
        if (manual)
        {
            _unsafeStreak = 0;
            return default;
        }
        _unsafeStreak = margin <= 0 ? _unsafeStreak + 1 : 0;
        bool refresh = awaitingFear && MechanicExecutionController.RefreshFearFacing(turn.Action,
            turn.Remaining, _refreshedFear, false);
        // A small angular buffer against a moving caster. Leave an already-safe
        // player alone. Narrow common gaps must not cause permanent correction.
        float buffer = Math.Clamp(turn.Margin * .5f, 0, .15f);
        bool need = margin < buffer && MechanicExecutionController.NeedsFacing(actual, turn.Heading);
        bool retry = _unsafeStreak >= 2 && Rebounds > 0;
        bool native = now >= _nextNative && (refresh || need);
        return new Step(native || (need && now >= _nextWrite), native, retry && need, refresh && native);
    }

    internal void Sent(DateTime now, Step plan, bool native, float heading, float afterMargin)
    {
        if (native)
        {
            _nextNative = now.AddMilliseconds(plan.CounterRebound ? 65 : 100);
            if (plan.RefreshFear) _refreshedFear = true;
        }
        _nextWrite = now.AddMilliseconds(16);
        _lastHeading = heading;
        _afterMargin = afterMargin;
        _requested = true;
    }
}
