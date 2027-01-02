#nullable enable
using System;
using Dalamud.Game.ClientState.Objects.SubKinds;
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

    // A fixed leveling party is not FarmingPlan.IsTeam. Use the actual
    // participation setting for both ordinary leveling and targeted speed legs.
    internal static bool Party(FarmingPlan? plan) =>
        plan is { FixedParty.Enabled:true, ReusesSave:false, DungeonId:>=1 and <=4,
            Mode:FarmingMode.Hoard or FarmingMode.SpeedLeveling or FarmingMode.DeepProgression };

    internal bool InParty { get; private set; }
    internal bool CanTravel { get; private set; }
    internal int Seconds { get; private set; }
    internal bool Traveling => Active && InParty && Weak && CanTravel && !Defending;

    internal bool AllowPartyRoute(bool combat,bool changing,bool invalid,bool completed,bool failed,bool evidence) =>
        Traveling && !combat && !changing && !invalid && !completed && !failed && evidence;

    internal bool BlockRotation(bool inCombat,int engaged) =>
        PauseOutput || InParty && (!inCombat || engaged==0);

    internal static uint ReadWeakness(IPlayerCharacter player,out int seconds)
    {
        seconds=0;
        uint id=0;
        foreach (var status in player.StatusList)
        {
            if (!Weakness(status.StatusId)) continue;
            id=status.StatusId;
            seconds=Math.Max(seconds,DisplaySeconds(status.RemainingTime));
        }
        return id;
    }

    internal static int DisplaySeconds(float seconds) =>
        float.IsFinite(seconds) && seconds>0 ? (int)MathF.Ceiling(Math.Min(seconds,9999f)) : 0;

    // Reattach the prohibition before rotation and route selection. Never carry
    // a target, action, movement lease or a floor-specific task into a new map.
    internal void EnterFloor(uint area,int floor,bool party)
    {
        if (Applies(area,floor)) return;
        bool carry=party && InParty && Weak && area==_area &&
            DeepDungeonFloorClassifier.Classify(area,floor)==DeepDungeonFloorKind.Mob;
        Reset();
        if (!carry) return;
        _area=area;
        _floor=floor;
        InParty=Weak=true;
    }

    internal void ObserveParty(uint area,int floor,uint debuff,int seconds)
    {
        EnterFloor(area,floor,true);
        if (Weakness(debuff))
        {
            if (!Active && !Death(area,floor)) return;
            Weak=true;
            _clearSince=-1;
        }
        if (!Active) return;
        InParty=true;
        Seconds=Weakness(debuff) ? seconds : 0;
    }

    private long _nextScan;
    private uint _lastArea;
    private int _lastFloor;
    internal void BindParty(FarmingPlan? plan,uint area,int floor,IPlayerCharacter? player)
    {
        if (!Party(plan) || plan!.DungeonId!=area || player is not { IsDead:false,CurrentHp:>0 }) return;
        long now=Environment.TickCount64;
        // Probe immediately on death/raise or a new floor. RecoverAfterRevival
        // reads statuses every frame while attached, including the clear edge.
        if (InParty && Applies(area,floor)) return;
        if (!Active && _lastArea==area && _lastFloor==floor && now<_nextScan) return;
        _lastArea=area;
        _lastFloor=floor;
        _nextScan=now+150;
        uint id=ReadWeakness(player,out int seconds);
        if (id!=0 || Active) ObserveParty(area,floor,id,seconds);
    }

    internal string PartyStatus()
    {
        string action=Defending ? L10n.Text("仅还击已交战目标","Defending against engaged enemies") :
            CanTravel ? L10n.Text("正常探索与转层，暂停主动开怪","Exploring and changing floors without pulling") :
            L10n.Text("正在恢复，暂停主动开怪","Recovering without pulling");
        return string.Format(Seconds>0
            ? L10n.Text("衰弱保护 · 剩余 {0} 秒｜{1}","Weakness · {0}s left · {1}")
            : L10n.Text("衰弱保护｜{1}","Weakness · {1}"),Seconds,action);
    }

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
        Weak=CanLoot=Defending=InParty=CanTravel=false;
        Seconds=0;
        _nextScan=_lastFloor=0;
        _lastArea=0;
    }

    internal bool Death(uint area,int floor)
    {
        if(DeepDungeonFloorClassifier.Classify(area,floor)!=DeepDungeonFloorKind.Mob ||
            (Applies(area,floor) && WaitingForLife && !Weak)) return false;
        Reset(); _area=area; _floor=floor;
        return true;
    }

    // Observe real HP, not the optional smart-policy vitals. Keep the safety
    // planner in charge and return fire immediately on confirmed live aggro.
    internal bool Hold(long now,uint hp,uint maximum,bool engaged,bool danger,bool busy,bool nearby,bool weakened=false)
    {
        if(!Active) return false;
        CanLoot=false;
        if(hp==0) { Defending=CanTravel=false; return true; }
        if(_aliveAt<0 || now<_aliveAt) { _aliveAt=now; _quietAt=-1; }
        Defending=engaged;
        long age=Elapsed(now);
        bool healed=maximum>0 && (long)hp*100>=75L*maximum;
        if (!healed || engaged) CanTravel=false;
        if(danger || engaged || busy) _quietAt=-1;
        else if(_quietAt<0) _quietAt=now;
        // Never time out a real debuff. Debuff swaps or one missing sample
        // must not cause a one-frame pull. No simulated 100s delay on a clean raise.
        if(weakened)
        {
            _clearSince=-1;
            Weak=true;
            CanLoot=healed && _quietAt>=0 && now-_quietAt>=550 && age>=(nearby?3200:1800);
            // Latch after the initial HP and safety checks. Opening a coffer
            // or using an item must not tear down the route on every busy frame.
            if (InParty && CanLoot) CanTravel=true;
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
