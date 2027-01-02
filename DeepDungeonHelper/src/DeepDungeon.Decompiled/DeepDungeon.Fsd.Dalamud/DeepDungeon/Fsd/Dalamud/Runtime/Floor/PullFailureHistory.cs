#nullable enable
using System;
using System.Collections.Generic;
using System.Numerics;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

// One floor only. Throttling a neutral, inaccessible pull must never hide a
// real attacker. Walking or switching rooms is not evidence of combat progress.
internal sealed class PullFailureHistory
{
    private sealed class Entry
    {
        internal uint Hp;
        internal int Count;
        internal DateTime Last, Probe;
        internal bool Flexible;
        internal Vector3 Stand, Target;
        internal float Offset;
    }

    private readonly Dictionary<ulong,Entry> _entries=new();
    private int _kills;
    private DateTime _lastEmptyScan;
    internal bool Tracked(ulong id) => _entries.ContainsKey(id);
    internal bool Exhausted(ulong id) => _entries.TryGetValue(id,out var entry) && entry.Count>=3;
    internal bool Any => _entries.Count!=0;
    internal bool Stalled {get;private set;}
    internal int Blocked {get;private set;}
    internal int EmptySweeps {get;private set;}

    internal void Reset(int kills=0)
    {
        _entries.Clear(); _kills=kills; Stalled=false; Blocked=EmptySweeps=0;
        _lastEmptyScan=default;
    }

    internal void Observe(int kills,bool open)
    {
        if(kills!=_kills || open && Any) Reset(kills);
    }

    internal int Fail(ulong id,uint hp,Vector3 stand,Vector3 target,float offset,bool flexible,DateTime now)
    {
        if(id==0 || hp==0 || !float.IsFinite(stand.LengthSquared()+target.LengthSquared()+offset)) return 0;
        if(!_entries.TryGetValue(id,out var item)) _entries[id]=item=new();
        if(item.Last!=default && (now<item.Last || hp<item.Hp || flexible!=item.Flexible))
        {
            Remove(id,item);
            _entries[id]=item=new();
        }
        if (item.Last!=default && (now-item.Last).TotalSeconds<2) return item.Count;
        item.Hp=hp; item.Stand=stand; item.Target=target; item.Last=now;
        item.Offset=offset; item.Flexible=flexible; item.Probe=now.AddSeconds(2);
        ++item.Count;
        if(item.Count==2) ++Blocked;
        return item.Count;
    }

    private void Remove(ulong id,Entry item)
    {
        if(item.Count>=2) --Blocked;
        _entries.Remove(id);
        if(Blocked==0){EmptySweeps=0;Stalled=false;_lastEmptyScan=default;}
    }

    internal bool Hold(ulong id,uint hp,bool engaged,bool flexible,DateTime now)
    {
        if(!_entries.TryGetValue(id,out var item)) return false;
        if(engaged || hp==0 || hp<item.Hp || flexible!=item.Flexible || now<item.Last)
        {
            Remove(id,item);
            return false;
        }
        return item.Count>=3 || (now-item.Last).TotalSeconds<(item.Count==1?20:60);
    }

    // A fresh standing position with a clear live ray at both heights is
    // a valid early release. A merely different room or target order isn't.
    internal bool MayProbe(ulong id,Vector3 stand,Vector3 target,float offset,DateTime now)
    {
        if(!_entries.TryGetValue(id,out var item) || item.Count<2 || now<item.Probe) return false;
        if(Vector3.DistanceSquared(stand,item.Stand)<1 && Vector3.DistanceSquared(target,item.Target)<1 &&
            Math.Abs(offset-item.Offset)<.1f) return false;
        item.Probe=now.AddMilliseconds(750);
        return true;
    }

    internal void ClearShot(ulong id)
    {
        if(_entries.TryGetValue(id,out var item)) Remove(id,item);
    }

    // Once the complete reachable-room sweep found nothing, avoid running
    // the same circuit every frame. Live enemies are still considered each tick.
    internal bool PauseSurvey(DateTime now) => Stalled && now>=_lastEmptyScan &&
        (now-_lastEmptyScan).TotalSeconds<Math.Min(30,10*EmptySweeps);

    internal bool Sweep(bool found,DateTime now)
    {
        if(found || Blocked==0)
        {
            EmptySweeps=0;Stalled=false;
            return false;
        }
        if(PauseSurvey(now)) return false;
        _lastEmptyScan=now;Stalled=true;
        ++EmptySweeps;
        return true;
    }
}
