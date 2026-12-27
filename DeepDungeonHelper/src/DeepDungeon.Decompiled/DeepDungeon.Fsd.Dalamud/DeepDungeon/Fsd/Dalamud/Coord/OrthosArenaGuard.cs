#nullable enable
using System;
using System.Numerics;
using BossMod;
using BossMod.Components;
using System.Runtime.CompilerServices;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Coord;

// Leave live BossMod arenas untouched. Navigation caches terrain by arena identity.
internal static class OrthosArenaGuard
{
    private const float DeathRadius = 5f;
    private const float InnerLimit = DeathRadius + 1f;
    private const float OuterLimit = 19f;
    private const float PlanInner = InnerLimit + 0.5f; // spare one grid step for shortcuts and tracking
    private const float PlanOuter = 18.5f;
    private static readonly ArenaBoundsCircle ExcaliburArena = new(PlanOuter);
    private static readonly ConditionalWeakTable<ShapeDistance, SDRect> SwordZones = new();

    private sealed class PlanningBounds() : ArenaBounds(PlanOuter, 0.5f)
    {
        internal static readonly PlanningBounds Instance = new();
        private readonly ArenaBoundsCustom _outline = new(
            [new Polygon(default, PlanOuter, 128)], [new Polygon(default, PlanInner, 128)]);

        protected override PolygonClipper.Operand BuildClipPoly() => new(_outline.Polygon);
        public override float IntersectRay(in WDir originOffset, in WDir dir) => _outline.IntersectRay(originOffset, dir);
        public override bool Contains(in WDir offset) =>
            offset.LengthSq() is >= PlanInner * PlanInner and <= PlanOuter * PlanOuter;

        public override WDir ClampToBounds(in WDir offset)
        {
            float r = offset.Length();
            return r > 0f ? offset * (Math.Clamp(r, PlanInner, PlanOuter) / r) : new WDir(PlanInner, 0);
        }
    }

    internal static EncounterPlanningSnapshot Protect(EncounterPlanningSnapshot snapshot, bool statusActive)
    {
        if (snapshot is not { Territory: 1106, BossOID: 15640, BossDead: false }) return snapshot;

        // Magnetism can resolve after Barofield disappears. Keep its own timing and
        // pull/push geometry even when the arena has reverted to a full circle.
        var hazards = snapshot.Hazards;
        for (int i = 0; i < hazards.Length; i++)
        {
            if (hazards[i].Shape is not SDKnockbackInCircleAwayFromOriginPlusMixedAOEsPlusSingleCircleIntersection magnet)
                continue;
            if (hazards == snapshot.Hazards) hazards = (EncounterHazard[])hazards.Clone();
            hazards[i] = hazards[i] with { Shape = new MagnetismZone(magnet) };
        }
        var bounds = statusActive || snapshot.Arena is ArenaBoundsCustom ? PlanningBounds.Instance : snapshot.Arena;
        return bounds == snapshot.Arena && hazards == snapshot.Hazards ? snapshot : snapshot with { Arena = bounds, Hazards = hazards };
    }

    // The bundled shape uses AND for Contains and OR for Distance. Zero indicates
    // an unsafe landing or a crossing. Use the same rule for both query paths.
    private sealed class MagnetismZone(ShapeDistance original) : ShapeDistance
    {
        public override float Distance(in WPos p)
        {
            float distance = original.Distance(p);
            return distance == 0f ? -Epsilon : distance;
        }
    }

    internal static EncounterPlanningSnapshot ProtectExcalibur(EncounterPlanningSnapshot snapshot, BossModule? module)
    {
        if (snapshot is not { Territory: 1108, BossOID: 15612, BossDead: false, Arena: ArenaBoundsCircle }
            || snapshot.Arena.Radius < PlanOuter) return snapshot;

        var protectedSnapshot = snapshot with { Arena = ExcaliburArena };
        if (module == null || module.PrimaryActor.InstanceID != snapshot.EncounterId) return protectedSnapshot;
        foreach (var component in module.Components)
        {
            if (component is not SimpleAOEs { WatchedAction: 32701u } swords) continue;
            foreach (var cast in swords.Casters)
                protectedSnapshot = BufferThermalDivide(protectedSnapshot, cast);
        }
        return protectedSnapshot;
    }

    // SimpleAOEs passes its cached distance object straight to the forbidden zone.
    // Match that exact cast so Steelstrike and the elemental side hints are unchanged.
    internal static EncounterPlanningSnapshot BufferThermalDivide(EncounterPlanningSnapshot snapshot, in GenericAOEs.AOEInstance cast)
    {
        if (!ReferenceEquals(snapshot.Arena, ExcaliburArena) || cast.ShapeDistance is not SDRect original
            || cast.Shape is not AOEShapeRect rect || !cast.Risky) return snapshot;
        for (int i = 0; i < snapshot.Hazards.Length; ++i)
        {
            var hazard = snapshot.Hazards[i];
            if (!ReferenceEquals(hazard.Shape, original)) continue;
            if (!SwordZones.TryGetValue(original, out var wider))
            {
                wider = new SDRect(cast.Origin, cast.Rotation + rect.DirectionOffset,
                    rect.LengthFront, rect.LengthBack, rect.HalfWidth + 1f);
                SwordZones.AddOrUpdate(original, wider);
            }
            var hazards = (EncounterHazard[])snapshot.Hazards.Clone();
            hazards[i] = hazard with { Shape = wider };
            return snapshot with { Hazards = hazards };
        }
        return snapshot;
    }

    internal static bool Active(EncounterPlanningSnapshot? snapshot) => snapshot?.Arena is PlanningBounds || ReferenceEquals(snapshot?.Arena, ExcaliburArena);

    private static Vector2 Center(EncounterPlanningSnapshot snapshot) =>
        new(snapshot.ArenaCenter.X, snapshot.ArenaCenter.Z);

    // The runtime caches the closest free grid point. It can be on the boundary,
    // within the follower's 10 cm arrival tolerance or behind a moving player.
    internal static EncounterRoute ResolveReentry(in NavigationRequest request, EncounterRoute route, INavigationGrid? terrain)
    {
        if (route.Reason != "terrain-reentry" || !Active(request.Encounter) || terrain == null)
            return route;

        var center = Center(request.Encounter!);
        var offset = request.Position - center;
        float radius = offset.Length();
        if (radius == 0 || (radius < PlanOuter - 0.4f && (request.Encounter!.Arena is not PlanningBounds || radius > PlanInner + 0.4f)))
            return route;

        float targetRadius = radius <= PlanInner + 0.4f ? PlanInner + 0.6f : PlanOuter - 0.6f;
        var target = center + offset * (targetRadius / radius);
        var world = new Vector3(target.X, request.PlayerHeight, target.Y);
        var (x, y) = terrain.WorldToGrid(world);
        if (!terrain.IsFree(x, y) || !terrain.CanStand(world))
            return route;

        return route with
        {
            OriginUtc = request.Now,
            Points = [new(request.Position, 0), new(target, Vector2.Distance(request.Position, target) / request.Speed)]
        };
    }

    // Test the full chord, not just grid points. If already inside a buffer,
    // require a monotonically improving escape instead of trapping the player.
    private static bool Check(bool hasHole, Vector2 a, Vector2 b, out float minRadius)
    {
        Vector2 step = b - a;
        float lengthSq = step.LengthSquared();
        float dot = Vector2.Dot(a, step);
        float t = lengthSq > 0 ? Math.Clamp(-dot / lengthSq, 0f, 1f) : 0;
        minRadius = (a + t * step).Length();
        float start = a.Length();
        float end = b.Length();
        bool innerSafe = !hasHole || (start <= InnerLimit ? dot >= 0 && end > start : minRadius > InnerLimit);
        // A recovery that ends outside must still be moving inward at its end.
        bool outerSafe = end < OuterLimit || (end < start && Vector2.Dot(b, step) <= 0f);
        return innerSafe && outerSafe;
    }

    internal static bool Allows(EncounterPlanningSnapshot? snapshot, Vector2 position, NavigationCommand command)
    {
        if (!Active(snapshot)) return true;
        var center = Center(snapshot!);
        bool hasHole = snapshot!.Arena is PlanningBounds;
        if (command.Correction is { } correction && !Check(hasHole, position - center, correction - center, out _))
            return false;
        if (command.Kind != NavigationCommandKind.Move) return true;
        // The native correction may be declined. Both possible starting positions must work.
        return Check(hasHole, position - center, command.Target - center, out _)
            && (command.Correction is not { } corrected || Check(hasHole, corrected - center, command.Target - center, out _));
    }

    internal readonly record struct Report(float MinCenterDistance, float? MinHoleClearance, float MaxCenterDistance, float MinOuterPlanClearance, int GeometryFailures);

    internal static Report? Inspect(EncounterPlanningSnapshot? snapshot, Vector2 position, EncounterRoute route)
    {
        if (!Active(snapshot)) return null;
        var center = Center(snapshot!);
        var from = position - center;
        bool hasHole = snapshot!.Arena is PlanningBounds;
        float minimum = from.Length(), maximum = minimum;
        int failures = 0;
        foreach (var point in route.Points)
        {
            Vector2 to = point.Position - center;
            if (to == from) continue; // initial sample or a hold, not a movement
            if (!Check(hasHole, from, to, out float distance)) failures++;
            maximum = Math.Max(maximum, to.Length());
            minimum = Math.Min(minimum, distance);
            from = to;
        }
        return new Report(minimum, hasHole ? minimum - DeathRadius : null, maximum, PlanOuter - maximum, failures);
    }
}
