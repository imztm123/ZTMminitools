#nullable enable
using System;
using System.Linq;
using System.Numerics;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Coord;

// A fixed view for background searches. Historical hoard/trap candidates are not live traps.
internal sealed class SightTrapGrid(INavigationGrid inner, Vector2[] centers) : INavigationGrid
{
    private const float Clearance = 1.5f;
    internal bool Matches(INavigationGrid grid, ReadOnlySpan<Vector2> traps) =>
        ReferenceEquals(grid, inner) && traps.SequenceEqual(centers);

    public int Width => inner.Width;
    public int Height => inner.Height;
    public (int x, int y) WorldToGrid(Vector3 point) => inner.WorldToGrid(point);
    public Vector3 GridToWorld(int x, int y) => inner.GridToWorld(x, y);
    public bool IsFree(int x, int y) => inner.IsFree(x, y) && Safe(GridToWorld(x,y));
    public bool CanStand(Vector3 p) => inner.CanStand(p) && Safe(p);
    private bool Safe(Vector3 p) => Clear(new(p.X,p.Z),new(p.X,p.Z));
    public bool CanTraverse(Vector3 a, Vector3 b) =>
        inner.CanTraverse(a,b) && Clear(new(a.X,a.Z), new(b.X,b.Z));

    internal bool Clear(Vector2 a, Vector2 b)
    {
        var step = b - a;
        float len2 = step.LengthSquared();
        foreach (var c in centers)
        {
            var delta = a - c;
            float dot = Vector2.Dot(delta, step);
            // If already in the margin, permit escape only toward increasing distance.
            if (len2 > 0 && dot >= 0) continue;
            float t = len2 > 0 ? Math.Clamp(-dot / len2, 0, 1) : 0;
            if ((delta + step * t).LengthSquared() <= Clearance * Clearance) return false;
        }
        return true;
    }

    internal bool Allows(Vector2 start, NavigationCommand command)
    {
        bool move = command.Kind == NavigationCommandKind.Move;
        if (command.Correction is { } p && (!Clear(start,p) || move && !Clear(p,command.Target))) return false;
        return !move || Clear(start,command.Target);
    }
}

// Live markers stay in the evidence store even when they do not block movement.
// A lift can begin or end without a new evidence frame or a new navigation map.
internal sealed class SightTrapOverlay
{
    private FloorObjectEvidenceSnapshot? _frame;
    private INavigationGrid? _base;
    internal SightTrapGrid? Grid { get; private set; }
    internal Vector2[] Centers { get; private set; } = [];
    internal bool Submerged { get; private set; }

    internal bool Refresh(INavigationGrid? map, FloorObjectEvidenceSnapshot? frame, float offset, bool raising)
    {
        bool submerged = float.IsFinite(offset) && offset < CombatOffsetRaisePolicy.RaiseOffset && !raising;
        bool sameFrame = ReferenceEquals(frame, _frame);
        if (sameFrame && ReferenceEquals(map, _base) && submerged == Submerged) return false;

        var points = sameFrame ? Centers : frame is { Available: true, SightTrapIndicators.Count: > 0 }
            ? frame.SightTrapIndicators.Select(o => new Vector2(o.Position.X, o.Position.Z))
                .Where(p => float.IsFinite(p.LengthSquared())).Distinct().OrderBy(p => p.X).ThenBy(p => p.Y).ToArray()
            : Array.Empty<Vector2>();
        bool changed = !sameFrame && !points.AsSpan().SequenceEqual(Centers);
        bool report = changed || (points.Length != 0 && (submerged != Submerged || (map == null) != (_base == null)));
        _frame = frame;
        _base = map;
        Submerged = submerged;
        if (changed) Centers = points;
        Grid = submerged || map == null || Centers.Length == 0 ? null
            : Grid?.Matches(map, Centers) == true ? Grid : new SightTrapGrid(map, Centers);
        return report;
    }
}

internal sealed partial class NavigationSurface
{
    private readonly SightTrapOverlay _trapOverlay = new();
    private bool _trapOffsetUnknown;

    partial void ApplySightTraps(ref INavigationGrid? grid, DateTime now)
    {
        var frame = SightEvidence?.Invoke();
        if (frame == null && _trapOverlay.Centers.Length == 0) return;
        float offset = 0f;
        try
        {
            offset = CombatPositionNavigation.CurrentYOffset;
            _trapOffsetUnknown = false;
        }
        catch (Exception ex)
        {
            if (!_trapOffsetUnknown) _record("tw-sight-offset-unavailable", new { reason = ex.GetType().Name });
            _trapOffsetUnknown = true;
        }
        bool raising = FixedPartyOffsetBridge.IsActive(FixedPartyOffsetBridge.CombatRaiseLease)
            || FixedPartyOffsetBridge.IsActive(FixedPartyOffsetBridge.ChestRaiseLease);
        var previous = _trapOverlay.Grid;
        bool report = _trapOverlay.Refresh(grid, frame, offset, raising);
        var next = _trapOverlay.Grid;
        if (next != previous)
        {
            _watchdogRetreatPoint = null;
            InvalidatePlanning(now);
            DropRoute();
            ReleaseDirect();
        }
        if (report)
        {
            _record("tw-sight-traps", new
            {
                count = _trapOverlay.Centers.Length, active = next != null, currentYOffset = offset,
                raising, submerged = _trapOverlay.Submerged, mapReady = grid != null,
                centers = _trapOverlay.Centers.Select(p => new { x = p.X, z = p.Y }).ToArray()
            });
        }
        if (next != null) grid = next;
    }

    partial void CheckSightTraps(Vector2 start, NavigationCommand command, ref bool blocked)
    {
        blocked = _trapOverlay.Grid?.Allows(start, command) == false;
    }
}
