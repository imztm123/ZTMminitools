#nullable enable
using System;
using BossMod;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Coord;

internal static class EoHighFloorHints
{
    private static readonly ArenaBoundsSquare Wide = new(50f, allowObstacleMap:true);

    internal static bool Applies(ushort zone, uint dungeon, int floor, bool boss) =>
        dungeon == 3 && !boss && (zone == 1108 && floor is >= 91 and <= 98 ||
                                  zone == 1107 && floor is >= 86 and <= 89);

    internal static bool AllowCast(ushort zone, uint nameId, uint action) =>
        zone == 1107 ? nameId == 12220 && action == 32772 : zone == 1108 && action != 32772;

    internal static bool Inject(AIHints hints, WorldState world)
    {
        bool wide = false;
        foreach (var a in world.Actors)
        {
            if (a.Type is not (ActorType.Enemy or ActorType.Helper) || a.IsAlly ||
                a.CastInfo is not { EventHappened:false } cast || !cast.IsSpell() ||
                cast.NPCRemainingTime <= 0 || (a.IsDead && cast.Action.ID != 32874)) continue;
            if (!AllowCast(world.CurrentZone, a.NameID, cast.Action.ID)) continue;
            wide |= Add(hints, a.InstanceID, cast.Action.ID, a.Position, cast.LocXZ,
                cast.Rotation, world.FutureTime(cast.NPCRemainingTime));
        }
        hints.ForbiddenZones.Sort(static (x,y) => x.activation.CompareTo(y.activation));
        return wide;
    }

    internal static ShapeDistance? Shape(uint action, WPos origin, Angle rotation) => action switch
    {
        32772 => new SDCircle(origin,22), // Orthos Wraith: 20m Scream plus tracking buffer
        32878 => new SDCircle(origin,30),
        32877 or 32874 => new SDCircle(origin,10),
        32876 => new SDDonut(origin,8,40),
        32884 => new SDCone(origin,50,rotation,60f.Degrees()),
        33200 => new SDCone(origin,40,rotation,90f.Degrees()),
        32873 => new SDRect(origin,rotation,40,0,2.5f),
        32900 => new SDRect(origin,rotation,40,0,2),
        32899 => new SDCircle(origin,6),
        32921 => new SDCone(origin,35,rotation,30f.Degrees()),
        32922 => new SDCircle(origin,12),
        32913 => new SDCone(origin,40,rotation,30f.Degrees()),
        32880 => new SDCone(origin,20,rotation,135f.Degrees()),
        32906 or 32907 or 32923 => new SDCone(origin,30,rotation,60f.Degrees()),
        32908 => new SDCone(origin,7,rotation,45f.Degrees()),
        32909 => new SDCircle(origin,9),
        32910 => new SDDonut(origin,8,30),
        32893 => new SDCone(origin,8,rotation,60f.Degrees()),
        32895 => new SDCircle(origin,25),
        32928 => new SDCircle(origin,5),
        _ => null
    };

    // AutoHints uses Source=0 and LocXZ, including for caster-centred casts.
    // Replace only the corresponding shape at the same activation and anchor.
    internal static bool Add(AIHints hints, ulong source, uint action, WPos caster, WPos location,
        Angle rotation, DateTime activation)
    {
        var origin = action is 32895 or 32899 or 32928 ? location : caster;
        var shape = Shape(action,origin,rotation);
        if (shape == null) return false;
        var zones = hints.ForbiddenZones;
        bool replacedNative = false;
        for (int i = zones.Count - 1; i >= 0; --i)
        {
            var z = zones[i];
            if (Math.Abs((z.activation - activation).TotalMilliseconds) > 5 ||
                z.shapeDistance.GetType() != shape.GetType()) continue;
            if (z.Source == source)
                zones.RemoveAt(i);
            else if (!replacedNative && z.Source == 0 && NativeMatch(z.shapeDistance, location, shape, origin))
            {
                zones.RemoveAt(i);
                replacedNative = true;
            }
        }
        hints.AddForbiddenZone(shape,activation,source,singleImpact:true);
        return action is 32772 or 32878 or 32895;
    }

    private static bool NativeMatch(ShapeDistance existing,WPos at,ShapeDistance expected,WPos origin)
    {
        // Source 0 is shared by unrelated casts. Compare geometry, not just distance at the anchor.
        if (existing is SDDonut)
        {
            var inner = existing.Distance(at);
            if (Math.Abs(inner - 3) >= 0.05f && Math.Abs(inner - 8) >= 0.05f) return false;
        }
        else if (Math.Abs(existing.Distance(at)-expected.Distance(origin)) >= 0.05f) return false;

        float radius = existing is SDDonut ? 42 : 5;
        for (int i = 0; i < 8; ++i)
        {
            var delta = (45f * i).Degrees().ToDirection() * radius;
            if (Math.Abs(existing.Distance(at + delta) - expected.Distance(origin + delta)) >= 0.05f)
                return false;
        }
        return true;
    }

    internal static EncounterPlanningSnapshot? Capture(ushort zone, DateTime time, WPos player, AIHints hints, bool wide)
    {
        var s = EncounterPlanningSnapshot.CaptureLocalHazards(zone,time,player,hints);
        return wide && s != null ? s with { Arena = Wide, ArenaCenter = player.Rounded(10f) } : s;
    }
}
