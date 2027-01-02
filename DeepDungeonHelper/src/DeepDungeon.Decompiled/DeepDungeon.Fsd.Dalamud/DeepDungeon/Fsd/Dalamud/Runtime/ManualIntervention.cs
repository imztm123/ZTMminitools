#nullable enable
using System;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Runtime;

namespace DeepDungeon.Fsd.Dalamud.Runtime;

// This token lives only in its original RunContext. It contains no slot or
// deletion permission. It cannot start a scenario, choose a save, or survive Stop.
internal readonly record struct ManualIdentity(ulong Character,uint Job,uint Dungeon,int Floor,
    uint Territory,string Roster,long DutyStarted=0)
{
    internal bool Matches(ManualIdentity next) => Character!=0 && Job!=0 && Territory!=0 &&
        Character==next.Character && Job==next.Job && Dungeon==next.Dungeon &&
        Territory==next.Territory && Roster==next.Roster && next.Floor>=Floor &&
        (DutyStarted==0 || DutyStarted==next.DutyStarted) &&
        Eligible(Dungeon,Floor) && Eligible(next.Dungeon,next.Floor) &&
        EmergencyTakeoverPolicy.GetSegmentStartFloor(Floor)==EmergencyTakeoverPolicy.GetSegmentStartFloor(next.Floor);

    internal static bool Eligible(uint area,int floor) =>
        DeepDungeonFloorClassifier.Classify(area,floor) is DeepDungeonFloorKind.Mob or DeepDungeonFloorKind.Boss;
}

internal sealed class ManualIntervention
{
    private ManualIdentity _identity;
    private long? _readySince, _resumeRequested;
    internal bool ResumeRequested => _resumeRequested.HasValue;
    private int _readyFloor;
    private long? _outside;
    internal bool Active {get; private set;}
    internal bool Rescue {get; private set;}
    internal int FromFloor => _identity.Floor;
    internal bool Same(ManualIdentity other)=>Active && _identity.Matches(other);
    internal readonly RescueWatch Watch=new();

    internal bool Start(ManualIdentity identity,bool rescue)
    {
        if (Active || !identity.Matches(identity)) return false;
        _identity=identity;
        Active=true;
        Rescue=rescue;
        _readySince=_outside=_resumeRequested=null;
        Watch.Reset();
        return true;
    }

    internal bool Ready(ManualIdentity identity,bool safe,bool allAlive,long now,bool request=false)
    {
        if (!Active || !_identity.Matches(identity) || !safe || !allAlive)
        {
            _readySince=_resumeRequested=null;
            return false;
        }
        if (_readyFloor!=identity.Floor || now<_readySince)
        {
            _readySince=_resumeRequested=null;
            _readyFloor=identity.Floor;
        }
        // A quick second tap can arrive before the 500 ms stability sample.
        // Remember it only through this safe window, never across an interruption.
        if (request && !Rescue) _resumeRequested=now;
        if (_resumeRequested is long t && (now<t || now-t>750)) _resumeRequested=null;
        _readySince??=now;
        return now-_readySince.Value>=(Rescue?3000:500);
    }

    internal bool LeftDuty(bool outside,long now)
    {
        if (!Active || !outside) { _outside=null; return false; }
        _outside??=now;
        return now-_outside.Value>=1500;
    }

    internal void KeepManual() { Rescue=false; _readySince=_resumeRequested=null; }
    internal void Reset()
    {
        Active=Rescue=false;
        _identity=default;
        _readySince=_outside=_resumeRequested=null;
        Watch.Reset();
    }
}

internal sealed class RescueWatch
{
    private long? _progress, _weakWait;
    private int _floor,_fewest,_charge;
    private uint _rooms;
    private ulong _device,_enemy;
    private float _nearest;
    private uint _health;
    private bool _sent;
    internal const long LimitMs=90000;

    internal void Reset()
    {
        _floor=_charge=0; _fewest=int.MaxValue; _rooms=0;
        _device=_enemy=0; _nearest=float.PositiveInfinity; _health=0;
        _progress=_weakWait=null; _sent=false;
    }

    internal void Approach(long now,ulong device,float distance)
    {
        if (_progress==null || device==0 || !float.IsFinite(distance) || distance<0) return;
        if (_device==0) _device=device;
        if (device==_device && distance+1.5f<=_nearest)
        {
            _nearest=distance;
            _progress=now;
        }
    }

    internal void Dispatched(long now)
    {
        if (!_sent && _progress!=null) { _sent=true; _progress=now; }
    }

    // Never reset the clock for issuing another command, changing operators,
    // another sample from the same room, or selecting an unchanged monster.
    internal bool Due(long now,int floor,int down,int charge,int room,ulong target,uint hp,bool waitingForRecovery=false)
    {
        if (down<=0 || floor<=0) { Reset(); return false; }
        if (_floor!=floor || !_progress.HasValue || now<_progress)
        {
            Reset(); _floor=floor; _progress=now;
        }
        // Exclude only the interval actually spent waiting. A role change
        // must not erase any earlier stall time or delay a real timeout.
        if (_weakWait is long since && now>=since)
            _progress+=now-Math.Max(_progress.Value,since);
        _weakWait=waitingForRecovery ? now : null;
        uint bit=room is >=0 and <25 ? 1u<<room : 0;
        if (down<_fewest || charge>_charge || (_rooms&bit)==0 && bit!=0) _progress=now;
        _rooms|=bit;
        _charge=Math.Max(_charge,charge);
        _fewest=Math.Min(_fewest,down);
        if (target!=0)
        {
            if (target==_enemy && hp<_health) _progress=now;
            _health=target==_enemy ? Math.Min(_health,hp) : hp;
            _enemy=target;
        }
        return !waitingForRecovery && now-_progress.Value>=LimitMs;
    }
}
