#nullable enable
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading;
using DeepDungeon.Fsd.Core;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Coord;

// A path to a snapped cell can be complete for the follower but still miss the
// actual probe. Search the arrival area on the same terrain, never widen it.
internal sealed class HoardApproach
{
    internal const string Alternate = "hoard-reachable-stand";
    internal const string Blocked = "hoard-no-local-stand";
    internal static readonly TimeSpan Retry = TimeSpan.FromMilliseconds(1100);
    private const float LocalDistance = 6f;
    private readonly GridAStar.Search _search = new();
    private readonly List<Vector3> _path = new();

    internal static ObjectiveSiteKind? Match(ObjectiveSite? site, Vector3 destination)
        => site is { Kind: ObjectiveSiteKind.Candidate or ObjectiveSiteKind.Hoard or ObjectiveSiteKind.HoardIndicator } s
            && s.Position == destination ? s.Kind : null;

    // One instance per background planner. No live game objects are read on this thread.
    internal EncounterRoute Resolve(in NavigationRequest request, EncounterRoute planned, ObjectiveSiteKind kind,
        CancellationToken token)
    {
        if (kind is not (ObjectiveSiteKind.Candidate or ObjectiveSiteKind.Hoard or ObjectiveSiteKind.HoardIndicator)
            || request.Encounter != null || request.Region != null || request.AttackApproachTarget != 0
            || request.PreparedPath != null || request.Map is not { } map
            || request.Observation is { MovementLocked: true } or { PendingDisplacement: true } or { ForcedMovement: true }
            || !float.IsFinite(request.Speed) || request.Speed <= 0 || request.GoalRadius <= NavigationFollower.Arrival
            || Vector2.DistanceSquared(request.Position, request.Goal) > LocalDistance * LocalDistance)
            return planned;

        bool noPath = planned.Kind == EncounterRouteKind.NoRoute && planned.Reason == "terrain-unreachable";
        if (!noPath && (planned.Kind != EncounterRouteKind.Ready || planned.Reason != "astar" || planned.Timed
            || planned.Points.Length == 0 || Vector2.DistanceSquared(request.Position,
                planned.Points[^1].Position) > NavigationFollower.Arrival * NavigationFollower.Arrival))
            return planned;

        Vector3 start = new(request.Position.X, request.PlayerHeight, request.Position.Y);
        Vector3 goal = new(request.Goal.X, request.PlayerHeight, request.Goal.Y);
        var range = new NavigationRange(request.GoalRadius);
        if (range.HasArrived(start, goal) || !map.CanStand(start)) return planned;
        token.ThrowIfCancellationRequested();

        // Leave room for the follower's own stopping tolerance on the final step.
        float radius = range.StoppingRadius - NavigationFollower.Arrival;
        var local = new Window(map, goal);
        var (x, y) = local.WorldToGrid(start);
        if (!local.IsFree(x, y)) return planned;
        _search.Begin(local, start, p => range.DistanceSquared(p, goal) <= radius * radius && map.CanStand(p),
            p => Math.Max(0, range.Distance(p, goal) - radius),
            fallbackGoal: p => range.HasArrived(p, goal) && map.CanStand(p) &&
                range.DistanceSquared(p, start) > NavigationFollower.Arrival * NavigationFollower.Arrival);
        // Each cell has at most eight incoming edges. Bound work by the window rather than
        // treating a slow machine's elapsed time as evidence that the point is blocked.
        var status = _search.Step(local.Width * local.Height * 9, double.PositiveInfinity, token);
        token.ThrowIfCancellationRequested();
        if (status == GridSearchStatus.Found)
        {
            _search.CopyPath(_path);
            if (_path.Count < 2) return planned;

            // The only free cell may have its center on the outer edge of the dwell area.
            // Aim slightly inside that cell if the entire final leg is still walkable.
            var end = _path[^1];
            float distance = range.Distance(end, goal);
            if (distance > radius && radius > 0.01f)
            {
                var inset = Vector3.Lerp(goal, end, (radius - 0.01f) / distance);
                if (map.WorldToGrid(inset) == map.WorldToGrid(end) && map.CanStand(inset) &&
                    map.CanTraverse(_path[^2], inset))
                    _path[^1] = inset;
            }
            var points = new EncounterRoutePoint[_path.Count];
            double seconds = 0;
            for (int i = 0; i < points.Length; i++)
            {
                if (i != 0)
                {
                    if (!map.CanTraverse(_path[i - 1], _path[i])) return planned;
                    seconds += range.Distance(_path[i - 1], _path[i]) / request.Speed;
                }
                points[i] = new(new Vector2(_path[i].X, _path[i].Z), seconds);
            }
            return new EncounterRoute(planned.EncounterId, request.Now, EncounterRouteKind.Ready, points,
                0, 0, _search.Expanded, Alternate) { Timed = false, AllowCorrection = false, Complete = true };
        }

        // The local window cannot rule out a longer route from another room.
        // Only count a failure when there is no standing cell in the arrival area at all.
        if (status != GridSearchStatus.Exhausted || kind != ObjectiveSiteKind.Candidate ||
            map is TemporaryBlockedNavigationGrid || HasStand(map, goal, range))
            return planned;
        return new EncounterRoute(planned.EncounterId, request.Now, EncounterRouteKind.NoRoute, [],
            0, 0, _search.Expanded, Blocked) { Timed = false, AllowCorrection = false, Complete = false };
    }

    private static bool HasStand(INavigationGrid map, Vector3 goal, NavigationRange range)
    {
        var span = new Vector3(range.StoppingRadius, 0, range.StoppingRadius);
        var (x0, y0) = map.WorldToGrid(goal - span);
        var (x1, y1) = map.WorldToGrid(goal + span);
        for (int y = Math.Max(0, Math.Min(y0, y1)); y <= Math.Min(map.Height - 1, Math.Max(y0, y1)); y++)
        for (int x = Math.Max(0, Math.Min(x0, x1)); x <= Math.Min(map.Width - 1, Math.Max(x0, x1)); x++)
        {
            if (!map.IsFree(x, y)) continue;
            var point = map.GridToWorld(x, y);
            if (range.HasArrived(point, goal) && map.CanStand(point)) return true;
        }
        return false;
    }

    // Keep the second A* workspace bounded even on a large floor bitmap.
    private sealed class Window(INavigationGrid source, Vector3 center) : INavigationGrid
    {
        private const int Half = 32;
        private readonly (int X, int Y) _center = source.WorldToGrid(center);
        public int Width => 2 * Half + 1;
        public int Height => Width;

        public (int x, int y) WorldToGrid(Vector3 point)
        {
            var (x, y) = source.WorldToGrid(point);
            return (x - _center.X + Half, y - _center.Y + Half);
        }

        public Vector3 GridToWorld(int x, int y) => source.GridToWorld(x + _center.X - Half, y + _center.Y - Half);
        public bool IsFree(int x, int y)
        {
            if ((uint)x >= Width || (uint)y >= Height) return false;
            x += _center.X - Half;
            y += _center.Y - Half;
            return (uint)x < source.Width && (uint)y < source.Height && source.IsFree(x, y);
        }
        public bool CanStand(Vector3 p) => source.CanStand(p);
        public bool CanTraverse(Vector3 a, Vector3 b) => source.CanTraverse(a, b);
    }
}
