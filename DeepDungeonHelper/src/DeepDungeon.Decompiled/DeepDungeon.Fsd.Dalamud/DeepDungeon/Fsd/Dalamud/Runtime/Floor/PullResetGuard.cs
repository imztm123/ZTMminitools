#nullable enable
using System;
using System.Numerics;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

internal enum ResetPullAction { None, Reposition, Hold, Release, Cooldown }

// This history must survive DropInvalidTarget. Otherwise each new pull starts
// at the same "good" firing point with a fresh no-progress timer.
internal sealed class PullResetGuard
{
    private ulong _id, _tried, _cooling;
    private uint _entity;
    private Vector3 _start,_mob;
    private DateTime _firstLoss,_lastLoss,_moveUntil,_coolUntil,_retryAfter;
    private int _drops;
    private bool _damaged;
    private float _standRadius,_mobRadius;
    internal int Drops => _drops;
    internal bool Moving => _moveUntil!=default;
    internal bool Holding(ulong id,DateTime now) => Moving && id==_id && now<_moveUntil;
    internal bool Cooling(ulong id,DateTime now) => id!=0 && id==_cooling && now<_coolUntil;

    internal void Reset()
    {
        ClearWindow();
        _cooling=_tried=0;
        _coolUntil=_retryAfter=default;
    }

    private void ClearWindow()
    {
        _id=0;
        _drops=0;
        _damaged=false;
        _moveUntil=default;
    }

    private static float DistanceSq(Vector3 a,Vector3 b) =>
        (a.X-b.X)*(a.X-b.X)+(a.Z-b.Z)*(a.Z-b.Z);

    internal void Lost(ulong id,uint entity,DateTime now,Vector3 player,Vector3 mob,bool damaged)
    {
        if (id==0 || entity==0 || Cooling(id,now)) return;
        if (_id!=id || _entity!=entity || now<_lastLoss || now-_firstLoss>TimeSpan.FromSeconds(12) ||
            DistanceSq(_start,player)>9 || DistanceSq(_mob,mob)>9)
        {
            ClearWindow();
            _id=id; _entity=entity; _start=player; _mob=mob;
            _firstLoss=now;
        }
        else if (now-_lastLoss<TimeSpan.FromMilliseconds(150)) return;
        _lastLoss=now;
        ++_drops;
        _damaged|=damaged;
    }

    internal ResetPullAction Next(ulong id,uint entity,DateTime now,Vector3 player,Vector3 mob,
        uint hp,uint maximum,float range,bool safeIdle)
    {
        if (_id==0) return ResetPullAction.None;
        if (id!=_id || entity!=_entity || hp==0 || maximum==0 || now<_lastLoss ||
            DistanceSq(mob,_mob)>9 || (!Moving && (now-_firstLoss>TimeSpan.FromSeconds(12) || DistanceSq(player,_start)>9)))
        {
            ClearWindow();
            return ResetPullAction.None;
        }
        if (!safeIdle || hp!=maximum)
        {
            if (Moving) ClearWindow();
            else if (hp<maximum) _damaged=true;
            return ResetPullAction.None;
        }
        if (Moving)
        {
            if (!Blocks(id,player))
            {
                ClearWindow();
                return ResetPullAction.Release;
            }
            return now<_moveUntil ? ResetPullAction.Hold : Defer(id,now);
        }
        // Count actual losses of combat, not frames. Require a full reset,
        // including when HP is restored between the two sampled frames.
        if (_drops<(_damaged ? 3 : 5)) return ResetPullAction.None;
        if (_tried==id && now<_retryAfter) return Defer(id,now);
        _tried=id; _retryAfter=now.AddSeconds(35);
        _moveUntil=now.AddSeconds(5);
        _standRadius=range>=12 ? 5 : 2;
        _mobRadius=range>=12 ? MathF.Min(9,range*.55f) : 0;
        _start=player;
        _mob=mob;
        return ResetPullAction.Reposition;
    }

    internal bool Blocks(ulong id,Vector3 stand) => Moving && id==_id &&
        (DistanceSq(stand,_start)<_standRadius*_standRadius || DistanceSq(stand,_mob)<_mobRadius*_mobRadius);

    internal ResetPullAction Defer(ulong id,DateTime now)
    {
        _cooling=id; _coolUntil=now.AddSeconds(20);
        ClearWindow();
        return ResetPullAction.Cooldown;
    }
}
