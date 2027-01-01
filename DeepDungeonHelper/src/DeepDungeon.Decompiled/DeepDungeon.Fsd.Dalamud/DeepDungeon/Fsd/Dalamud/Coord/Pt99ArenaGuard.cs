#nullable enable
using System;
using System.Collections.Generic;
using System.Numerics;
using BossMod;
using BossMod.Components;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Coord;

// Only the session thread mutates this tracker. Each planner sees immutable geometry.
internal sealed partial class Pt99ArenaGuard
{
    // Half extents 20 x 15. Keep the outermost light/dark pools usable.
    private static readonly Vector2 Limit = new(19, 14);
    private const float CastRadius = 3.35f, PillarRadius = 3.07f;
    private const string TimedExit = "pt99-escape-before-spikes";
    // BMR NavigationDecision.ActivationToG keeps one second in reserve.
    private const float PreviewReserve = 1f;
    private int _casts, _pillars;
    private ulong _encounter;
    private Bounds? _bounds;

    internal static bool Active(EncounterPlanningSnapshot? s) =>
        s is { Territory: 1290, BossOID: 18666 or 18667, BossDead: false };

    // Run after BMR has populated the live hints, before either the movement
    // restrictions or the planner takes its snapshot. Never change the module's
    // cached AoEs: optional colour selection resumes on the next clear frame.
    internal static void OrderHints(AIHints hints, BossModule module, Actor player, DateTime now)
    {
        ShapeDistance? pool = null;
        foreach (var component in module.Components)
        {
            if (component is not GenericAOEs aoe || component.GetType().Name != "LightAndDark") continue;
            foreach (ref readonly var item in aoe.ActiveAOEs(0, player))
                if (item.Risky && item.ShapeDistance != null) { pool = item.ShapeDistance; break; }
            break;
        }
        OrderHints(hints, now, player.FindStatus(4562u).HasValue, pool);
    }

    internal static void OrderHints(AIHints hints, DateTime now, bool chainsActive, ShapeDistance? pool)
    {
        var (mode, stop, finish) = hints.ImminentSpecialMode;
        bool chains = mode == AIHints.SpecialMode.NoMovement && stop != default;
        if (chains && finish == default && !chainsActive && (now - stop).TotalSeconds > 3.5)
        {
            // A missing status-loss event otherwise locks the rest of the fight.
            hints.ImminentSpecialMode = default;
            chains = false;
        }
        if (chainsActive && !chains && mode == AIHints.SpecialMode.Normal)
            hints.AddSpecialMode(AIHints.SpecialMode.NoMovement, now);

        var zones = hints.ForbiddenZones;
        bool danger = false;
        bool reordered = false;
        for (int i = 0; i < zones.Count; ++i)
        {
            var z = zones[i];
            if (z.shapeDistance is not (SDRect or SDCircle)) continue;
            danger = true;
            // Blade of First Light can land DURING the 3s movement lock.
            // Reach its safe lane before stopping. Do not alter the actual lock.
            if (chains && z.shapeDistance is SDRect && stop > now && z.activation >= stop &&
                (z.activation - stop).TotalSeconds <= 3.5)
            {
                zones[i] = z with { activation = stop.AddMilliseconds(-450) };
                reordered = true;
            }
        }
        // An active Drain Aether puts the opposite pool in TemporaryObstacles.
        // Never defer that check, a timed colour deadline, or a Spinelash bait.
        if (pool != null && hints.TemporaryObstacles.Count == 0 && (danger || chains || chainsActive))
            zones.RemoveAll(z => ReferenceEquals(z.shapeDistance, pool) && z.activation <= now);
        if (reordered) zones.Sort(static (a,b) => a.activation.CompareTo(b.activation));
    }

    internal void Reset()
    {
        _casts = _pillars = 0;
        _encounter = 0;
        _bounds = null;
    }

    internal void MapEffect(byte index, uint state)
    {
        if (index == 0 && state == 0x00080004) _casts = _pillars = 0;
        else if (index < 12 && state == 0x00020001) _pillars |= 1 << index;
    }

    private static Vector2 Center(EncounterPlanningSnapshot s) => new(s.ArenaCenter.X, s.ArenaCenter.Z);
    private static Vector2 Spike(int i) => new(7 * MathF.Sin(i * MathF.PI / 6), -7 * MathF.Cos(i * MathF.PI / 6));
    private static Vector2 Offset(SDCircle c, EncounterPlanningSnapshot s) => new Vector2(c.Center.X, c.Center.Z) - Center(s);

    internal EncounterPlanningSnapshot Protect(EncounterPlanningSnapshot s, ShapeDistance? finishPool = null)
    {
        if (!Active(s)) { Reset(); return s; }
        if (_encounter != s.EncounterId) Reset();
        _encounter = s.EncounterId;
        bool blast = false;
        // Also recover pillars when attaching after the map effects.
        for (int i = 0; i < 12; ++i)
        {
            var p = Spike(i);
            if (s.Arena is not Bounds && !s.Arena.Contains(new WDir(p.X, p.Y))) _pillars |= 1 << i;
        }
        foreach (var h in s.Hazards)
        {
            if (h.Shape is not SDCircle c || h.ExpiresAt < s.CapturedAt) continue;
            var offset = Offset(c, s);
            if (c.Radius == 8 && offset.LengthSquared() < 0.1f) blast = true;
            if (c.Radius != 3) continue;
            for (int i = 0; i < 12; ++i)
                if (Vector2.DistanceSquared(offset, Spike(i)) < 0.1f) _casts |= 1 << i;
        }
        int pending = _casts & ~_pillars;
        if (pending != 0 || _pillars != 0 || blast || !QuietFinish(s,finishPool)) finishPool=null;
        if (_bounds == null || _bounds.Pending != pending || _bounds.Pillars != _pillars || _bounds.Blast != blast ||
            !ReferenceEquals(_bounds.FinishPool,finishPool))
            _bounds = new Bounds(pending, _pillars, blast, finishPool, Center(s));
        return s with { Arena = _bounds };
    }

    private sealed class Bounds : ArenaBounds
    {
        internal readonly int Pending, Pillars;
        internal readonly bool Blast;
        private readonly ArenaBoundsCustom _outline;
        internal readonly (Vector2 Point, float Radius, int Index)[] Holes;

        internal readonly ShapeDistance? FinishPool;
        internal readonly Vector2[] FinishGoals;
        internal Bounds(int pending, int pillars, bool blast, ShapeDistance? pool, Vector2 center) : base(Limit.X, 0.5f)
        {
            FinishPool=pool;
            FinishGoals=pool==null ? [] : SamplePool(pool,center);
            Pending = pending;
            Pillars = pillars;
            Blast = blast;
            List<Shape> cutouts = [];
            List<(Vector2, float, int)> holes = [];
            for (int i = 0; i < 12; ++i)
            {
                if (((pending | pillars) & (1 << i)) == 0) continue;
                float r = (pending & (1 << i)) != 0 ? CastRadius : PillarRadius;
                var p = Spike(i);
                holes.Add((p, r, i));
                cutouts.Add(new Polygon(new WPos(p.X, p.Y), r, 64));
            }
            Holes = holes.ToArray();
            _outline = new ArenaBoundsCustom([new BossMod.Rectangle(default, Limit.X, Limit.Y)], cutouts.ToArray());
        }

        protected override PolygonClipper.Operand BuildClipPoly() => new(_outline.Polygon);
        public override float IntersectRay(in WDir offset, in WDir dir) => _outline.IntersectRay(offset, dir);
        public override WDir ClampToBounds(in WDir offset) => _outline.ClampToBounds(offset);
        public override bool Contains(in WDir p) => Safe(new(p.X, p.Z));

        internal bool Safe(Vector2 p)
        {
            if (!(Math.Abs(p.X) <= Limit.X && Math.Abs(p.Y) <= Limit.Y)) return false;
            foreach (var h in Holes)
                if (Vector2.DistanceSquared(p, h.Point) <= h.Radius * h.Radius) return false;
            return true;
        }

        internal bool Segment(Vector2 from, Vector2 to)
        {
            // Convex outer rectangle. A start outside the inset may only move back inside.
            if (!Safe(to) || !float.IsFinite(from.LengthSquared())) return false;
            foreach (var h in Holes)
                if (!Clear(from - h.Point, to - h.Point, h.Radius)) return false;
            // Do not cut back through the center after escaping the pull.
            return !Blast || from.Length() <= 8.55f || Clear(from, to, 8.55f);
        }

        // Only a dedicated outward escape may cross a telegraph. Map effects,
        // missing cast data and already formed pillars remain hard obstacles.
        internal bool TimedSegment(EncounterPlanningSnapshot s, Vector2 from, Vector2 to,
            DateTime now, float speed, out float slack)
        {
            slack = float.PositiveInfinity;
            var step = to - from;
            float length = step.Length();
            if (!Blast || Pending == 0 || !Safe(to) || to.LengthSquared() < 10.6f * 10.6f ||
                from.LengthSquared() >= 10.6f * 10.6f || !(length > 0 && speed > 0) ||
                !float.IsFinite(length) || !float.IsFinite(speed) ||
                from.Length() > 8.55f && !Clear(from, to, 8.55f)) return false;
            var dir = step / length;
            foreach (var hole in Holes)
            {
                if ((Pillars & (1 << hole.Index)) != 0)
                {
                    if (!Clear(from - hole.Point, to - hole.Point, hole.Radius)) return false;
                    continue;
                }

                // Compute the LAST point inside the buffered 3m telegraph. A
                // short chord between two previews has to clear both in time.
                var delta = hole.Point - from;
                float along = Vector2.Dot(delta, dir);
                float halfChord2 = 3.6f * 3.6f - (delta.LengthSquared() - along * along);
                if (halfChord2 < 0) continue;
                float halfChord = MathF.Sqrt(halfChord2);
                float exit = along + halfChord;
                if (exit < 0 || along - halfChord > length) continue;
                if (exit >= length) return false;
                DateTime deadline = DateTime.MaxValue;
                foreach (var h in s.Hazards)
                    if (h.Shape is SDCircle { Radius: 3 } circle &&
                        Vector2.DistanceSquared(Offset(circle, s), hole.Point) < 0.1f &&
                        h.Activation < deadline) deadline = h.Activation;
                if (deadline == DateTime.MaxValue) return false;
                var remaining = (float)(deadline - now).TotalSeconds - exit / Math.Min(speed, 6f);
                if (remaining < PreviewReserve) return false;
                slack = Math.Min(slack, remaining);
            }
            return true;
        }

        private static bool Clear(Vector2 from, Vector2 to, float radius)
        {
            var step = to - from;
            float dot = Vector2.Dot(from, step);
            if (from.LengthSquared() <= radius * radius)
                return dot >= 0 && to.LengthSquared() > radius * radius;
            float t = Math.Clamp(-dot / Math.Max(step.LengthSquared(), 1e-9f), 0, 1);
            return (from + step * t).LengthSquared() > radius * radius;
        }
    }

    internal static Vector3 ClampGoal(EncounterPlanningSnapshot s, Vector3 goal)
    {
        var c = Center(s);
        var p = Vector2.Clamp(new Vector2(goal.X, goal.Z) - c, -Limit, Limit) + c;
        return new(p.X, goal.Y, p.Y);
    }

    internal static bool Allows(EncounterPlanningSnapshot? s, Vector2 player, NavigationCommand command,
        EncounterRoute? route = null, DateTime now = default, float speed = 0)
    {
        if (!Active(s) || s!.Arena is not Bounds bounds) return true;
        var center = Center(s);
        bool moving = command.Kind == NavigationCommandKind.Move;
        if (moving && route?.Reason == TimedExit && command.Correction == null && route.Points.Length == 2 &&
            command.Target == route.Points[1].Position && route.EncounterId == s.EncounterId && now >= s.CapturedAt &&
            Vector2.DistanceSquared(player, center) < 10.6f * 10.6f)
            return bounds.TimedSegment(s, player - center, command.Target - center, now, speed, out _);
        if (command.Correction is { } p && (!bounds.Segment(player - center, p - center) ||
            moving && !bounds.Segment(p - center, command.Target - center))) return false;
        return !moving || bounds.Segment(player - center, command.Target - center);
    }

    internal static bool NeedsEscape(EncounterPlanningSnapshot? s, Vector2 player) =>
        Active(s) && s!.Arena is Bounds b && (!b.Safe(player - Center(s)) ||
            b.Blast && Vector2.DistanceSquared(player, Center(s)) < 10.6f * 10.6f);

    internal static bool CanHold(EncounterPlanningSnapshot? s, Vector2 player, EncounterRoute? route) =>
        !Active(s) || (!NeedsEscape(s, player) && !(route?.PredictedHits > 0));

    internal static bool LegalRoute(EncounterPlanningSnapshot? s, Vector2 player, EncounterRoute route)
    {
        if (!Active(s) || s!.Arena is not Bounds bounds) return true;
        var center = Center(s);
        var from = player - center;
        if (route.Reason == TimedExit && route.Points.Length == 2 && route.Points[1].Seconds > 0)
        {
            var end = route.Points[1].Position - center;
            var speed = Vector2.Distance(route.Points[0].Position, route.Points[1].Position) / (float)route.Points[1].Seconds;
            return bounds.TimedSegment(s, from, end,
                s.CapturedAt > route.OriginUtc ? s.CapturedAt : route.OriginUtc, speed, out _);
        }
        foreach (var point in route.Points)
        {
            var to = point.Position - center;
            if (from == to) continue;
            if (!bounds.Segment(from, to)) return false;
            from = to;
        }
        return true;
    }

    internal static object? Inspect(EncounterPlanningSnapshot? s, Vector2 player, Vector2 goal, EncounterRoute? route, bool holding = false)
    {
        if (!Active(s) || s!.Arena is not Bounds bounds) return null;
        var center = Center(s);
        bool hazard = Array.Exists(s.Hazards, h => h.Shape.Distance(new WPos(player.X, player.Y)) < 0);
        double? lastSpikeIn = null;
        if (bounds.Pending != 0)
            foreach (var h in s.Hazards)
                if (h.Shape is SDCircle { Radius: 3 } spike && h.Activation != default && h.Activation != DateTime.MaxValue &&
                    Math.Abs(Offset(spike, s).Length() - 7) < 0.3f)
                {
                    double seconds = (h.Activation - s.CapturedAt).TotalSeconds;
                    if (lastSpikeIn == null || seconds > lastSpikeIn) lastSpikeIn = seconds;
                }
        return new
        {
            s.BossOID, arena = "PT99", radius = bounds.Radius, halfWidth = Limit.X, halfHeight = Limit.Y,
            holes = bounds.Holes.Length, bounds.Pending, bounds.Pillars, bounds.Blast,
            goalSafe = bounds.Safe(goal - center), playerSafe = bounds.Safe(player - center),
            insideHazard = hazard, routeHasHits = route?.PredictedHits > 0,
            holdingInDanger = holding && (hazard || route?.PredictedHits > 0),
            needsEscape = NeedsEscape(s, player), timedExit = route?.Reason == TimedExit,
            lastSpikeIn, moveLock = s.Hints?.HoldMovement(s.CapturedAt), failure = route?.Reason?.StartsWith("pt99-no-") == true ? route.Reason : null
        };
    }

    // Only use this short local escape for the static pull/spike pattern. Other
    // mechanics (including moving hazards and forced motion) keep the timed solver.
    internal static EncounterRoute? Escape(NavigationRequest request)
    {
        var s = request.Encounter;
        if (!NeedsEscape(s, request.Position) || s!.Arena is not Bounds b ||
            s.Hints?.HoldMovement(request.Now) == true || request.Speed <= 0 || request.Observation is { MovementLocked: true } or { ForcedMovement: true } or { PendingDisplacement: true } ||
            s.MovingObstacles.Length + s.Chasers.Length + s.ChasingHazards.Length + s.Knockbacks.Length != 0 ||
            s.Residence != null || s.UsesDutyTerrain) return null;
        var center = Center(s);
        var start = request.Position - center;
        if (!float.IsFinite(start.LengthSquared())) return null;
        bool inside = b.Blast && start.Length() < 10.6f;
        float best = float.PositiveInfinity;
        EncounterRoute? result = null;
        if (Math.Abs(start.X) > Limit.X || Math.Abs(start.Y) > Limit.Y)
        {
            // Return farther than the follower's 10 cm tolerance, without cutting
            // across the platform or losing the narrow light/dark edge pools.
            var inner = Limit - new Vector2(0.35f);
            Try(Vector2.Clamp(start, -inner, inner));
            return result;
        }

        // Test the radial line first. Include each of the twelve possible last
        // gaps exactly, then try a turn inside the unoccupied core.
        if (start.LengthSquared() > 0.01f) Try(Vector2.Normalize(start) * 11.2f);
        for (int i = 0; i < 48; ++i)
        {
            var to = new Vector2(MathF.Sin(i * MathF.PI / 24), -MathF.Cos(i * MathF.PI / 24)) * 11.2f;
            Try(to);
            if (inside && start.Length() < 8 && b.Holes.Length > 0)
                Try(to, to * 0.24f);
        }
        // Prefer a genuine gap at equal cost. Don't turn back towards the
        // centre each time another telegraph appears ahead of a safe run.
        if (inside && b.Pending != 0 && best > 11.2f - start.Length() + 0.35f)
        {
            if (start.LengthSquared() > 0.01f) Try(Vector2.Normalize(start) * 11.2f, timed: true);
            for (int i = 0; i < 48; ++i)
                Try(new Vector2(MathF.Sin(i * MathF.PI / 24), -MathF.Cos(i * MathF.PI / 24)) * 11.2f, timed: true);
        }
        // A closed ring has no legal chord to the outside. Get clear of the
        // spikes on this side if possible; never claim this avoids the blast.
        if (result == null && !b.Safe(start))
            for (int i = 0; i < 12; ++i) Try(Spike(i) * 0.42f, trapped: b.Blast);
        if (result == null && inside && start.Length() < 7 && b.Holes.Length == 12)
            return new EncounterRoute(s.EncounterId, request.Now, EncounterRouteKind.NoRoute, [],
                1, 0, 0, "pt99-no-safe-exit-sealed-ring");
        return result;

        void Try(Vector2 end, Vector2? turn = null, bool trapped = false, bool timed = false)
        {
            var first = turn ?? end;
            float slack = float.PositiveInfinity;
            if (timed)
            {
                if (!b.TimedSegment(s, start, end, request.Now, request.Speed, out slack)) return;
            }
            else if (!b.Segment(start, first) || turn.HasValue && !b.Segment(first, end)) return;
            float length = Vector2.Distance(start, first) + Vector2.Distance(first, end);
            if (length <= 0.1f || length > 40 || length >= best) return;
            float duration = length / request.Speed;
            int hits = trapped ? 1 : 0;
            float exposure = 0;
            var from = start;
            float elapsed = 0;
            for (int leg = 0; leg < (turn.HasValue ? 2 : 1); ++leg)
            {
                var dest = leg == 0 ? first : end;
                float seconds = Vector2.Distance(from, dest) / request.Speed;
                int steps = (int)MathF.Ceiling(Vector2.Distance(from, dest) / 0.2f);
                for (int j = 1; j <= steps; ++j)
                {
                    float t = (float)j / steps;
                    var q = center + Vector2.Lerp(from, dest, t);
                    var p = new WPos(q.X, q.Y);
                    foreach (var obstacle in s.StaticObstacles)
                        if (obstacle.Distance(p) <= 0.35f) return;
                    foreach (var obstacle in s.TemporaryObstacles)
                        if (obstacle.Distance(p) <= 0.35f) return;
                    foreach (var h in s.Hazards)
                    {
                        if (h.ExpiresAt < request.Now || h.Shape.Distance(p) > 0.6f) continue;
                        // LightAndDark's standing buff preference can conflict with
                        // leaving the exploding pool. Account for it, never erase it.
                        if (b.Blast && h.Shape is SDInvertedPolygonWithHoles && h.SourceId == 0 &&
                            h.Kind == EncounterHazardKind.Persistent && h.Activation <= request.Now)
                        {
                            exposure += seconds / steps;
                            continue;
                        }
                        double until = (h.Activation - request.Now).TotalSeconds;
                        if (h.Shape is SDCircle c && ((c.Radius == 8 && Offset(c, s).LengthSquared() < 0.1f) ||
                            (c.Radius == 3 && Math.Abs(Offset(c, s).Length() - 7) < 0.3f)))
                        {
                            if (until < elapsed + seconds * t + 0.2) hits = Math.Max(1, hits);
                            continue;
                        }
                        return;
                    }
                }
                elapsed += seconds;
                from = dest;
            }
            float score = length + hits * 100 + exposure + (timed ? 0.25f + 0.1f / slack : 0);
            if (score >= best) return;
            best = score;
            EncounterRoutePoint a = new(request.Position, 0), z = new(center + end, duration);
            EncounterRoutePoint[] path = turn.HasValue
                ? [a, new(center + first, Vector2.Distance(start, first) / request.Speed), z] : [a, z];
            result = new EncounterRoute(s.EncounterId, request.Now, EncounterRouteKind.Ready, path,
                hits + (exposure > 0 ? 1 : 0), exposure, 0,
                timed ? TimedExit : hits > 0 ? "pt99-no-clean-exit" : exposure > 0 ? "pt99-escape-color-conflict" : "pt99-escape")
                { Timed = false, AllowCorrection = false };
        }
    }

    internal static EncounterRoute Validate(NavigationRequest request, EncounterRoute route)
    {
        var s = request.Encounter;
        if (!Active(s) || route.Kind == EncounterRouteKind.NoRoute) return route;
        bool legal = LegalRoute(s, request.Position, route);
        if (legal && (CanHold(s, request.Position, route) ||
            route.Points.Length > 1 && Vector2.DistanceSquared(route.Points[1].Position, request.Position) > 0.01f))
            return route;
        return route with { Kind = EncounterRouteKind.NoRoute, Reason = legal ? "pt99-no-safe-exit" : "pt99-no-safe-segment" };
    }
}
