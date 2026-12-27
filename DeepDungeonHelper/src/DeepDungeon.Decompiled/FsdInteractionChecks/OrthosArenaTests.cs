using BossMod;
using BossMod.Components;
using DeepDungeon.Fsd.Dalamud.Coord;
using MasterPlayer.MechanicRuntime;
using System.Numerics;
using Xunit;
using Magnet = BossMod.SDKnockbackInCircleAwayFromOriginPlusMixedAOEsPlusSingleCircleIntersection;

namespace FsdInteractionChecks;

public class OrthosArenaTests
{
    private static readonly DateTime Now = DateTime.UnixEpoch;
    private static readonly WPos Center = new(-600, -300);

    private static EncounterPlanningSnapshot Raw(bool sword, params EncounterHazard[] hazards) =>
        new((ushort)(sword ? 1108 : 1106), 1, sword ? 15612u : 15640u, Now,
            new(-600, 0, -300), 5f, true, false, Center, new ArenaBoundsCircle(sword ? 19.5f : 20f),
            hazards, [], [], []);

    private static EncounterPlanningSnapshot Guarded(bool sword) => sword
        ? OrthosArenaGuard.ProtectExcalibur(Raw(true), null)
        : OrthosArenaGuard.Protect(Raw(false), true);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Plan_inside_18_5_reject_outer_commands_and_allow_return(bool sword)
    {
        var s = Guarded(sword);
        Assert.True(s.Arena.Contains(new WDir(18.5f, 0)));
        Assert.False(s.Arena.Contains(new WDir(18.51f, 0)));
        Vector2 inside = new(-582, -300), outside = new(-580.19f, -300);
        Assert.False(OrthosArenaGuard.Allows(s, inside, new(NavigationCommandKind.Move, outside)));
        Assert.False(OrthosArenaGuard.Allows(s, inside, new(NavigationCommandKind.Wait, inside, outside)));
        Assert.True(OrthosArenaGuard.Allows(s, outside, new(NavigationCommandKind.Move, inside)));
        var route = new EncounterRoute(1, Now, EncounterRouteKind.Ready, [new(inside, 0), new(outside, 1)], 0, 0, 0, "outer");
        var report = OrthosArenaGuard.Inspect(s, inside, route).Value;
        Assert.Equal(1, report.GeometryFailures);
        Assert.InRange(report.MinOuterPlanClearance, -1.32f, -1.30f);
        var planner = new NavigationPlanner();
        var q = new NavigationRequest(Now, outside, new(-600,-300), 30, 18.6f, null, s);
        var reentry = OrthosArenaGuard.ResolveReentry(q, planner.Plan(q, default), planner.CurrentTerrain);
        Assert.Equal("terrain-reentry", reentry.Reason);
        Assert.InRange(Vector2.Distance(reentry.Points[^1].Position, q.Goal), 17.8f, 18.0f);
        Assert.Equal(0, OrthosArenaGuard.Inspect(s, outside, reentry).Value.GeometryFailures);
    }

    [Fact]
    public void No_center_hole_on_excalibur_or_after_barofield_loss()
    {
        Vector2 start = new(-590, -300);
        var move = new NavigationCommand(NavigationCommandKind.Move, new(-610, -300));
        Assert.False(OrthosArenaGuard.Allows(Guarded(false), start, move));
        Assert.True(OrthosArenaGuard.Allows(Guarded(true), start, move));
        Assert.True(OrthosArenaGuard.Allows(OrthosArenaGuard.Protect(Raw(false), false), start, move));
        Assert.Same(Guarded(true).Arena, Guarded(true).Arena);
        var raw = Raw(true);
        foreach (var other in new[] { raw with { Territory = 1107, BossOID = 15651 }, raw with { BossDead = true },
            raw with { Territory = 1106 }, raw with { BossOID = 15640 } })
            Assert.Same(other, OrthosArenaGuard.ProtectExcalibur(other, null));
    }

    [Theory]
    [InlineData(false, 11, true)]
    [InlineData(true, 7, true)]
    [InlineData(true, 17, false)]
    public void Magnetism_checks_landing_or_crossing_even_after_arena_change(bool pull, float x, bool danger)
    {
        var hazard = new EncounterHazard(new Magnet(Center, new(-623,-300), 19, 10,
            new SDUnion([]), Center, 5.5f, pull), Now.AddSeconds(3), EncounterHazardKind.Persistent);
        var raw = Raw(false, hazard);
        var point = new WPos(-600 + x, -300);
        foreach (bool active in new[] { false, true })
        {
            var s = OrthosArenaGuard.Protect(raw, active);
            Assert.Equal(active, OrthosArenaGuard.Active(s));
            Assert.Equal(danger, s.Hazards[0].Shape.Contains(point));
            Assert.Equal(danger, s.Hazards[0].Shape.Distance(point) < 0);
            Assert.Equal(hazard.Activation, s.Hazards[0].Activation);
            Assert.Same(hazard.Shape, raw.Hazards[0].Shape);
        }
    }

    [Fact]
    public void Real_planner_can_leave_center_for_the_correct_thermal_divide_side()
    {
        var shape = new AOEShapeRect(40, 4);
        var origin = new WPos(-600, -320);
        var at = Now.AddSeconds(4);
        var zone = shape.Distance(origin, default);
        var cast = new GenericAOEs.AOEInstance(shape, origin, default, at, shapeDistance: zone, singleImpact: true);
        var wrongSide = new SDCone(Center, 40, new Angle(MathF.PI / 2), new Angle(MathF.PI / 2));
        var raw = Raw(true, new(zone, at, EncounterHazardKind.Impact), new(wrongSide, at, EncounterHazardKind.Impact));
        var s = OrthosArenaGuard.BufferThermalDivide(OrthosArenaGuard.ProtectExcalibur(raw, null), cast);
        var planner = new NavigationPlanner();
        var q = new NavigationRequest(Now, new(-600,-300), new(-600,-300), 30, 6, null, s);
        for (int i = 0; i < 7; i++)
        {
            var route = planner.Plan(q, default);
            Assert.Equal(0, OrthosArenaGuard.Inspect(s, q.Position, route).Value.GeometryFailures);
            if (route.Kind == EncounterRouteKind.Ready && route.PredictedHits == 0 && route.Points.Length > 1)
            {
                var end = route.Points[^1].Position;
                Assert.True(end.X < -605);
                Assert.True(Vector2.Distance(q.Goal, end) <= 18.5f);
                return;
            }
            q = q with { Now = q.Now.AddMilliseconds(100) };
        }
        Assert.Fail("No safe Thermal Divide route");
    }

    [Theory]
    [InlineData(0f)]
    [InlineData(1.5707963f)]
    public void Thermal_divide_matches_only_the_live_cast_and_preserves_impact_time(float angle)
    {
        var shape = new AOEShapeRect(40, 4);
        var rot = new Angle(angle);
        var origin = Center - rot.ToDirection() * 20;
        var at = Now.AddSeconds(3);
        var zone = shape.Distance(origin, rot);
        var cast = new GenericAOEs.AOEInstance(shape, origin, rot, at, shapeDistance: zone, singleImpact: true);
        var other = new EncounterHazard(shape.Distance(origin, rot), at, EncounterHazardKind.Impact);
        var raw = Raw(true, other, new(zone, at, EncounterHazardKind.Impact));
        var s = OrthosArenaGuard.ProtectExcalibur(raw, null);
        var result = OrthosArenaGuard.BufferThermalDivide(s, cast);
        var buffered = result.Hazards[1];
        Assert.Equal(other, result.Hazards[0]);
        Assert.Equal(at, buffered.Activation);
        Assert.Equal(EncounterHazardKind.Impact, buffered.Kind);
        Assert.Same(zone, raw.Hazards[1].Shape);
        Assert.Same(buffered.Shape, OrthosArenaGuard.BufferThermalDivide(s, cast).Hazards[1].Shape);
        foreach (int side in new[] { -1, 1 })
        {
            WDir normal = rot.ToDirection().OrthoL() * side;
            Assert.False(zone.Contains(Center + normal * 4.9f));
            Assert.True(buffered.Shape.Contains(Center + normal * 4.9f));
            Assert.False(buffered.Shape.Contains(Center + normal * 5.1f));
        }
    }
}
