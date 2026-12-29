using BossMod;
using DeepDungeon.Fsd.Dalamud.Coord;
using MasterPlayer.MechanicRuntime;
using System.Numerics;
using Xunit;

namespace FsdInteractionChecks;

public class Pt99ArenaTests
{
    private static readonly DateTime Now = DateTime.UnixEpoch;
    private static readonly WPos Center = new(-600, -300);
    private static readonly Vector2 C = new(-600, -300);
    private static readonly EncounterHazard Blast = new(new SDCircle(new WPos(-600.0305f, -300.00763f), 8),
        Now.AddSeconds(5.18), EncounterHazardKind.Persistent);

    private static EncounterPlanningSnapshot Raw(params EncounterHazard[] hazards) =>
        new(1290, 42, 18666, Now, new(-600, 0, -330), 28.5f, true, false, Center,
            new ArenaBoundsCustom([new BossMod.Rectangle(Center, 20, 15)], AdjustForHitboxOutwards: true), hazards, [], [], []);

    private static EncounterHazard Spike(int i) => new(new SDCircle(
        new WPos(-600 + 7 * MathF.Sin(i * MathF.PI / 6), -300 - 7 * MathF.Cos(i * MathF.PI / 6)), 3),
        Now.AddSeconds(3), EncounterHazardKind.Persistent);

    [Theory]
    [InlineData(18666, -315.0f)]
    [InlineData(18667, -315.4f)]
    public void Inset_applies_to_move_reentry_and_correction(uint oid, float z)
    {
        var s = new Pt99ArenaGuard().Protect(Raw() with { BossOID = oid });
        var edge = new Vector2(-600, z);
        Assert.False(Pt99ArenaGuard.Allows(s, C, new(NavigationCommandKind.Move, edge)));
        Assert.False(Pt99ArenaGuard.Allows(s, C, new(NavigationCommandKind.Wait, C, edge)));
        Assert.True(Pt99ArenaGuard.Allows(s, edge, new(NavigationCommandKind.Move, C)));
        Assert.Equal(-314, Pt99ArenaGuard.ClampGoal(s, new(-600, 0, -314.9819f)).Z);
        Assert.False(s.Arena.Contains(new WDir(19.01f, 0)));
        Assert.False(s.Arena.Contains(new WDir(0, 14.01f)));
        // Edge pool interiors from EminentGriefPuddles, including light3/dark3.
        foreach (var p in new WDir[] { new(18.5f, 7.5f), new(-18.5f,-7.5f), new(-4.5f,12.5f), new(4.5f,-12.5f) })
            Assert.True(s.Arena.Contains(p));
    }

    [Fact]
    public void A_five_centimeter_overrun_reenters_beyond_follower_tolerance()
    {
        var s = new Pt99ArenaGuard().Protect(Raw());
        var p = new Vector2(-619.05f, -307.5f);
        var q = new NavigationRequest(Now, p, C, 40, 6, null, s);
        var route = Assert.IsType<EncounterRoute>(Pt99ArenaGuard.Escape(q));
        var follower = new NavigationFollower();
        follower.Adopt(route);
        var cmd = follower.Step(new NavigationObservation(p, default, Now, new(20)));
        Assert.Equal(NavigationCommandKind.Move, cmd.Kind);
        Assert.True(Pt99ArenaGuard.Allows(s, p, cmd));
        Assert.InRange(cmd.Target.X, -618.7f, -618.5f);
        Assert.Equal(p.Y, cmd.Target.Y);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Pull_preempts_in_range_hit_hold_even_with_color_preference(bool color)
    {
        var p = new Vector2(-603.5f, -296.5f);
        var pool = new ArenaBoundsCustom([new BossMod.Rectangle(default, 1, 1)]);
        var preference = new EncounterHazard(new SDInvertedPolygonWithHoles(
            new SDPolygonWithHolesBase(new WPos(p.X, p.Y), pool.Polygon)), Now.AddSeconds(-23), EncounterHazardKind.Persistent);
        var s = new Pt99ArenaGuard().Protect(color ? Raw(Blast, preference) : Raw(Blast));
        var q = new NavigationRequest(Now, p, new(-600, -314), 25, 6, null, s);
        var hold = new EncounterRoute(42, Now, EncounterRouteKind.Ready, [new(p, 0), new(p, 5.59)], 1, 1, 0, "auto-sipp-search-hold");
        Assert.False(Pt99ArenaGuard.CanHold(s, p, hold));
        Assert.Equal(EncounterRouteKind.NoRoute, Pt99ArenaGuard.Validate(q, hold).Kind);
        var escape = Assert.IsType<EncounterRoute>(Pt99ArenaGuard.Escape(q));
        Assert.True(Pt99ArenaGuard.LegalRoute(s, p, escape));
        Assert.Equal(color ? 1 : 0, escape.PredictedHits);
        Assert.True(Vector2.Distance(C, escape.Points[^1].Position) > 10.6f);
        var follower = new NavigationFollower();
        follower.Adopt(escape);
        var observation = new NavigationObservation(p, default, Now, new(20));
        var cmd = follower.Step(observation);
        Assert.Equal(NavigationCommandKind.Move, cmd.Kind);
        Assert.True(Pt99ArenaGuard.Allows(s, p, cmd));
        Assert.Null(Pt99ArenaGuard.Escape(q with { Observation = observation with { PendingDisplacement = true } }));
    }

    [Fact]
    public void Preview_persists_through_cast_end_then_map_and_clear_rebuild_grid()
    {
        var guard = new Pt99ArenaGuard();
        var raw = Raw();
        var before = guard.Protect(raw);
        var open = guard.Protect(Raw(Enumerable.Range(0,12).Select(Spike).ToArray()));
        Assert.NotSame(before.Arena, open.Arena);
        Assert.Same(open.Arena, guard.Protect(raw).Arena);
        var planner = new NavigationPlanner();
        var q = new NavigationRequest(Now, C, new(-600,-311), 1, 6, null, open);
        planner.Plan(q, default);
        var grid = planner.CurrentTerrain;
        for (int i = 0; i < 12; ++i) guard.MapEffect((byte)i, 0x00020001);
        var solid = guard.Protect(raw);
        Assert.NotSame(open.Arena, solid.Arena);
        foreach (var s in new[] { open, solid })
        {
            Assert.False(s.Arena.Contains(new WDir(0, -7)));
            Assert.False(Pt99ArenaGuard.Allows(s, C, new(NavigationCommandKind.Move, q.Goal)));
            Assert.False(Pt99ArenaGuard.Allows(s, C, new(NavigationCommandKind.Move, C, q.Goal)));
            Assert.False(Pt99ArenaGuard.Allows(s, C, new(NavigationCommandKind.Move, new(-600,-307))));
        }
        guard.MapEffect(0, 0x00080004);
        var clear = guard.Protect(raw);
        Assert.NotSame(solid.Arena, clear.Arena);
        Assert.True(Pt99ArenaGuard.Allows(clear, C, new(NavigationCommandKind.Move, q.Goal)));
        planner.Plan(q with { Encounter = clear }, default);
        Assert.NotNull(grid);
        Assert.NotNull(planner.CurrentTerrain);
        Assert.NotSame(grid, planner.CurrentTerrain);
    }

    [Fact]
    public void Last_gap_is_traversable_but_sealed_ring_cannot_be_crossed()
    {
        var guard = new Pt99ArenaGuard();
        var s = guard.Protect(Raw([Blast, .. Enumerable.Range(1,11).Select(Spike)]));
        var q = new NavigationRequest(Now, C, C, 25, 6, null, s);
        var route = Assert.IsType<EncounterRoute>(Pt99ArenaGuard.Escape(q));
        Assert.True(Pt99ArenaGuard.LegalRoute(s, C, route));
        Assert.True(route.Points[^1].Position.Y < -310);
        Assert.Equal(0, route.PredictedHits);
        var sealedRing = guard.Protect(Raw(Blast, Spike(0)));
        var trapped = Assert.IsType<EncounterRoute>(Pt99ArenaGuard.Escape(q with { Encounter = sealedRing }));
        Assert.Equal(EncounterRouteKind.NoRoute, trapped.Kind);
        Assert.Equal("pt99-no-safe-exit-sealed-ring", trapped.Reason);
        Assert.False(Pt99ArenaGuard.LegalRoute(sealedRing, C, route));
        Assert.False(Pt99ArenaGuard.CanHold(sealedRing, C, null));
    }

    [Fact]
    public void Logged_spike_order_allows_exit_before_the_nearby_pair_starts()
    {
        // First movable snapshot at 06:44:28.966. Initial speed 6 m/s, first
        // two helpers at +0.36 and +0.56, nearest pair at +2.19 and +2.32.
        var guard = new Pt99ArenaGuard();
        var p = new Vector2(-603.5f, -296.5f);
        var raw = Raw(Blast);
        int[] order = [10,11,0,1,2,3,4,5,6,7,8,9];
        double[] times = [.36,.56,1.17,1.17,1.17,1.33,2.16,2.16,2.16,2.19,2.32,2.58];
        for (int tick = 0; tick <= 27; ++tick)
        {
            double elapsed = tick * 0.1;
            var s = guard.Protect(raw with { Hazards = [Blast, .. order.Take(times.Count(t => t <= elapsed)).Select(Spike)] });
            var q = new NavigationRequest(Now.AddSeconds(elapsed), p, new(-600, -314), 40, 6, null, s);
            if (Pt99ArenaGuard.NeedsEscape(s, p))
            {
                var route = Assert.IsType<EncounterRoute>(Pt99ArenaGuard.Escape(q));
                Assert.True(Pt99ArenaGuard.LegalRoute(s, p, route));
                Assert.Equal(0, route.PredictedHits);
                var step = route.Points[1].Position - p;
                p += Vector2.Normalize(step) * Math.Min(step.Length(), 0.6f);
            }
            if (tick >= 11)
            {
                Assert.True(Vector2.Distance(p, C) >= 10.6f);
                Assert.True(s.Arena.Contains(new WDir(p.X - C.X, p.Y - C.Y)));
                Assert.False(Pt99ArenaGuard.Allows(s, p, new(NavigationCommandKind.Move, C)));
            }
        }
    }

    [Fact]
    public void A_glancing_chord_and_a_correction_cutting_through_a_spike_are_rejected()
    {
        var s = new Pt99ArenaGuard().Protect(Raw(Spike(0)));
        var from = C + new Vector2(-4, -10.3499f);
        var to = C + new Vector2(4, -10.3499f);
        Assert.False(Pt99ArenaGuard.Allows(s, from, new(NavigationCommandKind.Move, to)));
        var stand = C + new Vector2(0,-12);
        Assert.False(Pt99ArenaGuard.Allows(s, stand, new(NavigationCommandKind.Move, to, from)));
        Assert.True(Pt99ArenaGuard.Allows(s, C + new Vector2(0,-7), new(NavigationCommandKind.Move, stand)));
    }

    [Fact]
    public void Result_transfer_and_other_encounters_are_unrestricted()
    {
        var guard = new Pt99ArenaGuard();
        var live = guard.Protect(Raw(Blast));
        foreach (var s in new[] { live with { BossDead = true }, Raw() with { Territory = 1108 }, Raw() with { BossOID = 15612 } })
        {
            Assert.Same(s, guard.Protect(s));
            Assert.False(Pt99ArenaGuard.Active(s));
            Assert.True(Pt99ArenaGuard.Allows(s, C, new(NavigationCommandKind.Move, new(-600,-335))));
        }
    }
}
