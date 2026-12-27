using BossMod;
using BossMod.Endwalker.DeepDungeon.EurekaOrthos.DD80ProtoKaliya;
using DeepDungeon.Fsd.Dalamud.Coord;
using MasterPlayer.MechanicRuntime;
using System.Numerics;
using Xunit;

namespace FsdInteractionChecks;

public class ProtoKaliyaTests
{
    private static readonly WPos Center = new(-600, -300);
    private static readonly DateTime Now = DateTime.UnixEpoch;

    private static EncounterPlanningSnapshot Snapshot(ArenaBounds arena) =>
        new(1106, 1, 15640, Now, new(-600, 0, -300), 5f, true, false, Center, arena, [], [], [], []);

    private static EncounterPlanningSnapshot Protected() =>
        OrthosArenaGuard.Protect(Snapshot(DD80ProtoKaliya.DonutArena), false);

    [Fact]
    public void Only_live_EO80_with_barofield_gets_buffered_terrain()
    {
        var circle = Snapshot(new ArenaBoundsCircle(20));
        var active = Snapshot(DD80ProtoKaliya.DonutArena);
        var guarded = Protected();
        Assert.Same(circle, OrthosArenaGuard.Protect(circle, false));
        Assert.Same(guarded.Arena, OrthosArenaGuard.Protect(circle, true).Arena);
        Assert.Same(guarded.Arena, Protected().Arena);
        Assert.Same(DD80ProtoKaliya.DonutArena, active.Arena);
        Assert.True(active.Arena.Contains(new WDir(5.07f, 0)));
        Assert.False(guarded.Arena.Contains(new WDir(5.07f, 0)));
        Assert.False(guarded.Arena.Contains(new WDir(0, 6.4f)));
        Assert.True(guarded.Arena.Contains(new WDir(0, 6.5f)));
        Assert.True(guarded.Arena.Contains(guarded.Arena.ClampToBounds(new WDir(0, 5))));
        Assert.False(guarded.Arena.Contains(new WDir(0, 19.9f)));
        foreach (var other in new[] { active with { BossDead = true }, active with { BossOID = 15641 }, active with { Territory = 1105 } })
            Assert.Same(other, OrthosArenaGuard.Protect(other, true));
    }

    [Theory]
    [InlineData(-592.79315f, -295.76178f, -607.5f, -294f, 5.066f)] // 1765
    [InlineData(-595.79034f, -296.4206f, -593.5f, -303.5f, 5.107f)] // 3453
    [InlineData(-595.04767f, -298.02365f, -595f, -303.5f, 4.968f)] // 3455
    public void Reject_recorded_chords_in_route_and_live_command(float x, float z, float tx, float tz, float radius)
    {
        var snapshot = Protected();
        Vector2 start = new(x, z), end = new(tx, tz);
        var route = new EncounterRoute(1, Now, EncounterRouteKind.Ready,
            [new(start, 0), new(end, 1), new(end, 2)], 0, 0f, 0, "auto-sipp-search");
        var report = OrthosArenaGuard.Inspect(snapshot, start, route).Value;
        Assert.Equal(1, report.GeometryFailures);
        Assert.InRange(report.MinCenterDistance, radius - 0.01f, radius + 0.01f);
        Assert.False(OrthosArenaGuard.Allows(snapshot, start, new(NavigationCommandKind.Move, end)));
        Assert.False(OrthosArenaGuard.Allows(snapshot, start, new(NavigationCommandKind.Wait, start, end)));
        Assert.True(OrthosArenaGuard.Allows(null, start, new(NavigationCommandKind.Move, end)));
    }

    [Fact]
    public void Validate_every_leg_and_shortcut_even_if_endpoints_are_clear()
    {
        Vector2 a = new(-592, -300), b = new(-592, -292), c = new(-608, -292), d = new(-608, -300);
        var route = new EncounterRoute(1, Now, EncounterRouteKind.Ready,
            [new(a, 0), new(b, 1), new(c, 2), new(d, 3)], 0, 0f, 0, "detour");
        var report = OrthosArenaGuard.Inspect(Protected(), a, route).Value;
        Assert.Equal(0, report.GeometryFailures);
        Assert.Equal(3f, report.MinHoleClearance);
        Assert.False(OrthosArenaGuard.Allows(Protected(), a, new(NavigationCommandKind.Move, d)));
        Assert.False(OrthosArenaGuard.Allows(Protected(), a, new(NavigationCommandKind.Move, new(-580, -300))));
        Assert.True(OrthosArenaGuard.Allows(Protected(), new(-580, -300), new(NavigationCommandKind.Move, a)));
        var bad = route with { Points = [new(a, 0), new(b, 1), new(d, 2)] };
        Assert.Equal(1, OrthosArenaGuard.Inspect(Protected(), a, bad).Value.GeometryFailures);
    }

    [Theory]
    [InlineData(5.33f)]
    [InlineData(6.47f)]
    [InlineData(19.54f)]
    public void Reentry_reaches_walkable_grid_even_if_follower_stops_early(float radius)
    {
        var snapshot = Protected();
        var planner = new NavigationPlanner();
        var q = new NavigationRequest(Now, new(-600 + radius, -300), new(-600, -300), 30f, 18.6f, null, snapshot);
        var route = OrthosArenaGuard.ResolveReentry(q, planner.Plan(q, default), planner.CurrentTerrain);
        Assert.Equal("terrain-reentry", route.Reason);
        var obs = new NavigationObservation(q.Position, default, Now, NavigationMotion.Instant);
        var follower = new NavigationFollower();
        follower.Adopt(route);
        var move = follower.Step(obs);
        Assert.Equal(NavigationCommandKind.Move, move.Kind);
        Assert.True(OrthosArenaGuard.Allows(snapshot, q.Position, move));
        Vector2 arrived = move.Target + Vector2.Normalize(q.Position - move.Target) * 0.099f;
        q = q with { Position = arrived, Now = Now.AddMilliseconds(110) };
        Assert.NotEqual("terrain-reentry", planner.Plan(q, default).Reason);
    }

    [Theory]
    [InlineData(-592.79315f, -295.76178f, 18.6f, 60f)]
    [InlineData(-595.79034f, -296.4206f, 6f, 45f)]
    [InlineData(-595.04767f, -298.02365f, 6f, 45f)]
    [InlineData(-595.04767f, -298.02365f, 16.8f, 45f)]
    public void Real_planner_escapes_inward_buffer_and_avoids_cross_and_cone(float x, float z, float speed, float angle)
    {
        // Representative casts. The log stores the signed distance but not each cast rotation.
        var cast = Now.AddSeconds(2.5);
        var snapshot = Protected() with
        {
            Hazards = [
                new(new SDCross(new(-577, -300), default, 43, 2.5f), cast, EncounterHazardKind.Persistent),
                new(new SDCross(new(-600, -323), default, 43, 2.5f), cast, EncounterHazardKind.Persistent),
                new(new SDCone(Center, 25.5f, new(angle * MathF.PI / 180), new(MathF.PI / 3)), Now.AddSeconds(5.25), EncounterHazardKind.Impact)
            ]
        };
        var planner = new NavigationPlanner();
        var q = new NavigationRequest(Now, new(x, z), new(-600, -300), 30f, speed, null, snapshot);
        var route = planner.Plan(q, default);
        if (route.Reason == "terrain-reentry")
        {
            route = OrthosArenaGuard.ResolveReentry(q, route, planner.CurrentTerrain);
            Assert.Equal(0, OrthosArenaGuard.Inspect(snapshot, q.Position, route).Value.GeometryFailures);
            Assert.True(Vector2.Distance(route.Points[^1].Position, q.Goal) >= 6.5f);
            q = q with { Position = route.Points[^1].Position, Now = Now.AddSeconds(route.Points[^1].Seconds) };
            route = planner.Plan(q, default);
        }
        // On a cold JIT the planner may spend its 15 ms budget on an escape step.
        // Check that step too, then let the same planner refine it as on subsequent ticks.
        for (int tick = 0; tick < 6 && route.PredictedHits > 0; ++tick)
        {
            Assert.Equal(0, OrthosArenaGuard.Inspect(snapshot, q.Position, route).Value.GeometryFailures);
            q = q with { Now = q.Now.AddMilliseconds(100) };
            route = planner.Plan(q, default);
        }
        Assert.NotEqual("terrain-reentry", route.Reason);
        Assert.Equal(EncounterRouteKind.Ready, route.Kind);
        Assert.True(route.Points.Length > 1, route.Reason);
        var report = OrthosArenaGuard.Inspect(snapshot, q.Position, route).Value;
        Assert.Equal(0, report.GeometryFailures);
        Assert.True(report.MinCenterDistance > 6f);
        Assert.Equal(0, route.PredictedHits);
        var observation = new NavigationObservation(q.Position, default, q.Now, NavigationMotion.Instant);
        var follower = new NavigationFollower();
        follower.Adopt(route);
        var command = follower.Step(observation);
        Assert.True(OrthosArenaGuard.Allows(snapshot, q.Position, command));
        Assert.True(NavigationPlanner.CanStart(route, observation, command, snapshot, planner.CurrentTerrain, speed, 0.1, snapshot));
        Assert.True(Vector2.Distance(q.Position, route.Points[^1].Position) > 1f, route.Reason);
    }
}
