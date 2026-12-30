using System;

namespace DeepDungeon.Fsd.Dalamud.Encounter;

internal readonly record struct OutputSample(bool Complete, bool Attempted, bool Hit, bool Other,
    uint SelfAction, int Repeats, double SpanSeconds)
{
    internal bool SelfLoop => Complete && !Attempted && !Hit && !Other &&
        SelfAction != 0 && Repeats >= 3 && SpanSeconds >= 3;
    internal bool Silent => Complete && !Attempted && !Hit && !Other && SelfAction == 0;
}

internal enum OutputRepair { None, Reassert, Restart, Reposition, Alert }

// Independent of sight/pull retries: never blacklist a live attacker because its HP stopped changing.
internal sealed class CombatOutputWatch
{
    private ulong _target;
    private uint _hp;
    private DateTime _last, _since, _poll;
    private bool _ready;
    private DateTime _pause;
    private int _stage;
    private double _seconds, _next;
    internal double Seconds => _seconds;
    internal DateTime Since(DateTime now) => _since > now.AddSeconds(-8) ? _since : now.AddSeconds(-8);

    internal void Reset()
    {
        _target=0;
        _last=_poll=_pause=default;
        _ready=false;
        _seconds=0;
        _next=7;
        _stage=0;
    }

    internal bool SampleDue(ulong target, uint hp, bool ready, DateTime now)
    {
        if (target==0 || hp==0 || target!=_target || hp<_hp || now<_last ||
            now-_last>TimeSpan.FromSeconds(3))
        {
            Reset();
            _target=target;
            _since=now;
        }
        if (!ready && _ready) _pause=now;
        if (ready && !_ready && _pause!=default && now-_pause>=TimeSpan.FromSeconds(2))
        {
            // A long cast or safety hold must not immediately spend a retry.
            _since=now;
            _next=Math.Max(_next,_seconds+5);
        }
        if (ready && _ready)
            _seconds += Math.Clamp((now-_last).TotalSeconds,0,0.25);
        _last=now;
        _hp=hp;
        _ready=ready;
        if (!ready || target==0 || hp==0 || _seconds<_next || now<_poll) return false;
        _poll=now.AddMilliseconds(500);
        return true;
    }

    internal OutputRepair Decide(OutputSample sample, DateTime now)
    {
        if (!_ready || _seconds<_next || !sample.Complete) return OutputRepair.None;
        if (sample.Hit)
        {
            Reset();
            return OutputRepair.None;
        }
        // If attacks were actually attempted, don't restart the rotation.
        // After persistent failure ask the planner for one different stand.
        if (sample.Attempted && !sample.Other && _seconds >= 14)
        {
            if (_stage >= 3) return Finish();
            _stage=3;
            _since=now;
            _next=_seconds+10;
            return OutputRepair.Reposition;
        }
        if (!sample.SelfLoop && !(sample.Silent && _seconds>=14)) return OutputRepair.None;
        _since=now;
        _next=_seconds+8;
        // Never stop an ACR solely on absence of traffic. An actual repeat is
        // required again after the initial reassertion before requesting a restart.
        return _stage++ switch
        {
            0 => OutputRepair.Reassert,
            1 => sample.SelfLoop ? OutputRepair.Restart : OutputRepair.Reassert,
            2 => OutputRepair.Reposition,
            _ => Finish()
        };
    }

    private OutputRepair Finish()
    {
        _next=double.PositiveInfinity;
        return OutputRepair.Alert;
    }
}
