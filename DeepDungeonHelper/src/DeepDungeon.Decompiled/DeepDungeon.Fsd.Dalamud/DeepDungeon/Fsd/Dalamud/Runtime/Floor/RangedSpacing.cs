#nullable enable
using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Game.ClientState.Objects.Types;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Coord;
using DeepDungeon.Fsd.Dalamud.Movement;
using DeepDungeon.Fsd.Dalamud.Runtime.Helpers;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

// Some local attacks do not have a visible cast at all. Prefer one short,
// reachable firing position outside them. This is not a timed hazard or a
// reason to reject the target, pull a neutral mob, or continuously kite.
internal sealed class RangedSpacing
{
    internal readonly record struct Threat(uint Action, float Radius);
    internal static Threat Profile(uint dungeon, int floor, uint name, float hitbox, float hp) =>
        (dungeon, floor, name) switch
        {
            (2, >=61 and <=69, 7346) => new(12414, 5),     // Acid Mist
            (3, >=51 and <=59, 12178) when float.IsFinite(hitbox) && hitbox is >0 and <5 =>
                new(33181, 3 + hitbox),
            (3, >=61 and <=69, 12186) when hp is >0 and <=.50f => new(33188, 6), // death burst
            (3, >=61 and <=69, 12196) => new(32991, 5),
            (3, >=81 and <=89, 12210) => new(32738, 8),  // Heirloom Scream, zero cast time
            (4, >=91 and <=98, 14217) => new(44342, 6),
            _ => default
        };

    private readonly List<Vector3> _neutrals = new();
    private ulong _target;
    private bool _used, _gaze;
    private Vector3? _stand;
    private DateTime _until, _nextCheck;

    private static Vector2 Flat(Vector3 p) => new(p.X, p.Z);
    internal static bool ClearOfNewPulls(Vector3 from, Vector3 to, Vector3 mob)
    {
        var relative = Flat(mob) - Flat(from);
        var leg = Flat(to) - Flat(from);
        float t = Math.Clamp(Vector2.Dot(relative, leg) / Math.Max(.001f, leg.LengthSquared()), 0, 1);
        // Do not move closer to nearby uninvolved enemies, even along the leg.
        return (relative - t * leg).LengthSquared() >= Math.Min(15 * 15, relative.LengthSquared() - .01f);
    }

    internal static Vector3? Choose(Vector3 player, Vector3 target, float radius, float range,
        Func<Vector3, Vector3?> project)
    {
        var delta = Flat(player) - Flat(target);
        float distance = delta.Length();
        if (!float.IsFinite(distance) || !float.IsFinite(range) || radius <= 0 || range < radius + 5 ||
            distance >= radius + 1) return null;
        float angle = MathF.Atan2(delta.Y, delta.X);
        // Never start by cutting through the mob. The first ray is straight
        // away, and both adjacent arcs are tried if that side is obstructed.
        for (int i = 0; i < 13; i++)
        {
            float ray = angle + ((i+1)/2) * (i%2 == 0 ? 1 : -1) * MathF.PI / 12;
            var seed = new Vector3(target.X + MathF.Cos(ray) * (radius + 2), player.Y,
                target.Z + MathF.Sin(ray) * (radius + 2));
            if (Vector2.Dot(delta, Flat(seed) - Flat(player)) < -.01f) continue;
            if (project(seed) is not { } stand || !float.IsFinite(stand.Y) ||
                MathF.Abs(stand.Y - player.Y) > 1.5f) continue;
            float final = Vector2.Distance(Flat(stand), Flat(target));
            if (final >= radius + 1.5f && final <= range - 1 &&
                Vector2.Dot(delta, Flat(stand) - Flat(player)) >= -.01f &&
                Vector2.DistanceSquared(Flat(player), Flat(stand)) <= 121) return stand;
        }
        return null;
    }

    internal bool Begin(ulong target, bool freshGaze, DateTime now)
    {
        if (_target != target || freshGaze && !_gaze)
        {
            _target = target;
            _used = false;
            _stand = null;
        }
        _gaze = freshGaze;
        if (_used) return false;
        _used = true;
        _until = now.AddSeconds(2);
        _nextCheck = now.AddMilliseconds(150);
        return true;
    }

    internal bool TrySpace(NavigationSurface nav, IBattleNpc attack, Vector3 player, float range,
        uint dungeon, int floor, DateTime now, DeepDungeonGaze? gazes, Action<string,object> record)
    {
        var mob = attack;
        if (dungeon == 3 && floor is >=81 and <=89 && gazes?.CloseDeepeye() is ulong source && source != 0 &&
            source != attack.GameObjectId && CombatTargetingHelpers.GetBattleCharaByGameObjectId(source)
                is IBattleNpc { NameId:12210, IsDead:false, IsCasting:true, CastActionId:32737 } eye &&
            CombatTargetingHelpers.IsFighting(eye))
            mob = eye;
        var threat = Profile(dungeon, floor, mob.NameId, mob.HitboxRadius,
            (float)mob.CurrentHp / Math.Max(1u,mob.MaxHp));
        if (!(threat.Radius > 0)) { _gaze = false; return false; }
        bool gaze = mob.IsCasting && mob.CastActionId == 32737;
        float distance = Vector2.Distance(Flat(player), Flat(mob.Position));
        float approach = CombatChaseRanges.ForAction(range).Approach;
        if (nav.CurrentBitmap is not { } map || !float.IsFinite(distance) || distance >= threat.Radius + 1 ||
            approach < threat.Radius + 5 || UserMovementInput.IsActive || MechanicExecutionState.MovementBlocked)
        {
            _stand = null;
            if (!gaze) _gaze = false;
            return false;
        }

        bool fresh = Begin(mob.GameObjectId, gaze, now);
        if (!fresh && (_stand == null || now >= _until)) return false;
        if (fresh || now >= _nextCheck)
        {
            _nextCheck = now.AddMilliseconds(150);
            _neutrals.Clear();
            foreach (var obj in Service.GameObjects)
            {
                if (obj is IBattleNpc { SubKind:5, IsDead:false, IsTargetable:true } enemy &&
                    enemy.GameObjectId != mob.GameObjectId && !CombatTargetingHelpers.IsFighting(enemy) &&
                    Vector2.DistanceSquared(Flat(player),Flat(enemy.Position)) <= 27 * 27)
                    _neutrals.Add(enemy.Position);
            }
            bool Safe(Vector3 p)
            {
                if (!map.CanStand(p) || !map.CanTraverse(player,p)) return false;
                foreach (var n in _neutrals) if (!ClearOfNewPulls(player,p,n)) return false;
                return nav.ProbeAttackStand(p,attack.Position,approach) == true;
            }
            if (fresh)
            {
                Vector3? Project(Vector3 seed) => map.CanTraverse(player,seed) &&
                    CombatPositionNavigation.BitmapGroundPoint(map,seed) is { } point && Safe(point) ? point : null;
                _stand = Choose(player,mob.Position,threat.Radius,approach,Project);
                record("floor-instant-spacing",new { floor, nameId=mob.NameId, actionId=threat.Action,
                    radius=threat.Radius, distance, gaze, range, secondary=attack.GameObjectId!=mob.GameObjectId, decision=_stand.HasValue ? "reposition" : "no-safe-stand" });
            }
            else if (_stand is { } old && (!Safe(old) ||
                Vector2.DistanceSquared(Flat(old),Flat(mob.Position)) < MathF.Pow(threat.Radius + .75f,2)))
                _stand = null;
        }
        if (_stand is not { } dest) return false;
        if (nav.Navigate(dest,player,.45f) is NavigationState.Moving or NavigationState.StuckRepathing) return true;
        _stand = null;
        return false;
    }

    internal void Interrupt() => _stand = null;
}
