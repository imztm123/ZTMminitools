#nullable enable
using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.Types;
using DeepDungeon.Fsd.Dalamud.Runtime.Helpers;
using DeepDungeon.Fsd.Dalamud.Runtime.Combat;
using DeepDungeon.Fsd.Runtime;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

// BNpcName IDs, not localized names, spawn probabilities or pull priority.
// A floor range alone is never evidence of a live threat. Some ranged
// attackers also have a lethal mechanic and rank as Lethal in combat.
internal static class OffsetRangedCatalog
{
    internal static bool Contains(uint dungeon,uint nameId) => dungeon switch
    {
        1 => nameId is 5479 or 4996 or 5005 or 5017 or 5019 or 5020 or 5026 or 5301 or
            5303 or 5305 or 5335 or 5480 or 5381 or 5375 or 5390 or 5399 or 5402 or
            5404 or 5405 or 5412 or 5437 or 5431 or 5433 or 5434 or 5463 or 5472 or 5473 or
            5331, // Palace Anzu, reported ranged DoT
        2 => nameId is 7276 or 7280 or 7288 or 7290 or 7291 or 7313 or 7315 or 7322 or
            7330 or 7332 or 7336 or 7344 or 7358 or 7378 or 7379 or 7380 or 7387,
        3 => nameId is 12112 or 12118 or 12114 or 12121 or 12120 or 12132 or 12134 or
            12169 or 12161 or 12180 or 12222 or 12216 or 12229 or 12224 or 12223 or 12232 or
            12212 or 12225 or 12235 or 12322, // additional reports of autos at -7
        4 => nameId is 8642 or 14136 or 14137 or 14145 or 14180 or 14210 or 14213 or 14207 or 14219 or
            14204, // also explicitly reported as a high-damage ranged attacker
        _ => false
    };
}

internal readonly record struct RangedObservation(uint SeenId, uint NearId, uint EngagedId)
{
    internal int ExtraNearby { get; init; }
    internal RangedThreat Snapshot(bool underground,bool pull) =>
        new(SeenId != 0,NearId != 0,pull,EngagedId != 0,underground) { ExtraNearby = this.ExtraNearby };

    internal static bool Live(uint dungeon, IBattleChara mob) =>
        mob is IBattleNpc { ObjectKind: ObjectKind.BattleNpc, SubKind:5, IsDead:false, IsTargetable:true, CurrentHp:>0 }
        && OffsetRangedCatalog.Contains(dungeon,mob.NameId);

    internal static bool WillPull(IBattleChara selected, Vector3 position,float range,bool combat,bool holdFire) =>
        !CombatTargetingHelpers.IsFighting(selected) &&
        CombatReach.Measure(position,selected.Position,selected.HitboxRadius,range)
            .CanPrepare(combat,false,holdFire,false,false,true);

    internal static bool AttackingPlayer(IBattleChara mob,ulong playerId) =>
        CombatTargetingHelpers.IsFighting(mob) &&
        ((playerId != 0 && mob.TargetObjectId == playerId) || CombatTargetingHelpers.IsEngaged(mob));

    internal RangedObservation Add(uint nameId,Vector3 origin,Vector3 position,bool engaged)
    {
        float dx=origin.X-position.X, dz=origin.Z-position.Z;
        float square=dx*dx+dz*dz;
        if (!float.IsFinite(square)) return this;
        return new(SeenId == 0 ? nameId : SeenId,
            NearId == 0 && square <= RangedThreat.NearRadius*RangedThreat.NearRadius ? nameId : NearId,
            EngagedId == 0 && engaged ? nameId : EngagedId) { ExtraNearby = this.ExtraNearby };
    }

    internal static RangedObservation Scan(uint dungeon,Vector3 origin,ulong playerId,
        IEnumerable<IGameObject> objects,Func<IBattleChara,ulong,bool> attacking)
    {
        RangedObservation result=default;
        Span<ulong> ids = stackalloc ulong[10];
        int count=0;
        foreach (var obj in objects)
        {
            if (obj is not IBattleChara mob || !Live(dungeon,mob)) continue;
            result=result.Add(mob.NameId,origin,mob.Position,attacking(mob,playerId));
            float dx=origin.X-mob.Position.X, dz=origin.Z-mob.Position.Z;
            if (count < ids.Length && dx*dx+dz*dz <= RangedThreat.NearRadius*RangedThreat.NearRadius &&
                !ids[..count].Contains(mob.GameObjectId)) ids[count++] = mob.GameObjectId;
            if (count == ids.Length && result.EngagedId != 0) break;
        }
        return result with { ExtraNearby = Math.Max(0,count-1) };
    }
}

// One bounded pause per continuous encounter. Retargeting, a refused request
// and stale status updates must not keep restarting the pause.
internal sealed class SerenityWait
{
    internal const int LimitMs=4000;
    private long? _start;
    private long? _absentSince;
    internal bool Holding { get; private set; }
    internal bool Update(long now,bool danger,bool usableOrPending)
    {
        if (!danger || !usableOrPending)
        {
            _absentSince??=now;
            return Holding=false;
        }
        // A long frame alone does not indicate the enemy disappeared.
        if (_absentSince is long absent && now-absent>=1000) _start=null;
        _absentSince=null;
        _start??=now;
        return Holding=now-_start.Value < LimitMs;
    }
}
