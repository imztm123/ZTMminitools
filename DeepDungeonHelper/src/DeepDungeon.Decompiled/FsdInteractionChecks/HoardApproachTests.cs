#nullable enable
using System.Numerics;
using System.Reflection;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Coord;
using DeepDungeon.Fsd.Dalamud.Map;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using MasterPlayer.MechanicRuntime;
using Xunit;

namespace FsdInteractionChecks;

public sealed class HoardApproachTests
{
    // EO F2, room 12. Positions and the snapped stop are from the log.
    // The shape of the inaccessible area is synthetic: the old log had no trap coordinates.
    private static readonly Vector2 Goal = new(305.2153f, -295.8982f);
    private static readonly Vector2 Stop = new(303.875f, -297.125f);
    private static readonly Vector2 Start = new(303.85544f, -297.07565f);
    private static readonly DateTime Now = DateTime.UnixEpoch;
    private const string Key = "cand:12:305.2153:-4.2548896E-07:-295.8982";
    private static Vector3 World(Vector2 point) => new(point.X, 0, point.Y);
    private static Vector2 Xz(Vector3 point) => new(point.X, point.Z);
    private static ObjectiveSite Candidate => new(1, ObjectiveSiteKind.Candidate, 12, World(Goal), 1, 4,
        ObjectiveSiteStatus.Open, Key: Key);

    private sealed class Grid(bool blocked = false, bool wall = false) : INavigationGrid
    {
        public int Width => 128;
        public int Height => 128;
        public (int x, int y) WorldToGrid(Vector3 p) => ((int)((p.X - 288)*4), (int)((p.Z + 312)*4));
        public Vector3 GridToWorld(int x, int y) => new(288 + x*.25f + .125f, 0, -312 + y*.25f + .125f);
        public bool IsFree(int x, int y) => (uint)x < Width && (uint)y < Height && CanStand(GridToWorld(x, y));
        public bool CanStand(Vector3 p) => (!blocked || Vector2.DistanceSquared(Xz(p), Goal) > 2.25f)
            && (!wall || p.X is < 304.5f or > 304.75f);
        public bool CanTraverse(Vector3 a, Vector3 b) => CanStand(a) && CanStand(b)
            && (!wall || (a.X < 304.5f) == (b.X < 304.5f));
    }

    private static NavigationRequest Request(INavigationGrid grid, Vector2? start = null)
        => new(Now, start ?? Start, Goal, 1.4f, 6, grid);

    private static NavigationCommand Follow(EncounterRoute plan, Vector2 start)
    {
        var follower = new NavigationFollower();
        follower.Adopt(plan);
        return follower.Step(new NavigationObservation(start, default, Now, new(20)));
    }

    [Theory]
    [InlineData(303.85544f, -297.07565f)]
    [InlineData(303.7969f, -297.18085f)]
    public void SnapCompletesOutsideRealDwellRadiusAndTriggersBoundedRetry(float x, float z)
    {
        var req = Request(new Grid(blocked: true), new Vector2(x, z));
        var old = new NavigationPlanner().Plan(req, default);
        Assert.False(old.Complete);
        Assert.Equal(Stop, old.Points[^1].Position);
        Assert.Equal(NavigationCommandKind.Complete, Follow(old, req.Position).Kind);
        Assert.False(new NavigationRange(req.GoalRadius).HasArrived(World(Stop), World(Goal)));
        var updated = new HoardApproach().Resolve(req, old, ObjectiveSiteKind.Candidate, default);
        Assert.Equal(HoardApproach.Blocked, updated.Reason);
        Assert.Equal(EncounterRouteKind.NoRoute, updated.Kind);
        Assert.Empty(updated.Points);
    }

    [Fact]
    public void ExactSnappedCellWithNoNextLegAlsoCounts()
    {
        var req = Request(new Grid(blocked: true), Stop);
        var old = new NavigationPlanner().Plan(req, default);
        Assert.Equal("terrain-unreachable", old.Reason);
        Assert.Equal(HoardApproach.Blocked,
            new HoardApproach().Resolve(req, old, ObjectiveSiteKind.Candidate, default).Reason);
    }

    [Fact]
    public void ReachableSideOfWallWorksForBlindAndRevealedSites()
    {
        var grid = new Grid(wall: true);
        var request = Request(grid);
        var missed = new NavigationPlanner().Plan(request, default);
        Assert.Equal(EncounterRouteKind.NoRoute, missed.Kind);
        var approach = new HoardApproach();
        foreach (var kind in new[] {ObjectiveSiteKind.Candidate, ObjectiveSiteKind.Hoard, ObjectiveSiteKind.HoardIndicator})
        {
            var route = approach.Resolve(request, missed, kind, default);
            Assert.Equal(HoardApproach.Alternate, route.Reason);
            Assert.Equal(NavigationCommandKind.Move, Follow(route, Start).Kind);
            Assert.True(route.Complete);
            Assert.False(route.AllowCorrection);
            for (int i = 1; i < route.Points.Length; ++i)
                Assert.True(grid.CanTraverse(World(route.Points[i-1].Position), World(route.Points[i].Position)));
            Assert.True(new NavigationRange(1.4f).HasArrived(World(route.Points[^1].Position), World(Goal)));
            Assert.NotEqual(Goal, route.Points[^1].Position);
        }
    }

    [Fact]
    public void UnobstructedApproachIsUntouchedAndArrivalStillNeedsFreshEvidence()
    {
        var req = Request(new Grid());
        var old = new NavigationPlanner().Plan(req, default);
        Assert.True(old.Complete);
        Assert.Equal(NavigationCommandKind.Move, Follow(old, Start).Kind);
        Assert.Same(old, new HoardApproach().Resolve(req, old, ObjectiveSiteKind.Candidate, default));
        var op = new SiteWorkOp(Candidate, default, () => false);
        var evidence = new FloorObjectEvidenceSnapshot(true, 1, 1, Now, World(Goal), 1, [], [], [], []);
        var facts = new FloorFacts(2, 12, default, World(Goal), default, false, false, true, evidence);
        for (int i = 0; i <= 8; i++)
            Assert.Equal(OpStatus.Running, op.Tick(facts, null!, Now.AddSeconds(i*.5), OpAuthority.None));
        Assert.Equal(OpStatus.Succeeded, op.Tick(facts with {Evidence = evidence with {RefreshSequence=2}},
            null!, Now.AddSeconds(5), OpAuthority.None));
    }

    [Fact]
    public void NoFastFailureForKnownTreasureCombatOrMovingApproach()
    {
        var req = Request(new Grid(blocked: true));
        var old = new NavigationPlanner().Plan(req, default);
        var approach = new HoardApproach();
        foreach (var kind in new[] { ObjectiveSiteKind.ConfirmedChest, ObjectiveSiteKind.Hoard,
            ObjectiveSiteKind.HoardIndicator, ObjectiveSiteKind.Passage, ObjectiveSiteKind.RoomProbe, ObjectiveSiteKind.Quota })
            Assert.Same(old, approach.Resolve(req, old, kind, default));
        var obs = new NavigationObservation(Start, default, Now, new(20));
        foreach (var other in new[] { req with {AttackApproachTarget = 1}, req with {Map = null},
            req with {Observation = obs with {MovementLocked = true}}, req with {Observation = obs with {ForcedMovement = true}},
            req with {Observation = obs with {PendingDisplacement = true}}, req with {Position = Start - Vector2.One},
            req with {Position = Goal}, req with {Position = Start - 20*Vector2.One} })
            Assert.Same(old, approach.Resolve(other, old, ObjectiveSiteKind.Candidate, default));
        Assert.Throws<OperationCanceledException>(() => approach.Resolve(req, old, ObjectiveSiteKind.Candidate, new(true)));
        Assert.Null(HoardApproach.Match(Candidate with {Kind = ObjectiveSiteKind.Passage}, World(Goal)));
        Assert.Null(HoardApproach.Match(Candidate, World(Start)));
        Assert.Equal(ObjectiveSiteKind.Candidate, HoardApproach.Match(Candidate, World(Goal)));
    }

    [Theory]
    [InlineData(1u)]
    [InlineData(2u)]
    [InlineData(3u)]
    [InlineData(4u)]
    public void RetryExclusionSurvivesRoomChangeButNotNextFloor(uint dungeon)
    {
        var run = new RunKnowledge();
        var floor = run.BeginFloor(1, dungeon, 2, 0, 0);
        var events = new List<string>();
        using var driver = new ObjectiveSiteDriver();
        driver.ConfigureWork(null!, run, () => default, (e, _) => events.Add(e), _ => true);
        var commit = typeof(ObjectiveSiteDriver).GetMethod("CommitHead", BindingFlags.NonPublic | BindingFlags.Instance)!;
        commit.Invoke(driver, [Candidate]);
        var token = driver.HeadToken;
        var op = new SiteWorkOp(Candidate, token, () => false);
        var facts = new FloorFacts(2, 12, default, World(Stop), default, false, false, true, null);
        var now = Now;
        for (int i = 0; i < 6; i++)
        {
            Assert.Equal(OpStatus.Running, op.Tick(facts, null!, now, OpAuthority.None));
            Assert.IsType<GoToVerb>(op.Claim.Verb);
            op.OnNoProbeStand(now);
            now += HoardApproach.Retry;
        }
        Assert.Equal(OpStatus.Failed, op.Tick(facts, null!, now, OpAuthority.None));
        Assert.Equal(FailureKind.ProbeNoStand, op.Failure);
        driver.ReportWorkOutcome(token with {Attempt=99}, Candidate, SiteWorkOutcome.Failed, op.Failure, null, null, null);
        Assert.Equal(0, floor.RemoveUnreachableProbes([(12, Key, World(Goal), 0f)]));
        driver.ReportWorkOutcome(token, Candidate, SiteWorkOutcome.Failed, op.Failure, null, null, null);
        Assert.Contains("hoard-probe-skipped", events);
        foreach (int room in new[] {12, 17, 12})
        {
            var candidates = new List<(int Room, string Key, Vector3 Pos, float P)>
                { (12, Key, World(Goal), 0), (17, "cand:17:300:0:300", World(Start), 0) };
            Assert.Equal(1, floor.RemoveUnreachableProbes(candidates));
            var revealed = new FloorObjectEvidence(1, 55, 55, 0, World(Goal), true, "EventObj", 0);
            var evidence = new FloorObjectEvidenceSnapshot(true, 1, 1, Now, World(Stop), 1,
                [new(revealed, FloorChestKind.Banded, false, default, default, default)], [], [], []);
            var sites = ObjectiveSiteSource.Produce(evidence,
                new(false, false, false, true, false, false, false), room, 0, [], candidates, []);
            Assert.DoesNotContain(sites, s => s.Key == Key);
            Assert.Contains(sites, s => s.Kind == ObjectiveSiteKind.ConfirmedChest && s.Position == World(Goal));
            Assert.Contains(sites, s => s.Key == "cand:17:300:0:300");
        }
        Assert.False(floor.IsProbeCompleted(Key));
        Assert.False(floor.HoardAcquired);
        Assert.Equal(0, floor.CompletedProbeCount);
        var next = run.BeginFloor(2, dungeon, 3, 0, 0);
        driver.ReportWorkOutcome(token, Candidate, SiteWorkOutcome.Failed, op.Failure, null, null, null);
        Assert.Equal(0, next.RemoveUnreachableProbes([(12, Key, World(Goal), 0f)]));
    }

    [Theory]
    [InlineData(0, true)]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(3, false)]
    [InlineData(4, false)]
    [InlineData(5, false)]
    public async Task BackgroundProbeChargesOnlyTheStillActiveBlindSearch(int change, bool expectedFailure)
    {
        const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var type = typeof(NavigationSurface);
        var decisions = new List<string>();
        // The normal constructor subscribes to live Dalamud movement input. Exercise only
        // the real background planner and handoff here without attaching a game controller.
        var nav = (NavigationSurface)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(type);
        void Set(string field, object value) => type.GetField(field, Hidden)!.SetValue(nav, value);
        Set("_backgroundPlanner", new NavigationPlanner());
        Set("_hoardApproach", new HoardApproach());
        Set("_follower", new NavigationFollower());
        Set("_record", (Action<string, object>)((eventType, data) =>
        {
            if (eventType == "coord-spatial-plan")
                decisions.Add((string)data.GetType().GetProperty("decision")!.GetValue(data)!);
        }));
        var req = Request(new Grid(blocked: true));
        type.GetMethod("StartBackgroundPlan", Hidden)!.Invoke(nav, [req, ObjectiveSiteKind.Candidate]);
        var pending = type.GetField("_pendingPlan", Hidden)!.GetValue(nav)!;
        var task = (Task)pending.GetType().GetProperty("Work")!.GetValue(pending)!;
        await task.WaitAsync(TimeSpan.FromSeconds(5));

        // Live interrupts include entering combat, a real hoard, player movement, or invalidated terrain.
        if (change == 4) Set("_generation", 1);
        if (change == 5) Set("_temporaryPlanningGrid",
            new TemporaryBlockedNavigationGrid(req.Map!, new TemporaryCollisionObstacleTracker(), 1, () => Now));
        var pos = change == 3 ? Start - Vector2.One : Start;
        var observation = new NavigationObservation(pos, default, Now, new(20));
        Set("_observed", observation);
        ObjectiveSiteKind? current = change switch {1 => null, 2 => ObjectiveSiteKind.Hoard, _ => ObjectiveSiteKind.Candidate};
        var finish = type.GetMethod("CompleteBackgroundPlan", Hidden)!;
        object?[] args = [Now, 6f, null, false, current, false];
        finish.Invoke(nav, args);
        Assert.Equal(expectedFailure, (bool)args[^1]!);
        Assert.Equal(change == 4 ? "request-replaced" : expectedFailure ? "probe-retry" : "probe-replaced", Assert.Single(decisions));
        Assert.False(nav.PlanningPending);
        finish.Invoke(nav, args);
        Assert.False((bool)args[^1]!);
        Assert.Single(decisions);
    }

    [Fact]
    public void EmbeddedMapEdgeLeavesEnoughRoomToStopAtDifferentSpeeds()
    {
        // A synthetic wall-side goal on the actual PT 31-40 layout. No trap layer.
        var key = new FloorMapKey(4, 4, 1284, 1);
        FloorMap.Reset();
        try
        {
            var map = FloorMap.Get(key, 32);
            Assert.NotNull(map);
            var grid = new NavBitmap(map!, key, [0,0,0,0,0,0,0,0,0,0,8,12,14,28,4,0,40,197,0,0,0,0,0,0,0]);
            var from = new Vector2(233.34825f, -286.4196f);
            var goal = new Vector2(234.125f, -285.125f);
            var planner = new NavigationPlanner();
            var approach = new HoardApproach();
            var range = new NavigationRange(1.4f);
            foreach (var speed in new[] {3f, 6f, 9f})
            {
                var req = new NavigationRequest(Now, from, goal, range.Radius, speed, grid);
                var raw = planner.Plan(req, default);
                Assert.False(raw.Complete);
                Assert.Equal(NavigationCommandKind.Complete, Follow(raw, from).Kind);
                var route = approach.Resolve(req, raw, ObjectiveSiteKind.Candidate, default);
                Assert.Equal(HoardApproach.Alternate, route.Reason);
                Assert.True(Vector2.Distance(route.Points[^1].Position, goal) <= range.StoppingRadius - NavigationFollower.Arrival);
                var follower = new NavigationFollower();
                follower.Adopt(route);
                Vector2 position = from;
                for (int frame = 0; frame < 120; ++frame)
                {
                    var obs = new NavigationObservation(position, default, Now.AddSeconds(frame / 60d), new(20));
                    var command = follower.Step(obs);
                    if (command.Kind == NavigationCommandKind.Complete) break;
                    Assert.Equal(NavigationCommandKind.Move, command.Kind);
                    Assert.True(grid.CanTraverse(World(position), World(command.Target)));
                    position = Vector2.Lerp(position, command.Target, MathF.Min(1f, speed / 60 / Vector2.Distance(position, command.Target)));
                }
                Assert.True(range.HasArrived(World(position), World(goal)));
            }
        }
        finally { FloorMap.Reset(); }
    }

    [Fact]
    public void AnApproachStillInMotionKeepsItsOriginalRoute()
    {
        var request = Request(new Grid(wall:true));
        var original = new EncounterRoute(0, Now, EncounterRouteKind.Ready,
            [new(Start, 0), new(Start - Vector2.UnitX, 1)], 0, 0, 2, "astar") {Complete=false, Timed=false};
        Assert.Same(original, new HoardApproach().Resolve(request, original, ObjectiveSiteKind.Candidate, default));
    }

    [Fact]
    public void TemporaryCollisionBlockingOnlyStandDoesNotExhaustProbeBeforeExpiry()
    {
        var map = new Grid(wall:true);
        var now = Now;
        var obstacles = new TemporaryCollisionObstacleTracker();
        foreach (float dz in new[] {-.75f, 0, .75f})
        {
            Vector2 from = new(303.725f, Goal.Y+dz);
            Assert.True(obstacles.BlockCollision(from, from+Vector2.UnitX, now));
        }
        var grid = new TemporaryBlockedNavigationGrid(map, obstacles, obstacles.Version, () => now);
        Assert.True(grid.CanStand(World(Start)));
        var raw = new NavigationPlanner().Plan(Request(map), default);
        Assert.Equal("terrain-unreachable", raw.Reason);
        var approach = new HoardApproach();
        for(int i = 0; i < 6; ++i)
        {
            var result = approach.Resolve(Request(grid), raw, ObjectiveSiteKind.Candidate, default);
            Assert.NotEqual(HoardApproach.Blocked, result.Reason);
            now += HoardApproach.Retry;
        }
        Assert.True(obstacles.HasActiveObstacles(now));
        now = Now + TemporaryCollisionObstacleTracker.DefaultTtl;
        Assert.False(obstacles.HasActiveObstacles(now));
        Assert.Equal(HoardApproach.Alternate, approach.Resolve(Request(map), raw, ObjectiveSiteKind.Candidate, default).Reason);
    }

    [Fact]
    public void OpenArrivalCellBeyondLocalDetourIsNotAConfirmedBlock()
    {
        // The player and the probe are on opposite sides of a long barrier.
        // Local search cannot see the way around it, but the other side has usable cells.
        var req = Request(new Grid(wall:true)) with { Goal = new(306f, Goal.Y) };
        var raw = new NavigationPlanner().Plan(req, default);
        Assert.Equal("terrain-unreachable", raw.Reason);
        Assert.NotEqual(HoardApproach.Blocked,
            new HoardApproach().Resolve(req, raw, ObjectiveSiteKind.Candidate, default).Reason);
    }

    [Fact]
    public void OrdinaryNavigationFailureDoesNotBlacklistAProbeForTheFloor()
    {
        var run = new RunKnowledge();
        var floor = run.BeginFloor(1, 3, 2, 0, 0);
        using var driver = new ObjectiveSiteDriver();
        driver.ConfigureWork(null!, run, () => default, (_, _) => {}, _ => true);
        typeof(ObjectiveSiteDriver).GetMethod("CommitHead", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(driver, [Candidate]);
        driver.ReportWorkOutcome(driver.HeadToken, Candidate, SiteWorkOutcome.Failed, FailureKind.Unreachable, null, null, null);
        Assert.Equal(0, floor.RemoveUnreachableProbes([(12, Key, World(Goal), 0f)]));
        Assert.False(floor.IsProbeCompleted(Key));
    }

    [Fact]
    public void MixedFailuresAndDuplicateCallbacksCannotCreateFloorExclusion()
    {
        var op = new SiteWorkOp(Candidate, default, () => false);
        var facts = new FloorFacts(2, 12, default, World(Stop), default, false, false, true, null);
        var now = Now;
        op.OnNavFailed(now);
        for (int i = 0; i < 5; ++i)
        {
            now += HoardApproach.Retry;
            op.OnNoProbeStand(now);
            op.OnNoProbeStand(now);
        }
        Assert.Equal(OpStatus.Failed, op.Tick(facts, null!, now, OpAuthority.None));
        Assert.Equal(FailureKind.Unreachable, op.Failure);
    }

#if DDH_TW
    private static FloorObjectEvidenceSnapshot Markers() => new(true, 1, 1, Now, World(Start), 4, [], [],
        [new(1, 100, 100, 0, World(Goal), false, "EventObj", 0)], []);

    [Theory]
    [InlineData(-7f, false, true)]
    [InlineData(-5f, false, true)]
    [InlineData(-4f, true, false)]
    [InlineData(-0.0001f, false, false)]
    [InlineData(0f, false, false)]
    [InlineData(1f, false, false)]
    [InlineData(float.NaN, false, false)]
    [InlineData(float.NegativeInfinity, false, false)]
    public void TrapOverlayFollowsAppliedOffsetAndLifts(float offset, bool raising, bool skip)
    {
        var overlay = new SightTrapOverlay();
        var grid = new Grid();
        var frame = Markers();
        Assert.True(overlay.Refresh(grid, frame, offset, raising));
        Assert.Equal(skip, overlay.Submerged);
        Assert.Equal(skip, overlay.Grid == null);
        Assert.Single(overlay.Centers);
        Assert.Single(frame.SightTrapIndicators);
        Assert.False(overlay.Refresh(grid, frame, offset, raising));
    }

    [Fact]
    public void SameMarkerFrameReactsToEveryHeightChangeWithoutLosingBaseObstacles()
    {
        var overlay = new SightTrapOverlay();
        var grid = new Grid();
        var frame = Markers();
        var planner = new NavigationPlanner();
        var approach = new HoardApproach();
        foreach (var (offset, raised, blocked) in new[] { (0f,false,true), (-7f,false,false), (-4f,true,true),
            (-7f,false,false), (0f,false,true) })
        {
            Assert.True(overlay.Refresh(grid, frame, offset, raised));
            var request = Request((INavigationGrid?)overlay.Grid ?? grid);
            var route = planner.Plan(request, default);
            var resolved = approach.Resolve(request, route, ObjectiveSiteKind.Candidate, default);
            if (blocked)
            {
                Assert.Equal(Stop, route.Points[^1].Position);
                Assert.Equal(HoardApproach.Blocked, resolved.Reason);
                Assert.False(overlay.Grid!.Allows(Start, new NavigationCommand(NavigationCommandKind.Move, Goal)));
                Assert.True(overlay.Grid.Clear(Goal, Start));
            }
            else
            {
                Assert.True(resolved.Complete);
                Assert.Equal(Goal, resolved.Points[^1].Position);
                Assert.Equal(NavigationCommandKind.Move, Follow(resolved, Start).Kind);
            }
        }
        var same = overlay.Grid;
        Assert.False(overlay.Refresh(grid, frame with {RefreshSequence = 2}, 0, false));
        Assert.Same(same, overlay.Grid);
        Assert.True(overlay.Refresh(grid, frame with {SightTrapIndicators = []}, 0, false));
        Assert.Null(overlay.Grid);
        var wall = new Grid(wall: true);
        overlay.Refresh(wall, frame, -7f, false);
        Assert.Null(overlay.Grid);
        Assert.False(wall.CanTraverse(World(Start), World(Goal)));
    }
#endif
}
