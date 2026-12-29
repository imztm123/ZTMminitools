#nullable enable
using System;
using System.Collections.Generic;
using BossMod;

namespace DeepDungeon.Fsd.Dalamud.Coord;

// Gaze casts are directional constraints, not places to run away from. Include neutral
// casters and simultaneous casts even when no ground AOEs were captured this frame.
internal sealed class EoGazeGuard
{
    internal readonly record struct Turn(float Heading, uint Action, int Count, float Margin, float Remaining);
    private readonly List<(float Bearing, float Width)> _eyes = new();
    private const float Lead = 1.15f;
    // Naked Soul has a 3s cast and is followed by Swinge. Turn early enough
    // for the native facing to settle before the cast snapshot.
    private const float SphinxLead = 2.45f;
    internal const uint FitterFear = 32896;
    private const float FitterLead = 2.8f;
    private const double FitterSettle = 1.35;
    internal ulong Source { get; private set; }
    internal DateTime? FearReceiptUtc { get; private set; }
    internal float? FacingAtReceipt { get; private set; }

    public void ObserveEffect(ulong source,uint action,DateTime now,float? localHeading)
    {
        if (action != FitterFear || source == 0 || source != Source || Current?.Action != action ||
            FearReceiptUtc.HasValue || now > _until) return;
        // The two observed hits applied Confusion about 1.11 s after the
        // action-effect event. Do not unlock attacks as soon as the cast vanishes.
        FearReceiptUtc=now;
        FacingAtReceipt=localHeading is float angle && float.IsFinite(angle) ? angle : null;
        _until=now.AddSeconds(FitterSettle);
    }

    private static float LeadTime(ushort zone,uint id) => (zone,id) switch
    {
        (1108,FitterFear) => FitterLead,
        (1108,32915) => SphinxLead,
        _ => Lead
    };
    private const float Tail = 0.35f;
    private DateTime _until;
    private int _floor;
    internal Turn? Current { get; private set; }

    internal void Reset()
    {
        Current = null;
        _until = default;
        _floor = 0;
        Source=0;
        FearReceiptUtc=null;
        FacingAtReceipt=null;
        _eyes.Clear();
    }

    internal static float Range(ushort zone, uint action) => (zone, action) switch
    {
        (1107, 32761 or 32762) => 33, // Demon Eye, both variants
        (1107, 32731) => 5,
        (1107, 32737) => 20,
        (1108, 32896) => 30,
        (1108, 32915) => 20, // Naked Soul: conservatively face away within reach
        (1107 or 1108, 32721 or 32722 or 32723) => 60,
        _ => 0
    };

    private static float Difference(float a, float b) => MathF.Abs(MathF.IEEERemainder(a-b,MathF.Tau));

    private void Add(float bearing, float half)
    {
        if (!float.IsFinite(bearing) || !float.IsFinite(half) || half <= 0 || half > MathF.PI) return;
        for (int i=0; i<_eyes.Count; i++)
        {
            var other = _eyes[i];
            if (Difference(other.Bearing,bearing) > 0.01f) continue;
            _eyes[i]=(bearing,MathF.Max(other.Width,half));
            return;
        }
        _eyes.Add((bearing,half));
    }

    private float Margin(float heading)
    {
        float margin = MathF.PI;
        foreach (var eye in _eyes) margin = MathF.Min(margin,Difference(heading,eye.Bearing)-eye.Width);
        return margin;
    }

    // Prefer a full turn away. For opposing eyes, maximize the smallest
    // angular clearance. A stable previous direction breaks near ties.
    private float Choose(float facing)
    {
        if (_eyes.Count == 1) return MathF.IEEERemainder(_eyes[0].Bearing + MathF.PI, MathF.Tau);
        float best = facing, score = Margin(facing);
        for (int i=0;i<72;i++)
        {
            float angle = (i-36) * (MathF.Tau/72f);
            float m = Margin(angle);
            if (m > score + 0.0001f) { best = angle; score = m; }
        }
        return best;
    }

    internal Turn? Update(WorldState world, uint dungeon, int floor, bool boss, WPos pos, float facing,
        DateTime now, AIHints hints, DateTime hintsAt)
    {
        if (_floor != floor) Reset();
        if (!EoHighFloorHints.Applies(world.CurrentZone,dungeon,floor,boss) || !float.IsFinite(facing))
        {
            Reset();
            return null;
        }
        _floor = floor;
        _eyes.Clear();
        uint action = 0;
        ulong source = 0;
        float soonest = float.MaxValue;
        foreach (var actor in world.Actors)
        {
            if (actor.Type is not (ActorType.Enemy or ActorType.Helper) || actor.IsAlly || actor.IsDead ||
                actor.CastInfo is not { EventHappened:false } cast || !cast.IsSpell() ||
                !(cast.NPCRemainingTime > 0 && cast.NPCRemainingTime <= LeadTime(world.CurrentZone,cast.Action.ID))) continue;
            float radius = Range(world.CurrentZone,cast.Action.ID);
            var delta = actor.Position-pos;
            if (radius <= 0 || !float.IsFinite(delta.LengthSq()) || delta.LengthSq() > (radius+1)*(radius+1) || delta.LengthSq()<0.0001f) continue;
            Add(Angle.FromDirection(delta).Rad,MathF.PI/4);
            if (cast.NPCRemainingTime < soonest) { action = cast.Action.ID; source = actor.InstanceID; soonest = cast.NPCRemainingTime; }
        }
        if (hintsAt <= now && (now-hintsAt).TotalSeconds <= 0.35)
        {
            foreach (var (center, half, activation) in hints.ForbiddenDirections)
            {
                float remaining = (float)(activation-now).TotalSeconds;
                if (remaining < -Tail || remaining > Lead) continue;
                Add(center.Rad,half.Rad);
                soonest = MathF.Min(soonest,remaining);
            }
        }
        if (_eyes.Count == 0)
        {
            if (now >= _until) Current = null;
            return Current;
        }
        float heading = Choose(Current?.Heading ?? facing);
        // A generic direction can outlive the matching native cast by one
        // UI update. It must not shorten a confirmed fear's settlement window.
        if (action == 0 && Current is { Action:FitterFear } && now < _until)
            action=FitterFear;
        else if (source != Source || Current?.Action != action || now >= _until)
        {
            Source=source;
            FearReceiptUtc=null;
            FacingAtReceipt=null;
        }
        if (action != FitterFear || FearReceiptUtc == null)
            _until = now.AddSeconds(action==FitterFear && source!=0 && soonest<=0.55f ? FitterSettle : Tail);
        return Current = new Turn(heading,action,_eyes.Count,Margin(heading),soonest);
    }
}
