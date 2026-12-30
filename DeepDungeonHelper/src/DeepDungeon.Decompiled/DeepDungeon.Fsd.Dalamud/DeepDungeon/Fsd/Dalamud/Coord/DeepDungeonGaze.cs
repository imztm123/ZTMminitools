#nullable enable
using System;
using System.Collections.Generic;
using BossMod;

namespace DeepDungeon.Fsd.Dalamud.Coord;

// Directional constraints only. Never acquire a target, reserve movement or edit ground AOEs.
internal sealed partial class DeepDungeonGaze
{
    internal readonly record struct Turn(float Heading, uint Action, int Count, float Margin, float Remaining);
    internal readonly record struct Sector(float Bearing, float Width);
    private sealed class Window
    {
        internal long Serial;
        internal ulong Source;
        internal uint Name, Oid, Action;
        internal GazeRule Rule;
        internal DateTime First, LastSeen, Expected, Deadline, HoldUntil, Finished, HintAt, FirstSnapshot;
        internal bool DelayedRelease;
        internal float Elapsed, Distance, Bearing, Rotation;
        internal bool Seen, Eligible, TargetIsSelf, HadHint, Participated, Rejected;
        internal DateTime? Receipt;
        internal float? ReceiptFacing, ReceiptMargin, NearFacing, NearMargin;
        internal bool? HitList;
        internal string End = "";
        internal bool Announced, ActiveAnnounced, ReceiptAnnounced;
        internal DateTime SampleAt;
        internal readonly List<uint> Baseline = new(12);
        internal readonly List<uint> Added = new();
        internal bool HadControl;
        internal float? ReceiptBearing;
        internal Encounter.MechanicExecutionController.FacingSample? LastReadback;
    }

    private readonly List<Window> _casts = new(4);
    private readonly List<Sector> _eyes = new(4);
    private uint _dungeon;
    private int _floor;
    private ushort _zone;
    private ulong _self;
    private long _sequence;
    private Window? _primary;
    private DateTime _lastUpdate;
    private DateTime _ignoreHintsThrough;

    internal Turn? Current { get; private set; }
    internal ulong Source => _primary?.Source ?? 0;
    internal DateTime? FearReceiptUtc => _primary?.Action == EoGazeGuard.FitterFear ? _primary.Receipt : null;
    internal float? FacingAtReceipt => _primary?.ReceiptFacing;
    internal bool Conflict => Current is { Margin: <= 0 };
    internal bool HasUnsettledFear { get; private set; }
    internal long PrimaryWindow => _primary?.Serial ?? 0;

    // Include a nearby, non-selected Deepeye when the actual cast is visible.
    // Do not change the attack target or assume that a scream is scheduled.
    internal ulong CloseDeepeye()
    {
        ulong source = 0;
        float nearest = 9;
        foreach (var w in _casts)
        {
            if (w.Name != 12210 || w.Action != 32737 || !w.Seen || w.Finished != default ||
                w.Receipt != null || !w.Eligible || w.Distance >= nearest) continue;
            nearest = w.Distance;
            source = w.Source;
        }
        return source;
    }

    internal void Reset(string reason = "reset")
    {
        FinishTrace(reason);
        _casts.Clear();
        _eyes.Clear();
        _floor = 0;
        _zone = 0;
        _self = 0;
        _primary = null;
        Current = null;
        HasUnsettledFear = false;
        _ignoreHintsThrough = default;
        _lastUpdate = default;
    }

    internal static float Difference(float a, float b) => MathF.Abs(MathF.IEEERemainder(a - b, MathF.Tau));

    private void Add(float bearing, float half)
    {
        for (int i = 0; i < _eyes.Count; ++i)
        {
            var other = _eyes[i];
            if (Difference(other.Bearing, bearing) > 0.01f) continue;
            _eyes[i] = new(bearing, MathF.Max(other.Width, half));
            return;
        }
        _eyes.Add(new(bearing, half));
    }

    internal float Margin(float heading)
    {
        if (!float.IsFinite(heading) || _eyes.Count == 0) return float.NaN;
        float margin = MathF.PI;
        foreach (var eye in _eyes)
            margin = MathF.Min(margin, Difference(heading, eye.Bearing) - eye.Width);
        return margin;
    }

    private float Choose(float previous)
    {
        if (_eyes.Count == 1) return MathF.IEEERemainder(_eyes[0].Bearing + MathF.PI, MathF.Tau);
        // Test exact gap bisectors, including wraparound and unequal/inverted cones.
        // A discretized angle search can miss the only small common safe sector.
        float heading = previous, best = Margin(previous);
        foreach (var a in _eyes)
        foreach (var b in _eyes)
        {
            float gap = b.Bearing - a.Bearing;
            if (gap <= 0) gap += MathF.Tau;
            float mid = MathF.IEEERemainder(a.Bearing + (a.Width + gap - b.Width) * .5f, MathF.Tau);
            float score = Margin(mid);
            if (score > best + 0.0001f) { best = score; heading = mid; }
        }
        // No common solution. Face away from the first snapshot and keep dodging.
        if (best <= 0 && _primary != null)
            return MathF.IEEERemainder(_primary.Bearing + MathF.PI, MathF.Tau);
        return heading;
    }

    internal void ObserveEffect(ulong source, uint action, DateTime now, float? localHeading, bool? inTargets = null, float? liveBearing = null)
    {
        if (source == 0) return;
        for (int i = _casts.Count - 1; i >= 0; --i)
        {
            var w = _casts[i];
            if (w.Source != source || w.Action != action || w.Finished != default) continue;
            if (w.Receipt.HasValue || now < w.First || now > w.Deadline ||
                (now - w.LastSeen).TotalSeconds > 0.65) return;
            w.Receipt = now;
            w.HitList = inTargets;
            w.ReceiptBearing = liveBearing is float b && float.IsFinite(b) ? b : w.Bearing;
            if (localHeading is float angle && float.IsFinite(angle))
            {
                w.ReceiptFacing = angle;
                w.ReceiptMargin = Difference(angle, w.ReceiptBearing.Value) - MathF.PI / 4;
            }
            if (w.Participated && !w.Rejected)
                w.HoldUntil = SettleUntil(w, now, action == EoGazeGuard.FitterFear ? EoGazeGuard.FitterSettle : 0.35);
            return;
        }
    }

    private static DateTime SettleUntil(Window w, DateTime now, double minimum)
    {
        var until = now.AddSeconds(minimum);
        // Relative to the first estimate, F81 stone appeared up to 0.71s later
        // for 32761, and up to 1.03s later for 32762. These are observation
        // bounds, not server timestamps. Never extend them on a stalled timer.
        w.DelayedRelease = false;
        if (w.Action is not (32761 or 32762) || w.FirstSnapshot == default || w.FirstSnapshot > now.AddSeconds(.55) ||
            w.ReceiptMargin is > .15f ||
            !(w.NearMargin <= 0 || w.ReceiptMargin <= 0 ||
                w.LastReadback is { ControlMargin: <=0, Manual:false } ||
                w.LastReadback is { Rebounded:true })) return until;
        DateTime observedBound = w.FirstSnapshot.AddSeconds(w.Action == 32761 ? .8 : 1.1);
        if (observedBound <= until) return until;
        w.DelayedRelease = true;
        return observedBound;
    }

    private Window Track(Actor actor, ActorCastInfo cast, GazeRule rule, DateTime now)
    {
        foreach (var existing in _casts)
        {
            if (existing.Source != actor.InstanceID) continue;
            if (existing.Finished != default)
            {
                if (existing.Action == cast.Action.ID && existing.Oid == actor.OID &&
                    existing.End is "expired" or "effect" && cast.ElapsedTime >= existing.Elapsed - .35f)
                    return existing;
                continue;
            }
            if (existing.Receipt.HasValue && now < existing.HoldUntil &&
                existing.Action != cast.Action.ID && existing.Oid == actor.OID) continue;
            if (existing.Action == cast.Action.ID && existing.Oid == actor.OID &&
                cast.ElapsedTime >= existing.Elapsed - 0.35f) return existing;
            End(existing, now, "replaced");
        }
        var w = new Window
        {
            Serial = ++_sequence, Source = actor.InstanceID, Oid = actor.OID, Name = actor.NameID,
            Action = cast.Action.ID, First = now, Rule = rule,
            Deadline = now.AddSeconds(Math.Clamp(cast.NPCRemainingTime + 0.8f, .8, 30))
        };
        _casts.Add(w);
        return w;
    }

    private void ObserveCasts(WorldState world, bool boss, WPos pos, DateTime now, bool otter)
    {
        foreach (var w in _casts) w.Seen = false;
        foreach (var actor in world.Actors)
        {
            if (actor.Type is not (ActorType.Enemy or ActorType.Helper) || actor.IsAlly || actor.IsDeadOrDestroyed ||
                actor.CastInfo is not { EventHappened: false } cast || !cast.IsSpell() ||
                !float.IsFinite(cast.NPCRemainingTime) || cast.NPCRemainingTime <= 0) continue;
            var rule = DungeonGazeCatalog.Describe(_dungeon, _zone, _floor, boss,
                cast.Action.ID, actor.NameID, actor.HitboxRadius, otter);
            if (rule.Kind == GazeKind.None) continue;
            var delta = actor.Position - pos;
            var d2 = delta.LengthSq();
            if (!float.IsFinite(d2) || d2 < 0.0001f) continue;
            var w = Track(actor, cast, rule, now);
            if (w.Finished != default) continue;
            w.Seen = true;
            w.LastSeen = now;
            w.Elapsed = cast.ElapsedTime;
            if (w.Receipt.HasValue) continue; // the client can expose the old cast after the receipt
            w.Rule = rule;
            w.Expected = now.AddSeconds(Math.Min(30, cast.NPCRemainingTime));
            w.Bearing = Angle.FromDirection(delta).Rad;
            w.Rotation = float.IsFinite(cast.Rotation.Rad) ? cast.Rotation.Rad : 0;
            w.Distance = MathF.Sqrt(d2);
            w.TargetIsSelf = _self != 0 && cast.TargetID == _self;
            w.Eligible = rule.Includes(d2, cast.Rotation, w.Bearing, cast.TargetID, _self);
            w.Rejected = !w.Eligible && (rule.Kind != GazeKind.Unconfirmed ||
                DungeonGazeCatalog.HasSingleTargetOrDisputedBinding(w.Action));
            if (w.Rejected) w.HoldUntil = default; // left cone/range, changed target, transformed
        }
    }

    private float MergeHints(AIHints hints, DateTime at, DateTime now, bool boss)
    {
        float next = float.MaxValue;
        if (at <= _ignoreHintsThrough || at > now || (now - at).TotalSeconds > .35 ||
            boss && !DungeonGazeCatalog.BossHasGaze(_dungeon, _floor)) return next;
        foreach (var (center, half, activation) in hints.ForbiddenDirections)
        {
            float remaining = (float)(activation - now).TotalSeconds;
            if (remaining < -.35f || remaining > 1.15f || !float.IsFinite(center.Rad) ||
                !float.IsFinite(half.Rad) || MathF.Abs(half.Rad - MathF.PI / 4) > .01f &&
                MathF.Abs(half.Rad - 3 * MathF.PI / 4) > .01f) continue;
            bool blocked = false;
            Window? match = null;
            float best = 0.24f;
            foreach (var w in _casts)
            {
                if (Math.Abs((activation - w.Expected).TotalSeconds) > .55) continue;
                bool veto = w.Rejected || w.Finished != default || now > w.Deadline;
                var diff = Difference(center.Rad, w.Bearing);
                if (veto && (diff < .25f || w.Action is 6351 or 11973)) blocked = true;
                if (veto || diff >= best || half.Rad > MathF.PI / 2) continue;
                best = diff;
                match = w;
            }
            if (match != null)
            {
                match.HintAt = now;
                match.HadHint = true;
                continue;
            }
            if (blocked) continue;
            // A real inverse hint forbids a 135 degree half-sector. Never reduce it to 45.
            Add(center.Rad, half.Rad);
            next = MathF.Min(next, remaining);
        }
        return next;
    }
    internal Turn? Update(WorldState world, uint dungeon, int floor, bool boss, WPos pos, float facing,
        DateTime now, AIHints hints, DateTime hintsAt, ulong self = 0, bool otter = false)
    {
        if (!DungeonGazeCatalog.InScope(world.CurrentZone, dungeon, floor, boss, out bool bossFloor) ||
            !float.IsFinite(facing) || !float.IsFinite(pos.X) || !float.IsFinite(pos.Z))
        {
            Reset("invalid-scope");
            return null;
        }
        if (_floor != 0 && (_floor != floor || _zone != world.CurrentZone || _dungeon != dungeon ||
            _self != self || now < _lastUpdate))
        {
            Reset("scope-change");
            _ignoreHintsThrough = now == DateTime.MinValue ? now : now.AddTicks(-1);
        }
        _dungeon = dungeon;
        _floor = floor;
        _zone = world.CurrentZone;
        _self = self;
        _lastUpdate = now;
        _eyes.Clear();
        HasUnsettledFear = false;
        _primary = null;
        Retire(now);
        ObserveCasts(world, bossFloor, pos, now, otter);
        float anonymous = MergeHints(hints, hintsAt, now, bossFloor);
        float soonest = float.MaxValue;
        foreach (var w in _casts)
        {
            if (w.Finished != default) continue;
            var actor = world.Actors.Find(w.Source);
            bool settling = w.Receipt.HasValue && now < w.HoldUntil;
            if (actor != null && (actor.OID != w.Oid || !settling &&
                (actor.IsDeadOrDestroyed || actor.IsAlly || !w.Seen &&
                    actor.CastInfo is { EventHappened: false } other && other.Action.ID != w.Action)))
            {
                End(w, now, "source-ended");
                continue;
            }
            float remaining = (float)(w.Expected - now).TotalSeconds;
            bool live = w.Seen && w.Receipt == null && now <= w.Deadline;
            if (remaining <= .4f && w.Receipt == null && live)
            {
                w.NearFacing = facing;
                w.NearMargin = Difference(facing, w.Bearing) - MathF.PI / 4;
            }
            bool near = live && !w.Rejected && remaining <= w.Rule.Lead &&
                (w.Eligible || w.HadHint && w.HintAt == now);
            if (near)
            {
                double grace = remaining <= .55f ? w.Action switch
                {
                    EoGazeGuard.FitterFear => EoGazeGuard.FitterSettle,
                    32761 or 32762 or 32737 => .60,
                    _ => .35
                } : .2;
                if (!w.Participated) w.FirstSnapshot = w.Expected;
                w.HoldUntil = remaining <= .55f ? SettleUntil(w, now, grace) : now.AddSeconds(grace);
                w.Participated = true;
            }
            if (!near && (w.Rejected || now >= w.HoldUntil))
            {
                if (!live) End(w, now, w.Receipt.HasValue ? "effect" :
                    now > w.Deadline ? "expired" : remaining > .35f ? "interrupted" : "cast-ended");
                continue;
            }
            if (!live && actor is { IsDeadOrDestroyed: false, IsAlly:false })
            {
                var offset = actor.Position - pos;
                if (float.IsFinite(offset.LengthSq()) && offset.LengthSq() > .0001f)
                    w.Bearing = Angle.FromDirection(offset).Rad;
            }
            Add(w.Bearing, MathF.PI / 4);
            if (w.Action == EoGazeGuard.FitterFear && w.Receipt == null) HasUnsettledFear = true;
            if (remaining < soonest) { _primary = w; soonest = remaining; }
        }
        if (_eyes.Count == 0) return Current = null;
        float angle = Choose(Current?.Heading ?? facing);
        return Current = new Turn(angle, _primary?.Action ?? 0, _eyes.Count, Margin(angle),
            _primary != null ? soonest : anonymous);
    }
}
