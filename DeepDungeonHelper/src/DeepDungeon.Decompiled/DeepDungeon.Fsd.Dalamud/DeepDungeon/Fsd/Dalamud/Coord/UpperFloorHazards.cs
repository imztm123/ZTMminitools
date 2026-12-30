#nullable enable
using System;
using System.Collections.Generic;
using BossMod;

namespace DeepDungeon.Fsd.Dalamud.Coord;

// Extra ordinary-floor hints. Only documented bindings go here; the same spell name or
// a consecutive action number is not enough. Keeps EO's own high-floor adapter scoped.
internal sealed class UpperFloorHazards
{
    private readonly record struct Follow(uint First, uint Next, byte Count, DateTime Until, uint Sequence, WPos Origin, Angle Facing);
    private readonly Dictionary<ulong, Follow> _follow = new();
    private readonly List<ulong> _expired = new();
    private readonly Dictionary<ulong, (uint Action, DateTime Seen, string Phase, DateTime LastNote)> _seen = new();
    private readonly Queue<object> _trace = new();
    private readonly List<AIHints.ForbiddenZone> _original = new();
    private bool _degraded;
    private ushort _zone;
    private byte _floor;
    private uint _dungeon;
    internal bool TryReadTrace(out object? item) => _trace.TryDequeue(out item);

    internal void EndSession()
    {
        Reset();
        _trace.Clear();
    }

    internal void Reset()
    {
        _dungeon = _zone = _floor = 0;
        _follow.Clear();
        _seen.Clear();
        _original.Clear();
        _degraded = false;
    }

    internal void Begin(ushort zone, uint dungeon, byte floor)
    {
        if (zone == _zone && dungeon == _dungeon && floor == _floor) return;
        Reset();
        if (floor < (dungeon == 1 ? 101 : 51) ||
            !DungeonGazeCatalog.InScope(zone, dungeon, floor, false, out bool boss) || boss) return;
        _dungeon = dungeon;
        _zone = zone;
        _floor = floor;
    }

    private void Report(Actor actor, uint action, string phase, float distance, WPos local, bool? inTargets = null,
        float? seconds = null, uint following = 0, int? zoneCount = null)
    {
        static float? Value(float? x) => x is float f && float.IsFinite(f) ? f : null;
        var cast = actor.CastInfo;
        if (cast?.Action.ID != action) cast = null;
        if (_trace.Count == 48) _trace.Dequeue();
        _trace.Enqueue(new
        {
            phase, dungeon = _dungeon, floor = _floor, territory = _zone,
            source = actor.InstanceID, nameId = actor.NameID, oid = actor.OID, actionId = action,
            dead = actor.IsDead, inCombat = actor.InCombat, facing = Value(actor.Rotation.Rad),
            dx = Value(actor.Position.X-local.X), dz = Value(actor.Position.Z-local.Z),
            castRotation = Value(cast?.Rotation.Rad), markX = Value(cast?.LocXZ.X-local.X),
            markZ = Value(cast?.LocXZ.Z-local.Z), zones = zoneCount,
            distance, inTargets, seconds, following
        });
    }

    // Bind the next wave to the actual first hit. Never infer its timestamp from
    // the tooltip. Abandon on replacement, death, zoning or a missed follow-up.
    internal void Effect(Actor a, uint id, uint sequence, DateTime now, WPos local, bool? inTargets)
    {
        if (_zone == 0 || _degraded || a.IsAlly && !PostDeath(_zone,a.NameID,id) && !(_zone==1108 && a.NameID==12223 && id==32874)) return;
        float distance = (a.Position-local).Length();
        if (!float.IsFinite(distance)) return;
        bool tracked = _seen.TryGetValue(a.InstanceID, out var seen) && seen.Action == id;
        if (_follow.TryGetValue(a.InstanceID, out var prev))
        {
            if (sequence != 0 && sequence == prev.Sequence) return;
            if (prev.Next == id)
            {
                if (prev.Count > 1) _follow[a.InstanceID] = prev with { Count = (byte)(prev.Count-1), Sequence=sequence };
                else _follow.Remove(a.InstanceID);
                Report(a,id,"follow-up-effect",distance,local,inTargets);
                return;
            }
        }
        uint next = (_zone, a.NameID, id) switch
        {
            (1104, 12179, 32491) => 32494,
            (1104, 12179, 32492) => 32493,
            (1106, 12202, 33193) => 32654,
            (1106, 12203, 33195) => 32680,
            (1107, 12215, 32748) => 32749,
            (1287, 14182, 42516) => 42517,
            (1287, 14178, 42214) => 42215,
            (1287, 14178, 42216) => 42217,
            (1288, 14193, 42578) => 42749,
            (1288, 14193, 42748) => 42746,
            (1288, 14198, 44759) => 44760,
            _ => 0
        };
        if (next != 0 && !a.IsDead)
        {
            _follow[a.InstanceID] = new(id, next, next == 44760 ? (byte)3 : (byte)1,
                now.AddSeconds(next is 44760 or 32680 ? 5 : 2.5), sequence, a.Position, a.Rotation);
        }
        if (tracked || next != 0 || id is 32738 or 33188 or 33181 or 32991 or 12414 or 44342 or 44507 or
            44346 or 44348 or 7063 or 12437 or 12460 or 33195 or 32680 or 32762 or 32761 or 32737)
            Report(a,id,"effect",distance,local,inTargets,following:next);
    }

    private static ShapeDistance? NextShape(in Follow wave, Actor a) => wave.Next switch
    {
        32494 => new SDCone(wave.Origin,12,wave.Facing+180f.Degrees(),90f.Degrees()),
        32493 => new SDCone(wave.Origin,12,wave.Facing,90f.Degrees()),
        32654 => new SDCone(a.Position,6,a.Rotation,60f.Degrees()),
        32680 => new SDCircle(a.Position,52),
        32749 => new SDCone(a.Position,6,a.Rotation,45f.Degrees()),
        42749 => new SDDonut(wave.Origin,10,40),
        42746 => new SDCircle(wave.Origin,10),
        42517 => new SDDonut(a.Position,5,10),
        42215 => new SDCone(wave.Origin,30,wave.Facing+90f.Degrees(),90f.Degrees()),
        42217 => new SDCone(wave.Origin,30,wave.Facing-90f.Degrees(),90f.Degrees()),
        44760 => new SDCone(a.Position,8,a.Rotation,90f.Degrees()),
        _ => null
    };

    internal static bool PostDeath(ushort zone, uint name, uint action) => (zone,name,action) is
        (1104,12180,32496) or (1288,14195,42771) or (1290,14219,44350);

    // Large avoidable local attacks exceed the generic 30m "raidwide" cutoff.
    // Type 5 adds the caster hitbox; type 2 does not. Use the real caster origin.
    internal static float LargeRadius(ushort zone, uint name, uint action, float hitbox)
    {
        float r = float.IsFinite(hitbox) ? Math.Clamp(hitbox, 0, 15) : 0;
        return (zone, name, action) switch
        {
            (601,5404,6372) => 30,
            (784,7357,12220) => 60+r,
            (784,7359,12225) => 40,
            (784,7360,12227) => 40+r,
            (775,7373,12458) => 40+r,
            (785,7389,12298) => 50+r,
            (1106,12209,33194) => 40,
            (1106,12203,32680) => 50+r,
            (1286,14168,42144) or (1287,14181,42512) => 40,
            _ => 0
        };
    }

    internal static ShapeDistance? Shape(ushort zone, uint name, uint id, WPos at, Angle rotation) =>
        (zone, name, id) switch
        {
            // Listed as circles in Action but are donuts. Use the conservative
            // 3m core when no exact inner radius is available in the omen.
            (606,5470,7079) or (607,5415,7082) => new SDDonut(at,3,30),
            (775,7374,12462) => new SDDonut(at,7,21),
            (1104,12180,32496) => new SDCircle(at,8),
            (1286,14173,44729) => new SDDonut(at,8,25),
            (1286,14167,42091) => new SDDonutSector(at,3,30,rotation,135f.Degrees()),
            (1287,14186,44746) => new SDCone(at,10,rotation,45f.Degrees()),
            (1288,14195,42771) => new SDCircle(at,20),
            (1290,14219,44350) => new SDCircle(at,18),
            (1290,14221,44354) => new SDRect(at,rotation,60,0,4),
            _ => null
        };
    private static bool Tracked(ushort zone, uint action) => (zone,action) switch
    {
        (601,6372) or (605,6973 or 7063) or (606 or 607, 7070 or 7078 or 7079 or 7082 or 7084) => true,
        (774 or 784 or 775 or 785, 12220 or 12225 or 12227 or 12298 or 12417 or 12438 or 12458 or 12462) => true,
        (>=1104 and <=1108, 32491 or 32492 or 32496 or 32500 or 32656 or 32660 or 32680 or 32708 or 32709 or 32710 or
            32731 or 32737 or 32748 or 32749 or 32761 or 32762 or 32874 or 32896 or 32915 or 32931 or 32937 or 33193 or 33194 or 33195) => true,
        (>=1286 and <=1290, 42091 or 42144 or 42214 or 42216 or 42512 or 42516 or 42578 or 42748 or
            42771 or 44339 or 44340 or 44342 or 44345 or 44347 or 44349 or 44350 or 44354 or 44355 or
            44508 or 44509 or 44510 or 44729 or 44746 or 44759 or 44782) => true,
        _ => false
    };

    private static void Insert(AIHints h, Actor a, ShapeDistance shape, DateTime when, bool impact)
    {
        // Keep unrelated native hints (including untagged AOEs at the same time).
        var zones = h.ForbiddenZones;
        for (int i = zones.Count - 1; i >= 0; --i)
        {
            var z = zones[i];
            if (z.Source != 0 && z.Source != a.InstanceID) continue;
            if (impact && Math.Abs((z.activation - when).TotalMilliseconds) > 5) continue;
            if (!impact && z.SingleImpact) continue;
            if (shape is SDDonutSector && z.shapeDistance is SDDonut ring &&
                MathF.Abs(ring.Distance(a.Position) - 3) < .03f &&
                MathF.Abs(ring.Distance(a.Position + new WDir(35,0)) - 5) < .03f)
            {
                zones.RemoveAt(i); // Earthen Auger has a rear opening
                break;
            }
            if (z.shapeDistance.GetType() != shape.GetType() ||
                !EoHighFloorHints.NativeMatch(z.shapeDistance, a.Position, shape, a.Position)) continue;
            if (shape is SDDonut && Math.Abs(z.shapeDistance.Distance(a.Position)-shape.Distance(a.Position)) > .05f)
                zones.RemoveAt(i);
            else return;
            break;
        }
        h.AddForbiddenZone(shape,when,a.InstanceID,singleImpact:impact);
    }

    internal bool Inject(AIHints hints, WorldState world, Actor player,
        Func<float> speed, Func<Actor,Actor,bool>? hasCover = null)
    {
        if (_zone == 0 || world.CurrentZone != _zone || player.IsDead)
        {
            if (player.IsDead) _follow.Clear();
            return false;
        }
        if (_degraded) return false;
        _original.AddRange(hints.ForbiddenZones);
        try
        {
            return Apply(hints, world, player, speed, hasCover);
        }
        catch (Exception error)
        {
            // A missing optional terrain/movement input cannot erase a working
            // boss or ordinary-floor dodge. Retry only after a scope change.
            hints.ForbiddenZones.Clear();
            hints.ForbiddenZones.AddRange(_original);
            _degraded = true;
            if (_trace.Count == 48) _trace.Dequeue();
            _trace.Enqueue(new { phase = "supplement-failed", dungeon = _dungeon, floor = _floor,
                error = error.GetType().Name, preserved = _original.Count });
            return false;
        }
        finally { _original.Clear(); }
    }

    private bool Apply(AIHints hints, WorldState world, Actor player,
        Func<float> speed, Func<Actor,Actor,bool>? hasCover)
    {
        bool wide = false, changed = false;
        var at = world.CurrentTime;
        var local = player.Position;
        int original = hints.ForbiddenZones.Count;
        bool hasLos = hints.ForbiddenZones.Exists(static h => h.shapeDistance is SDDeepDungeonLOS);
        foreach (var a in world.Actors)
        {
            if (a.Type is not (ActorType.Enemy or ActorType.Helper) || a.IsDestroyed ||
                a.CastInfo is not { EventHappened:false } cast || !cast.IsSpell() ||
                !(cast.NPCRemainingTime > 0 && cast.NPCRemainingTime < 60)) continue;
            uint id = cast.Action.ID;
            if (!Tracked(_zone,id)) continue;
            // ClassifyTarget may stop returning Enemy after death/untargetability.
            // Only accept that exception with an exact territory + name + spell tuple.
            if ((a.IsDead || a.IsAlly) && !(PostDeath(_zone,a.NameID,id) && (a.IsDead || !a.IsTargetable))) continue;
            float distance = (a.Position - local).Length();
            if (!float.IsFinite(distance) || !float.IsFinite(cast.Rotation.Rad)) continue;
            float radius = LargeRadius(_zone, a.NameID, id, a.HitboxRadius);
            var shape = Shape(_zone, a.NameID, id, a.Position, cast.Rotation);
            string phase = "observed";
            if (radius > 0)
            {
                bool canHide = id is 12225 or 12227 or 12458 or 32680 or 33194;
                if (canHide && hasLos) phase = "module-cover";
                else if (distance > radius + 18) phase = "distant";
                else if (canHide && hasCover?.Invoke(a, player) == true) phase = "sheltered";
                else if ((original > 0 || changed || _follow.Count > 0 && !_follow.ContainsKey(a.InstanceID)) &&
                    !Reachable(radius,distance,speed(),cast.NPCRemainingTime))
                    phase = "unreachable-overlap";
                else
                {
                    shape = new SDCircle(a.Position,radius);
                    wide = true;
                }
            }
            if (shape != null)
            {
                Insert(hints,a,shape,world.FutureTime(cast.NPCRemainingTime),true);
                phase = "covered";
                changed = true;
            }
            bool report = !_seen.TryGetValue(a.InstanceID, out var memo) || memo.Action != id ||
                (at - memo.Seen).TotalSeconds > .7 || memo.Phase != phase && (at-memo.LastNote).TotalMilliseconds >= 300;
            if (report)
                Report(a,id,phase,distance,local,seconds:cast.NPCRemainingTime,zoneCount:hints.ForbiddenZones.Count);
            _seen[a.InstanceID] = (id,at,report ? phase : memo.Phase,report ? at : memo.LastNote);
        }
        if (_follow.Count > 0)
        {
            _expired.Clear();
            foreach (var (source,wave) in _follow)
            {
                if (at >= wave.Until || world.Actors.Find(source) is not { IsDead:false, IsAlly:false, IsDestroyed:false } a ||
                    (a.CastInfo is { EventHappened:false } cast && cast.Action.ID != wave.Next &&
                    cast.Action.ID != wave.First))
                {
                    _expired.Add(source);
                    continue;
                }
                // Never demand the opposite side while the preceding cast is still
                // published, or duplicate a real second cast under its own timer.
                if (a.CastInfo?.Action.ID == wave.First ||
                    a.CastInfo?.Action.ID == wave.Next && wave.Next is 32680 or 32749) continue;
                if (wave.Next == 32680)
                {
                    if (hints.ForbiddenZones.Count > 0 || hasCover?.Invoke(a,player) == true) continue;
                    wide = true;
                }
                if (NextShape(wave,a) is not { } shape) continue;
                Insert(hints,a,shape,default,false);
                changed = true;
            }
            foreach (var source in _expired) _follow.Remove(source);
        }
        if (changed) hints.ForbiddenZones.Sort(static (x,y) => x.activation.CompareTo(y.activation));
        return wide;
    }

    internal static bool Reachable(float radius, float distance, float speed, float remaining) =>
        distance >= radius || float.IsFinite(speed) && speed > 0 &&
        distance + speed * Math.Max(0, remaining - .15f) >= radius + .6f;
}
