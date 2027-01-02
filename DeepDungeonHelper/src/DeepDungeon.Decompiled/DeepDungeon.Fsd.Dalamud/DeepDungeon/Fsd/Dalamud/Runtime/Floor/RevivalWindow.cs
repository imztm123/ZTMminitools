#nullable enable
using System;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Runtime;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

// Duty-scoped: no lease, target, settings or action state travels across sets.
internal sealed class RevivalWindow
{
    private uint _area;
    private int _floor;
    private long _aliveAt=-1, _quietAt=-1;
    internal bool Active => _floor>0;
    internal bool WaitingForLife => Active && _aliveAt<0;
    internal bool Defending { get; private set; }
    internal bool PauseOutput => Active && !Defending;
    internal bool Weak { get; private set; }
    internal bool CanLoot { get; private set; }
    private long _clearSince=-1;
    internal static bool Weakness(uint id) => id is 43 or 44; // Weakness / Brink of Death
    internal long Elapsed(long now) => _aliveAt<0 ? 0 : Math.Max(0,now-_aliveAt);
    internal bool Applies(uint area,int floor) => Active && area==_area && floor==_floor;

    internal void DuringEscape(bool engaged)
    {
        if(!Active) return;
        CanLoot=false;
        Defending=engaged;
        _quietAt=-1;
    }

    internal void Reset()
    {
        _floor=0; _area=0; _aliveAt=_quietAt=_clearSince=-1;
        Weak=CanLoot=Defending=false;
    }

    internal bool Death(uint area,int floor)
    {
        if(DeepDungeonFloorClassifier.Classify(area,floor)!=DeepDungeonFloorKind.Mob ||
            (Applies(area,floor) && WaitingForLife)) return false;
        Reset(); _area=area; _floor=floor;
        return true;
    }

    // Observe real HP, not the optional smart-policy vitals. Keep the safety
    // planner in charge and return fire immediately on confirmed live aggro.
    internal bool Hold(long now,uint hp,uint maximum,bool engaged,bool danger,bool busy,bool nearby,bool weakened=false)
    {
        if(!Active) return false;
        CanLoot=false;
        if(hp==0) { Defending=false; return true; }
        if(_aliveAt<0 || now<_aliveAt) { _aliveAt=now; _quietAt=-1; }
        Defending=engaged;
        long age=Elapsed(now);
        bool healed=maximum>0 && (long)hp*100>=75L*maximum;
        if(danger || engaged || busy) _quietAt=-1;
        else if(_quietAt<0) _quietAt=now;
        // Never time out a real debuff. Debuff swaps or one missing sample
        // must not cause a one-frame pull. No simulated 100s delay on a clean raise.
        if(weakened)
        {
            _clearSince=-1;
            Weak=true;
            CanLoot=healed && _quietAt>=0 && now-_quietAt>=550 && age>=(nearby?3200:1800);
            return true;
        }
        if(Weak)
        {
            if(_clearSince<0 || now<_clearSince) _clearSince=now;
            if(now-_clearSince<550) return true;
            Weak=false;
        }
        // Wait for at least one fresh threat/item sample. Danger must
        // never hold a healthy, fighting player out of combat.
        if (age>=9000 || (!danger && !busy && !engaged && now-_quietAt>=550 &&
            age>=(nearby?3200:1800) && (healed || age>=6500)))
        {
            Reset();
            return false;
        }
        return true;
    }
}
