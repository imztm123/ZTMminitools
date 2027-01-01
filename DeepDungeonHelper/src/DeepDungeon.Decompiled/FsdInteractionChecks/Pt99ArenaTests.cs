using BossMod;
using BossMod.Endwalker.DeepDungeon.PilgrimsTraverse.DD99EminentGrief;
using System.Runtime.CompilerServices;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Dalamud.Coord;
using DeepDungeon.Fsd.Dalamud.Runtime.Combat;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using DeepDungeon.Fsd.Runtime;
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
    public void Twelve_telegraphs_do_not_form_a_wall_before_their_deadlines()
    {
        var guard = new Pt99ArenaGuard();
        var previews = Enumerable.Range(0,12).Select(i => Spike(i) with { Activation = Now.AddSeconds(2.95) }).ToArray();
        var raw = Raw([Blast, .. previews]);
        var p = C;
        for (int tick = 0; tick < 24 && Vector2.Distance(p,C) < 10.6f; ++tick)
        {
            var now = Now.AddMilliseconds(100*tick);
            var s = guard.Protect(raw with { CapturedAt = now });
            var q = new NavigationRequest(now,p,C,30,6,null,s);
            var route = Assert.IsType<EncounterRoute>(Pt99ArenaGuard.Escape(q));
            Assert.Equal(EncounterRouteKind.Ready, route.Kind);
            Assert.Equal(0,route.PredictedHits);
            Assert.True(Pt99ArenaGuard.LegalRoute(s,p,route));
            var follower = new NavigationFollower();
            follower.Adopt(route);
            var cmd = follower.Step(new NavigationObservation(p,default,now,new(20)));
            Assert.Equal(NavigationCommandKind.Move, cmd.Kind);
            Assert.True(Pt99ArenaGuard.Allows(s,p,cmd,route,now,6));
            if (tick == 0)
            {
                Assert.False(Pt99ArenaGuard.Allows(s,p,cmd)); // no general permission
                Assert.False(Pt99ArenaGuard.Allows(s,p,cmd,route,now,2));
                Assert.False(Pt99ArenaGuard.Allows(s,p,cmd,route,now.AddSeconds(1.5),6));
                Assert.False(Pt99ArenaGuard.Allows(s,p,cmd with { Correction = C + new Vector2(0,-7) },route,now,6));
            }
            p += Vector2.Normalize(cmd.Target - p)*0.6f;
        }
        Assert.True(Vector2.Distance(C,p) >= 10.6f);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    [InlineData(11)]
    public void Only_the_last_preview_is_crossable_and_an_early_pillar_cancels_the_command(int last)
    {
        var guard = new Pt99ArenaGuard();
        guard.Protect(Raw());
        for (int i = 0; i < 12; i++)
            if (i != last) guard.MapEffect((byte)i,0x00020001);
        var s = guard.Protect(Raw(Blast,Spike(last)));
        var q = new NavigationRequest(Now,C,C,30,6,null,s);
        var route = Assert.IsType<EncounterRoute>(Pt99ArenaGuard.Escape(q));
        Assert.Equal(EncounterRouteKind.Ready,route.Kind);
        var cmd = new NavigationCommand(NavigationCommandKind.Move,route.Points[^1].Position);
        Assert.True(Pt99ArenaGuard.Allows(s,C,cmd,route,Now,6));
        guard.MapEffect((byte)last,0x00020001);
        var closed = guard.Protect(Raw(Blast));
        Assert.False(Pt99ArenaGuard.Allows(closed,C,cmd,route,Now,6));
        Assert.Equal(EncounterRouteKind.NoRoute,Pt99ArenaGuard.Escape(q with { Encounter = closed })!.Kind);
    }

    [Theory]
    [InlineData(0, 0, 6f, 1.1)]
    [InlineData(0, 0, 18.6f, 2)]
    [InlineData(0, 0, 3f, 2.95)]
    public void No_blind_exit_if_timing_requires_a_speed_boost_or_cannot_be_met(float x, float z, float speed, double seconds)
    {
        var hazards = Enumerable.Range(0,12).Select(i => Spike(i) with { Activation = Now.AddSeconds(seconds) });
        var s = new Pt99ArenaGuard().Protect(Raw([Blast,..hazards]));
        var q = new NavigationRequest(Now,C+new Vector2(x,z),C,30,speed,null,s);
        Assert.Equal(EncounterRouteKind.NoRoute,Pt99ArenaGuard.Escape(q)!.Kind);
    }

    [Fact]
    public void A_stale_stop_hint_cannot_lock_the_next_pull_but_live_chains_still_hold()
    {
        var hints = new AIHints();
        hints.AddSpecialMode(AIHints.SpecialMode.NoMovement,Now.AddSeconds(-12));
        Pt99ArenaGuard.OrderHints(hints,Now,true,null);
        Assert.Equal(ExecutionRestrictions.Movement,MechanicExecutionState.FromHints(hints,Now));
        Pt99ArenaGuard.OrderHints(hints,Now,false,null);
        Assert.Equal(ExecutionRestrictions.None,MechanicExecutionState.FromHints(hints,Now));
        hints.AddSpecialMode(AIHints.SpecialMode.NoMovement,Now.AddSeconds(-2));
        Pt99ArenaGuard.OrderHints(hints,Now,false,null);
        Assert.Equal(ExecutionRestrictions.Movement,MechanicExecutionState.FromHints(hints,Now));
        hints.Clear();
        Pt99ArenaGuard.OrderHints(hints,Now,true,null);
        Assert.Equal(ExecutionRestrictions.Movement,MechanicExecutionState.FromHints(hints,Now));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Blade_resolves_during_stop_get_to_safe_lane_before_chains(bool sides)
    {
        var hints = new AIHints();
        var p = C + new Vector2(sides ? 11 : 3.5f,-3.5f);
        var pool = new ArenaBoundsCustom([new BossMod.Rectangle(default,1.4f,1.4f)]);
        var preference = new SDInvertedPolygonWithHoles(new SDPolygonWithHolesBase(new WPos(p.X,p.Y),pool.Polygon));
        hints.AddForbiddenZone(preference);
        var stop = Now.AddSeconds(3);
        hints.AddSpecialMode(AIHints.SpecialMode.NoMovement,stop);
        foreach (float dx in sides ? new float[]{-15,15} : new float[]{0})
            hints.AddForbiddenZone(new SDRect(new WPos(-600+dx,-315), default(Angle),30,0,7.5f),Now.AddSeconds(6));
        Pt99ArenaGuard.OrderHints(hints,Now,false,preference);
        Assert.Equal(stop,hints.ImminentSpecialMode.Item2);
        Assert.All(hints.ForbiddenZones, z => Assert.Equal(stop.AddMilliseconds(-450),z.activation));
        Assert.Equal(sides ? 2 : 1,hints.ForbiddenZones.Count);
        var zones = hints.ForbiddenZones.Select(z => new EncounterHazard(z.shapeDistance,z.activation,EncounterHazardKind.Persistent)).ToArray();
        var state = new EncounterHintState([],default,AIHints.SpecialMode.NoMovement,stop,default,
            false,0,0,0,0,0,false,default);
        var s = new Pt99ArenaGuard().Protect(Raw(zones) with { Hints=state });
        var planner = new NavigationPlanner();
        // A cold planner may return a short escape step before it has a full
        // path. Follow the actual 100ms commands all the way up to the lock.
        for (int tick=0; tick<29; tick++)
        {
            var at = Now.AddMilliseconds(tick*100);
            Assert.False(state.HoldMovement(at));
            var route = planner.Plan(new NavigationRequest(at,p,C,30,6,null,s),default);
            Assert.Equal(EncounterRouteKind.Ready,route.Kind);
            var follower = new NavigationFollower();
            follower.Adopt(route);
            var cmd = follower.Step(new NavigationObservation(p,default,at,new(20)));
            Assert.True(Pt99ArenaGuard.Allows(s,p,cmd));
            if (cmd.Kind == NavigationCommandKind.Move)
            {
                var step = cmd.Target - p;
                if (step.LengthSquared() > 0) p += Vector2.Normalize(step)*Math.Min(step.Length(),0.6f);
            }
            if (tick >= 24)
                Assert.All(zones,z => Assert.True(z.Shape.Distance(new WPos(p.X,p.Y)) >= 0.55f));
        }
        Assert.True(state.HoldMovement(Now.AddSeconds(2.9)));
    }

    [Fact]
    public void Required_drain_timed_bait_and_normal_colour_after_dodge_are_preserved()
    {
        var pool = new ArenaBoundsCustom([new BossMod.Rectangle(default,1,1)]);
        var colour = new SDInvertedPolygonWithHoles(new SDPolygonWithHolesBase(Center,pool.Polygon));
        var bait = new SDInvertedPolygonWithHoles(new SDPolygonWithHolesBase(Center,pool.Polygon));
        var hints = new AIHints();
        hints.AddForbiddenZone(colour);
        Pt99ArenaGuard.OrderHints(hints,Now,false,colour);
        Assert.Single(hints.ForbiddenZones);
        hints.AddForbiddenZone(bait);
        hints.AddForbiddenZone(new SDCircle(Center,6),Now.AddSeconds(2));
        hints.TemporaryObstacles.Add(new SDCircle(Center,1));
        Pt99ArenaGuard.OrderHints(hints,Now,false,colour);
        Assert.Equal(3,hints.ForbiddenZones.Count);
        hints.TemporaryObstacles.Clear();
        Pt99ArenaGuard.OrderHints(hints,Now,false,colour);
        Assert.Equal(2,hints.ForbiddenZones.Count);
        Assert.Same(bait,hints.ForbiddenZones[0].shapeDistance);
        hints.AddForbiddenZone(colour,Now.AddSeconds(3));
        Pt99ArenaGuard.OrderHints(hints,Now,false,colour);
        Assert.Equal(3,hints.ForbiddenZones.Count);
    }

    [Fact]
    public void Shipped_light_and_dark_component_defers_the_real_optional_puddle_only_during_danger()
    {
        BossMod.Service.Config._nodes.TryAdd(typeof(BossModuleConfig), new BossModuleConfig());
        BossMod.Service.Config._nodes.TryAdd(typeof(ColorConfig), new ColorConfig());
        var module = (DD99EminentGrief)RuntimeHelpers.GetUninitializedObject(typeof(DD99EminentGrief));
        var player = (Actor)RuntimeHelpers.GetUninitializedObject(typeof(Actor));
        player.Statuses = new ActorStatus[Actor.NumStatuses];
        typeof(BossModule).GetField("Arena")!.SetValue(module, new MiniArena(Center,new ArenaBoundsRect(20,15)));
        var lightType = typeof(DD99EminentGrief).Assembly.GetType(typeof(DD99EminentGrief).Namespace + ".LightAndDark", true)!;
        var light = (BossComponent)Activator.CreateInstance(lightType,module)!;
        typeof(BossModule).GetField("Components")!.SetValue(module, new List<BossComponent>{ light });
        lightType.GetMethod("AddAOE")!.Invoke(light,null);
        var hints = new AIHints();
        light.AddAIHints(0,player,default,hints);
        var original = Assert.Single(hints.ForbiddenZones).shapeDistance;
        hints.AddForbiddenZone(new SDRect(new WPos(-600,-315), default(Angle),30,0,7.5f), Now.AddSeconds(4));
        Pt99ArenaGuard.OrderHints(hints,module,player,Now);
        Assert.IsType<SDRect>(Assert.Single(hints.ForbiddenZones).shapeDistance);
        hints.Clear();
        light.AddAIHints(0,player,default,hints);
        Pt99ArenaGuard.OrderHints(hints,module,player,Now.AddSeconds(5));
        Assert.Same(original,Assert.Single(hints.ForbiddenZones).shapeDistance);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void Escape_all_spawn_orientations_from_offset_landings(int direction)
    {
        // Rotate the logged spawn order around the arena and test either spin.
        double[] times = [.36,.56,1.17,1.17,1.17,1.33,2.16,2.16,2.16,2.19,2.32,2.58];
        for (int first=0; first<12; ++first)
        foreach (var start in new[] { C, C + new Vector2(-3.5f,3.5f), C + new Vector2(3.5f,-3.5f) })
        {
            var guard = new Pt99ArenaGuard();
            var p = start;
            for (int tick=0; tick<32 && Vector2.Distance(C,p)<10.6f; ++tick)
            {
                var now = Now.AddMilliseconds(tick*100);
                var pending = new List<EncounterHazard>{Blast};
                for (int j=0; j<12; ++j)
                {
                    if (tick * 0.1 < times[j]) continue;
                    int index = (first+12+direction*j) % 12;
                    var deadline = Now.AddSeconds(times[j]+3);
                    if (deadline <= now) guard.MapEffect((byte)index,0x00020001);
                    else pending.Add(Spike(index) with {Activation=deadline});
                }
                var s = guard.Protect(Raw([..pending]) with { CapturedAt=now });
                var q = new NavigationRequest(now,p,C,30,6,null,s);
                var route = Assert.IsType<EncounterRoute>(Pt99ArenaGuard.Escape(q));
                Assert.True(route.Kind == EncounterRouteKind.Ready && route.PredictedHits == 0,
                    $"t={tick} first={first} spin={direction} start={start} pos={p} route={route.Reason} next={route.Points.LastOrDefault().Position}");
                var cmd = new NavigationCommand(NavigationCommandKind.Move,route.Points[1].Position);
                Assert.True(Pt99ArenaGuard.Allows(s,p,cmd,route,now,6));
                var step = cmd.Target-p;
                p += Vector2.Normalize(step)*Math.Min(step.Length(),0.6f);
            }
            Assert.True(Vector2.Distance(C,p)>=10.6f,$"first={first} spin={direction} start={start} end={p}");
        }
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

    [Fact]
    public void Ready_but_unengaged_opening_uses_a_real_route_then_yields()
    {
        var s=new Pt99ArenaGuard().Protect(Raw());
        var p=new Vector3(-599.948f,0,-289.113f);
        var open=new BossOpening();
        (Vector3 Position,float Radius)? goal=null;
        for(int i=0;i<=10;i++) goal=open.Step(s,p,Now.AddMilliseconds(200*i),true,false);
        Assert.True(goal.HasValue);
        var g=goal.Value;
        var from=new Vector2(p.X,p.Z);
        var route=new NavigationPlanner().Plan(new NavigationRequest(Now,from,new(g.Position.X,g.Position.Z),g.Radius,6,null,s),default);
        var follower=new NavigationFollower();
        follower.Adopt(route);
        var cmd=follower.Step(new NavigationObservation(from,default,Now,new(20)));
        Assert.Equal(NavigationCommandKind.Move,cmd.Kind);
        Assert.True(Pt99ArenaGuard.Allows(s,from,cmd));
        Assert.Null(open.Step(s with { Hazards=[Blast] },p,Now.AddSeconds(2.1),true,false));
        Assert.Null(open.Step(s,p,Now.AddSeconds(2.2),false,false));
        for(int i=0;i<40;i++) Assert.Null(open.Step(s,p,Now.AddSeconds(3+i*.2),true,i==0));
        Assert.False(open.Exhausted);
    }

    [Fact]
    public void Ordinary_boss_uses_hitbox_adjusted_distance_only_before_pull()
    {
        var s=Raw() with { Territory=1, BossOID=99, BossPosition=new(-600,0,-300), BossRadius=4.5f };
        var open=new BossOpening();
        var p=new Vector3(-600,0,-276);
        for(int i=0;i<10;i++) Assert.Null(open.Step(s,p,Now.AddMilliseconds(200*i),true,false));
        Assert.Equal(16.5f,open.Step(s,p,Now.AddSeconds(2),true,false)!.Value.Radius);
        Assert.Null(open.Step(s,p,Now.AddSeconds(2.2),true,true));
        Assert.Null(open.Step(s with { BossDead=true },p,Now.AddSeconds(2.4),true,false));
    }
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Oversized_openings_are_inside_the_walkable_arena(bool palaceOfSin)
    {
        var type=typeof(BossMod.Endwalker.DeepDungeon.PilgrimsTraverse.DD30ForgivenTreachery.DD30ForgivenTreachery);
        var build=type.GetMethod("BuildArena",System.Reflection.BindingFlags.Static|System.Reflection.BindingFlags.NonPublic)!;
        var (center,bounds)=((WPos,ArenaBoundsCustom))build.Invoke(null,null)!;
        var s=Raw() with { Territory=1, BossOID=palaceOfSin ? 0x4609u : 0x3D9Au,
            BossPosition=new(-300,0,palaceOfSin ? -300 : -332), BossRadius=palaceOfSin ? 14 : 19,
            ArenaCenter=palaceOfSin ? center : new WPos(-300,-300),
            Arena=palaceOfSin ? bounds : new ArenaBoundsSquare(19.5f) };
        var opening=new BossOpening();
        var p=new Vector3(-300,0,palaceOfSin ? -274 : -290);
        (Vector3 Position,float Radius)? goal=null;
        for(int i=0;i<=20;i++) goal=opening.Step(s,p,Now.AddMilliseconds(200*i),true,false);
        Assert.True(goal.HasValue);
        var v=goal.Value.Position;
        Assert.True(s.Arena.Contains(new WPos(v.X,v.Z)-s.ArenaCenter));
        Assert.True(Vector3.Distance(v,p) > goal.Value.Radius);
        Assert.True(Vector3.Distance(v,s.BossPosition)>s.BossRadius);
    }

    [Fact]
    public void Opening_cannot_override_no_movement_or_hold_fire()
    {
        var h=new EncounterHintState([],default,AIHints.SpecialMode.NoMovement,Now,Now.AddMinutes(1),
            false,0,0,0,0,0,false,default);
        var s=Raw() with { Hints=h };
        var opening=new BossOpening();
        for(int i=0;i<100;i++)
        {
            if(i==50) s=s with { Hints=h with { ModeFinish=Now, HasTargetDirective=true } };
            Assert.Null(opening.Step(s,new(-600,0,-289),Now.AddMilliseconds(i*200),true,false));
        }
        Assert.False(opening.Exhausted);
    }

#nullable enable annotations
    private sealed class OpeningProbe : INativeBoundary
    {
        public BossNavigationTarget? Target;
        public int Cancellations;
        public float EncounterAttackRange => 25;
        public BossNavigationTarget? SelectEncounterTarget(EncounterPlanningSnapshot snapshot) => Target;
        public void CancelMovement() => ++Cancellations;
        public SiteSearchBoundary? Search => null;
        public NavResult Execute(IClaimVerb? verb) => throw new NotSupportedException();
        public NavOutcome Navigate(Vector3 dest,float radius) => throw new NotSupportedException();
        public bool IsChestAccepted(ChestInteractionAttempt attempt, FloorObjectEvidenceSnapshot? evidence,out ChestLifecycleSnapshot snapshot) => throw new NotSupportedException();
        public bool IsChestTargetMissing(ChestInteractionAttempt attempt, FloorObjectEvidenceSnapshot? evidence) => throw new NotSupportedException();
        public bool TryChestInteract(ChestInteractionAttempt attempt,FloorObjectEvidenceSnapshot evidence,out ChestLifecycleSnapshot snapshot,out bool retry) => throw new NotSupportedException();
        public float ChestOpenTimeoutSeconds(ChestInteractionTarget waypoint) => throw new NotSupportedException();
        public EnemyChaseTarget? ChaseTarget(Vector3 position,bool allowNewTargets) => throw new NotSupportedException();
    }

    [Fact]
    public void Opening_claim_invalidates_the_old_plan_on_start_and_real_combat_even_with_the_same_encounter_id()
    {
        var s=new Pt99ArenaGuard().Protect(Raw());
        var op=new EngageBossOp(s.EncounterId);
        var actor=new OpeningProbe();
        var opening=new BossOpening();
        var rotation=new BossStartWatch();
        var pos=new Vector3(-599.948f,0,-289.113f);
        var facts=default(FloorFacts) with { Floor=99,PlayerPosition=pos };
        var reach=CombatReach.Measure(pos,s.BossPosition,s.BossRadius,25);
        Assert.True(reach.CanPrepare(false,false,false,false,false,true));
        for(int i=0;i<15;i++)
        {
            var now=Now.AddMilliseconds(i*200);
            if(rotation.SampleDue(s.EncounterId,i*200)) Assert.False(rotation.Retry(i*200,FsdRotationState.On));
            actor.Target=new(s.BossPosition,s.BossRadius,opening.Step(s,pos,now,true,false));
            op.Observe(s with { CapturedAt=now });
            op.Tick(facts,actor,now,default);
            var goal=Assert.IsType<GoToVerb>(op.Claim.Verb);
            Assert.Equal(i<10 ? 53.5f : 1.5f,goal.Radius);
            Assert.Equal(i<10 ? 0 : 1,actor.Cancellations);
        }
        // Even a stale selector must yield on the first frame with combat facts.
        op.Tick(facts with { InCombat=true },actor,Now.AddSeconds(3),default);
        Assert.Equal(2,actor.Cancellations);
        Assert.Equal(53.5f,Assert.IsType<GoToVerb>(op.Claim.Verb).Radius);
    }

    [Fact]
    public void Melee_must_reach_real_range_before_preparing_and_a_new_identity_resets_the_watch()
    {
        var s=new Pt99ArenaGuard().Protect(Raw());
        var p=new Vector3(-599.948f,0,-289.113f);
        var open=new BossOpening();
        var melee=open.Step(s,p,Now,false,false,3);
        Assert.True(melee.HasValue);
        Assert.True(Vector3.Distance(p,melee.Value.Position)>melee.Value.Radius);
        Assert.Null(open.Step(s,p,Now,false,false,25));
        for(int i=1;i<=65;i++) open.Step(s,p,Now.AddMilliseconds(i*200),true,false);
        Assert.True(open.Exhausted);
        Assert.Null(open.Step(s with { EncounterId=43 },p,Now.AddSeconds(14),true,false));
        Assert.False(open.Exhausted);
    }

    [Theory]
    [InlineData(6f,-593.01135f)]
    [InlineData(6f,-600f)]
    [InlineData(4.8f,-600f)]
    [InlineData(9f,-600f)]
    [InlineData(15f,-600f)]
    public void Finish_swap_replay_23070_and_23198_use_the_live_pool_not_the_boss_range(float speed,float oldX)
    {
        BossMod.Service.Config._nodes.TryAdd(typeof(BossModuleConfig),new BossModuleConfig());
        BossMod.Service.Config._nodes.TryAdd(typeof(ColorConfig),new ColorConfig());
        var module=(DD99EminentGrief)RuntimeHelpers.GetUninitializedObject(typeof(DD99EminentGrief));
        Actor Make(ulong id,uint oid,uint hp)
        {
            var a=(Actor)RuntimeHelpers.GetUninitializedObject(typeof(Actor));
            a.Statuses=new ActorStatus[Actor.NumStatuses];
            a.InstanceID=id;a.OID=oid;a.IsTargetable=true;a.HPMP=new(hp,8910356,0,0,0);
            return a;
        }
        module.PrimaryActor=Make(42,18666,1173591);
        module.BossEater=Make(47,18667,1);
        var player=Make(100,0,336068);
        player.Statuses[0]=new ActorStatus(4559,0,Now.AddMinutes(2),100);
        typeof(BossModule).GetField("Arena")!.SetValue(module,new MiniArena(Center,new ArenaBoundsRect(20,15)));
        var type=typeof(DD99EminentGrief).Assembly.GetType(typeof(DD99EminentGrief).Namespace+".LightAndDark",true)!;
        var light=(BossComponent)Activator.CreateInstance(type,module)!;
        typeof(BossModule).GetField("Components")!.SetValue(module,new List<BossComponent>{light});
        type.GetMethod("AddAOE")!.Invoke(light,null);
        var hints=new AIHints();
        light.AddAIHints(0,player,default,hints);
        var pool=Assert.Single(hints.ForbiddenZones).shapeDistance;
        var state=new EncounterHintState([],default,AIHints.SpecialMode.Normal,default,default,
            false,0,0,0,0,0,false,default){HasTargetDirective=true};
        var raw=Raw(new EncounterHazard(pool,Now.AddSeconds(-55.4281524),EncounterHazardKind.Persistent)) with {Hints=state};
        var start=new Vector2(-596,-311.5f);
        var before=new Vector3(oldX,0,-314);
        var tracker=new Pt99ArenaGuard();
        var original=tracker.Protect(raw);
        var active=Pt99ArenaGuard.FinishHint(raw,module,player);
        Assert.Same(pool,active);
        var s=tracker.Protect(raw,active);
        Assert.True(Pt99ArenaGuard.Swapping(s));
        Assert.True(s.Hints!.HoldFire);
        Assert.Same(raw.Hazards,s.Hazards);
        if (speed==6f)
        {
            var baseline=new NavigationPlanner().Plan(new NavigationRequest(Now,start,new(oldX,-314),53.5f,speed,null,original),default);
            Assert.All(baseline.Points,point=>Assert.Equal(start,point.Position));
        }
        var p=start;
        var planner=new NavigationPlanner();
        for (int k=0;k<60 && pool.Distance(new(p.X,p.Y))<.6f;k++)
        {
            var t=Now.AddMilliseconds(k*100);
            var snap=s with {CapturedAt=t};
            var goal=Pt99ArenaGuard.Aim(snap,new(p.X,0,p.Y),before,speed);
            Assert.True(pool.Distance(new(goal.X,goal.Z))>=.6f);
            var r=planner.Plan(new NavigationRequest(t,p,new(goal.X,goal.Z),53.5f,speed,null,snap),default);
            Assert.Equal(0,r.PredictedHits);
            var follower=new NavigationFollower();
            follower.Adopt(r);
            var cmd=follower.Step(new NavigationObservation(p,default,t,new(20)));
            Assert.True(Pt99ArenaGuard.Allows(snap,p,cmd,r,t,speed));
            if(cmd.Kind==NavigationCommandKind.Move)
            {
                var step=cmd.Target-p;
                p+=step.Length()<=speed*.1f ? step : Vector2.Normalize(step)*speed*.1f;
            }
        }
        Assert.True(pool.Distance(new(p.X,p.Y))>=.6f,$"did not reach colour pool: {p}");
        player.Statuses[0]=new ActorStatus(4560,0,Now.AddMinutes(2),100);
        Assert.Null(Pt99ArenaGuard.FinishHint(raw,module,player));
        Assert.False(Pt99ArenaGuard.Swapping(tracker.Protect(raw)));
        foreach(var bad in new[]{raw with { Territory=1289 },raw with { BossDead=true },
            raw with { Knockbacks=[],TemporaryObstacles=[pool] },raw with { Hazards=[..raw.Hazards,Blast] },
            raw with { Hazards=[..raw.Hazards,Spike(1)] },
            raw with { Hazards=[raw.Hazards[0] with {Activation=Now.AddSeconds(2)}] },
            raw with { Hints=state with {Mode=AIHints.SpecialMode.NoMovement} },
            raw with { Hints=state with {HasTargetDirective=false} },
            raw with { Hints=state with {PendingKnockback=true} }})
            Assert.False(Pt99ArenaGuard.Swapping(tracker.Protect(bad,pool)));
    }

    [Fact]
    public void Swap_only_for_the_wrong_single_colour_against_a_locked_side()
    {
        Assert.True(Pt99ArenaGuard.NeedsSwap(1,2,true,false));
        Assert.True(Pt99ArenaGuard.NeedsSwap(2,1,false,true));
        foreach(var h in new[]{(1u,1u),(0u,1u),(1u,0u),(0u,90u),(3u,2u)})
            foreach(bool light in new[]{true,false})
                Assert.False(Pt99ArenaGuard.NeedsSwap(h.Item1,h.Item2,light,!light));
        Assert.False(Pt99ArenaGuard.NeedsSwap(1,5,false,true));
        Assert.False(Pt99ArenaGuard.NeedsSwap(1,5,true,true));
        Assert.False(Pt99ArenaGuard.NeedsSwap(1,5,false,false));
    }

}
