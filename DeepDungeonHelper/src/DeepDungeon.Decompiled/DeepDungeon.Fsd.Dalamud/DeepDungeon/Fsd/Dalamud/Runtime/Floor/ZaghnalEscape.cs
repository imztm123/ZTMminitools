#nullable enable
using System;
using System.Collections.Generic;
using System.Numerics;
using MasterPlayer.MechanicRuntime;
using BossMod;
using Dalamud.Game.ClientState.Objects.Types;
using DeepDungeon.Fsd.Dalamud.Coord;
using DeepDungeon.Fsd.Dalamud.Runtime.Helpers;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

// One instance per floor. A neutral Zaghnal can cast without being on the player's enmity list.
internal sealed class ZaghnalEscape
{
    internal const float ScanRadius = 75f;
    internal const float Margin = 5f;
    private const float ArrivalAllowance = 1f;
    internal static bool Applies(uint area, int floor, uint nameId) =>
        area == 3 && (nameId, floor) is (12230, >= 93 and <= 95) or (12227, >= 95 and <= 98);

    internal static bool ScansFloor(uint area, int floor) =>
        Applies(area, floor, 12230) || Applies(area, floor, 12227);

    internal static bool MatchesAction(uint nameId, uint action) => nameId switch
    {
        12227 => action == 32931,
        12230 => action is 32937 or 33080 or 32888,
        _ => false
    };

    internal string EscapeSource { get; private set; } = "orthos-zaghnal-escape";

    internal static float Radius(uint action) => action switch
    {
        32931 or 32937 => 30f, 33080 => 60f, 32888 => 10f, _ => 0f
    };

    private static Vector2 XZ(Vector3 p) => new(p.X, p.Z);
    internal readonly record struct Circle(Vector3 Center, float Radius)
    {
        internal float Clearance(Vector3 pos) => Vector2.Distance(XZ(pos), XZ(Center)) - Radius;
    }

    private readonly record struct Cast(ulong Caster, uint NameId, uint Action, Circle Area, long Until, float Remaining);
    private readonly List<Cast> _casts = new();
    private readonly List<ulong> _nearby = new();
    private Circle[] _hazards = new Circle[8];
    private long _scanAt, _recheck;
    private Vector3? _destination;
    private Vector3? _overlapAnchor;
    private ShapeDistance[] _guard = [];
    private bool _guardDirty = true;
    private ulong _waitingForCaster;

    internal static bool ShouldEvade(float clearance, bool wasEvading, bool waitingForOverlap) =>
        clearance < Margin + (wasEvading ? 4 : 2) || (wasEvading && waitingForOverlap);

    // Only add solid obstacles once outside every blast. Inside a blast the
    // escape route must remain legal, even when it starts at the caster.
    internal static ShapeDistance[] BuildGuard(ReadOnlySpan<Circle> blasts)
    {
        var obstacles = new ShapeDistance[blasts.Length];
        for (int i = 0; i < blasts.Length; ++i)
        {
            var c = blasts[i];
            obstacles[i] = new SDCircle(new WPos(c.Center.X, c.Center.Z), c.Radius + Margin - 0.6f);
        }
        return obstacles;
    }

    internal bool PrepareLocalDodge(ReadOnlySpan<Circle> blasts, Vector3 player)
    {
        if (_overlapAnchor.HasValue && !_guardDirty) return false;
        _guard = BuildGuard(blasts);
        _guardDirty = false;
        _overlapAnchor = player;
        return true;
    }

    internal EncounterPlanningSnapshot? ProtectLocalPlan(EncounterPlanningSnapshot? plan)
    {
        if (_overlapAnchor == null || plan == null || plan.EncounterId != 0 || plan.Territory != 1108)
            return plan;
        return plan with { StaticObstacles = plan.StaticObstacles.Length == 0
            ? _guard : [..plan.StaticObstacles, .._guard] };
    }

    // Also check the actual follower leg (including correction snaps) in case
    // a plan was already in flight when the set of active casts changed.
    internal bool AllowsCommand(Vector2 start, NavigationCommand command) =>
        _overlapAnchor == null || AllowsCommand(_hazards.AsSpan(0, _casts.Count), start, command);

    internal static bool AllowsCommand(ReadOnlySpan<Circle> blasts, Vector2 start, NavigationCommand command)
    {
        static bool Clear(ReadOnlySpan<Circle> areas, Vector2 a, Vector2 b)
        {
            var delta = b - a;
            foreach (var c in areas)
            {
                var offset = XZ(c.Center) - a;
                float t = delta.LengthSquared() <= 0.000001f ? 0 :
                    Math.Clamp(Vector2.Dot(offset, delta) / delta.LengthSquared(), 0, 1);
                float radius = c.Radius + Margin - 0.6f;
                if ((offset - delta * t).LengthSquared() < radius * radius) return false;
            }
            return true;
        }
        if (command.Correction is { } snap && !Clear(blasts, start, snap)) return false;
        return command.Kind != NavigationCommandKind.Move ||
            (Clear(blasts, start, command.Target) &&
             (command.Correction is not { } corrected || Clear(blasts, corrected, command.Target)));
    }

    private ulong _preferred;
    internal bool Evading { get; private set; }

    internal static bool MayPull(bool combat, bool passageOpen, bool protectedAction, bool evading) =>
        !combat && !passageOpen && !protectedAction && !evading;

    internal IBattleNpc? Pick(RunContext ctx, Vector3 player, float range, CombatPositionRecoveryController? recovery)
    {
        if (_nearby.Count == 0 || Evading || !(range > 0) || ctx.Duty.IsTransitioning ||
            ctx.Duty.IsBossFloor || ctx.Duty.PassageOpen || ctx.HasHoardBlocker ||
            ctx.ProtectHoardRoute || CombatTargetingHelpers.CombatActive()) return null;
        IBattleNpc? best = null;
        float nearest = float.PositiveInfinity;
        foreach (ulong id in _nearby)
        {
            if (Service.GameObjects.SearchById(id) is not IBattleNpc
                { IsDead: false, IsTargetable: true, IsCasting: false, SubKind: 5, CurrentHp: > 0 } mob ||
                !Applies(ctx.Duty.DungeonId, ctx.Duty.Floor, mob.NameId) ||
                CombatTargetingHelpers.IsFighting(mob) || ctx.IsCombatTargetSuppressed(id) ||
                !ctx.IsNewCombatTargetAllowed(mob) ||
                recovery?.IsPullTargetUnavailable(id, mob.Position, DateTime.UtcNow) == true) continue;
            float distance = Vector2.DistanceSquared(XZ(player), XZ(mob.Position));
            if (distance > range * range || (id != _preferred && distance >= nearest) ||
                !CombatPositionNavigation.CheckAttack(player, mob.Position, range).Allowed) continue;
            if (id == _preferred) return mob;
            best = mob;
            nearest = distance;
        }
        _preferred = best?.GameObjectId ?? 0;
        return best;
    }

    internal static float Clearance(ReadOnlySpan<Circle> circles, Vector3 pos)
    {
        float min = float.MaxValue;
        foreach (var c in circles) min = Math.Min(min, c.Clearance(pos));
        return min;
    }

    // Never cut across a different blast zone that the player is already outside.
    internal static bool SafeSegment(ReadOnlySpan<Circle> circles, Vector3 start, Vector3 end, bool surrounded = false)
    {
        Vector2 delta = XZ(end) - XZ(start);
        float length2 = delta.LengthSquared();
        if (length2 < 0.001f) return false;
        foreach (var c in circles)
        {
            Vector2 offset = XZ(c.Center) - XZ(start);
            float radius = c.Radius + Margin;
            // Do not flee through a caster just because the opposite exit is unobstructed.
            // Keep at least the starting clearance, allowing for angular sampling in overlaps.
            if (offset.LengthSquared() < radius * radius)
            {
                float distance = offset.Length();
                // If surrounded, relax only already overlapping circles, never enter a new blast.
                radius = surrounded && distance < c.Radius
                    ? Math.Min(distance * 0.5f, 5f)
                    : Math.Max(distance >= c.Radius ? c.Radius : 0f,
                        distance - (circles.Length == 1 ? 0.01f : 0.5f));
            }
            float t = Math.Clamp(Vector2.Dot(offset, delta) / length2, 0, 1);
            if ((offset - t * delta).LengthSquared() < radius * radius) return false;
        }
        return true;
    }

    internal static Vector3? Find(ReadOnlySpan<Circle> circles, Vector3 player, Func<Vector3, Vector3?> project)
    {
        float before = Clearance(circles, player);
        if (before >= Margin) return null;
        var direct = FindExit(circles, player, project, before, false);
        if (direct != null || circles.Length < 2) return direct;
        // Multiple casters around the player can make every direction approach at least one.
        return FindExit(circles, player, project, before, true);
    }

    private static Vector3? FindExit(ReadOnlySpan<Circle> circles, Vector3 player,
        Func<Vector3, Vector3?> project, float before, bool surrounded)
    {
        Vector3? best = null;
        float shortest = float.MaxValue, improvement = before + 0.5f;
        // Solve the far intersection along each ray for every overlapping disc.
        // The nearest exit from one disc alone may still be deep inside another.
        for (int i = 0; i < 48; i++)
        {
            float angle = i * MathF.PI / 24;
            Vector3 dir = new(MathF.Cos(angle), 0, MathF.Sin(angle));
            if (circles.Length == 1 && Vector2.Dot(XZ(circles[0].Center) - XZ(player), XZ(dir)) > 0.001f)
                continue;
            float exit = 0;
            foreach (var c in circles)
            {
                Vector2 offset = XZ(c.Center) - XZ(player);
                float radius = c.Radius + Margin;
                float inside = radius * radius - offset.LengthSquared();
                if (inside <= 0) continue;
                float along = Vector2.Dot(offset, XZ(dir));
                exit = Math.Max(exit, along + MathF.Sqrt(along * along + inside));
            }
            float goal = exit + ArrivalAllowance;
            if (goal >= shortest) continue;
            // A wall can force a short step first. Re-evaluate from that corner.
            for (float d = goal; d >= 1; d -= 2)
            {
                if (d < exit && shortest < float.MaxValue) break;
                var seed = player + d * dir;
                if (!SafeSegment(circles, player, seed, surrounded) || project(seed) is not { } point ||
                    (XZ(seed) != XZ(point) && !SafeSegment(circles, player, point, surrounded))) continue;
                float clear = Clearance(circles, point);
                if (clear >= Margin + 0.5f)
                {
                    shortest = d;
                    best = point;
                    break;
                }
                if (shortest == float.MaxValue && clear > improvement)
                {
                    improvement = clear;
                    best = point;
                    break;
                }
            }
        }
        return best;
    }

    private void Scan(int floor, Vector3 player, long now, Action<string, object> record)
    {
        _scanAt = now + 100;
        _nearby.Clear();
        _casts.RemoveAll(c => c.Until <= now);
        foreach (var obj in Service.GameObjects)
        {
            if (obj is not IBattleNpc mob || !Applies(3, floor, mob.NameId) || mob.IsDead ||
                !(Vector2.DistanceSquared(XZ(player), XZ(mob.Position)) <= ScanRadius * ScanRadius)) continue;
            if (!mob.IsCasting)
            {
                if (!CombatTargetingHelpers.IsFighting(mob)) _nearby.Add(mob.GameObjectId);
                continue;
            }
            uint action = mob.CastActionId;
            if (!MatchesAction(mob.NameId, action)) continue;
            float radius = Radius(action);
            if (radius == 0) continue;
            Vector3 center = mob.Position;
            if (action == 32888)
            {
                var target = Service.GameObjects.SearchById(mob.CastTargetObjectId);
                if (target == null || target.GameObjectId == Service.LocalPlayer?.GameObjectId) continue;
                center = target.Position;
            }
            var circle = new Circle(center, radius);
            if (!float.IsFinite(circle.Clearance(player))) continue;
            ulong id = mob.GameObjectId;
            int index = _casts.FindIndex(c => c.Caster == id && c.Action == action);
            // Keep each cast for a short independent settlement window, even if aggro changes.
            var cast = new Cast(id, mob.NameId, action, circle, now + 350, Math.Max(0, mob.TotalCastTime - mob.CurrentCastTime));
            if (index < 0)
            {
                _casts.Add(cast);
                record(action == 32931 ? "orthos-fitter-cast" : "orthos-zaghnal-cast", new { floor, action, id, casterId = id, nameId = mob.NameId, center.X, center.Z, radius,
                    distance = circle.Clearance(player) + radius, remaining = cast.Remaining });
            }
            else _casts[index] = cast;
        }
        if (_guard.Length != _casts.Count) _guardDirty = true;
        if (_casts.Count > _hazards.Length) Array.Resize(ref _hazards, _casts.Count * 2);
        for (int i = 0; i < _casts.Count; i++)
        {
            if (_hazards[i] != _casts[i].Area) { _recheck = 0; _guardDirty = true; }
            _hazards[i] = _casts[i].Area;
        }
    }

    internal bool Tick(int floor, Vector3 player, NavBitmap? map, NavigationSurface nav, Action<string, object> record)
    {
        long now = Environment.TickCount64;
        if (now >= _scanAt) Scan(floor, player, now, record);
        var hazards = _hazards.AsSpan(0, _casts.Count);
        float clearance = Clearance(hazards, player);
        // Brake before entering the margin. Distant casts alone do not freeze exploration.
        bool wasEvading = Evading;
        // A second dodge can take us past the usual release threshold. Do not
        // immediately chase back into the original circle before it resolves.
        if (_waitingForCaster != 0)
        {
            bool live = false;
            foreach (var c in _casts)
                if (c.Caster == _waitingForCaster) { live = true; break; }
            if (!live) _waitingForCaster = 0;
        }
        Evading = ShouldEvade(clearance, wasEvading, _waitingForCaster != 0);
        Cast nearest = default;
        if (Evading)
        {
            foreach (var c in _casts)
                if (c.Area.Clearance(player) <= clearance) { nearest = c; break; }
            EscapeSource = nearest.Action == 32931 ? "orthos-fitter-escape" : "orthos-zaghnal-escape";
        }
        // Keep the local hazard planner live while waiting outside the blast.
        // Cancelling every frame used to hide a second enemy's entire cone cast.
        if (Evading && clearance >= Margin && nav.NeedsSafetyPlan)
        {
            if (_waitingForCaster == 0) _waitingForCaster = nearest.Caster;
            if (PrepareLocalDodge(hazards, player))
            {
                nav.Cancel();
                record("orthos-escape-local-dodge", new { floor, nearest.Action, nearest.Caster,
                    clearance, count = hazards.Length, player.X, player.Z });
            }
            _destination = null;
            _recheck = 0;
            // A fixed, already-satisfied goal gives the planner freedom to move
            // out of the cone without chasing anything or resetting each frame.
            nav.Navigate(_overlapAnchor ?? player, player, 30f);
            return true;
        }
        bool wasDodging = _overlapAnchor.HasValue;
        _overlapAnchor = null;
        if (!Evading || clearance >= Margin)
        {
            if (wasEvading || Evading) nav.Cancel();
            _destination = null;
            _recheck = 0;
            return Evading;
        }
        if (!wasEvading || wasDodging) nav.Cancel();
        if (map != null && now >= _recheck)
        {
            _recheck = now + 250;
            if (_destination is not { } old || !map.CanTraverse(player, old) ||
                Clearance(hazards, old) < Margin || !SafeSegment(hazards, player, old))
            {
                Vector3? Project(Vector3 seed) =>
                    map.CanTraverse(player, seed) && CombatPositionNavigation.BitmapGroundPoint(map, seed) is { } point &&
                    map.CanStand(point) && map.CanTraverse(player, point) ? point : null;
                _destination = Find(hazards, player, Project);
                bool detour = false;
                if ((_destination is not { } direct || Clearance(hazards, direct) < Margin) &&
                    BlastEscapeRoute.Next(hazards, player, map.CanTraverse, Project) is { } waypoint)
                {
                    _destination = waypoint;
                    detour = true;
                }
                record(EscapeSource, new { floor, player.X, player.Z, clearance, margin = Margin, detour,
                    casterId = nearest.Caster, nameId = nearest.NameId, action = nearest.Action,
                    centerX = nearest.Area.Center.X, centerZ = nearest.Area.Center.Z, radius = nearest.Area.Radius,
                    distance = clearance + nearest.Area.Radius, remaining = nearest.Remaining,
                    count = hazards.Length, goalX = _destination?.X, goalZ = _destination?.Z });
            }
        }
        if (_destination is { } dest && map != null)
        {
            if (nav.Navigate(dest, player, 0.5f) is NavigationState.Failed or NavigationState.StuckGiveUp)
                _destination = null;
        }
        else nav.Cancel();
        return true;
    }
}
