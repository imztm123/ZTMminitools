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
                                  zone == 1107 && floor is >= 81 and <= 89);

    internal static bool AllowCast(ushort zone, uint nameId, uint action) =>
        zone switch
        {
            1107 => action == 32772 ? nameId == 12220 : action is >= 32732 and <= 32780,
            1108 => action is >= 32873 and <= 32937 or 33200,
            _ => false
        };

    internal static bool Inject(AIHints hints, WorldState world) => InjectFloor(hints,world,3,true);

    // Ordinary floors only. AutoHints drops large circles as raidwides and
    // assigns 3m to all donut holes. Only supplement verified local casts.
    internal static bool AdditionalCast(uint dungeon,uint action) => dungeon switch
    {
        2 => action is 12415 or 12432,
        3 => action is 32410 or 32444 or 32452 or 32467 or 32470 or 32979 or 33043 or 33186,
        4 => action is 42523 or 42748 or 43133 or 44732 or 44758,
        _ => false
    };

    internal static bool InjectFloor(AIHints hints, WorldState world, uint dungeon, bool highOrthos)
    {
        bool wide = false;
        bool changed = false;
        bool hasLos = hints.ForbiddenZones.Exists(z => z.shapeDistance is SDDeepDungeonLOS);
        foreach (var a in world.Actors)
        {
            if (a.Type is not (ActorType.Enemy or ActorType.Helper) || a.IsDestroyed ||
                a.CastInfo is not { EventHappened:false } cast || !cast.IsSpell() ||
                !(cast.NPCRemainingTime > 0 && float.IsFinite(cast.NPCRemainingTime)) ||
                (a.IsDead && cast.Action.ID != 32874)) continue;
            if (a.IsAlly && !(highOrthos && world.CurrentZone == 1108 && cast.Action.ID == 32874 &&
                a.NameID == 12223 && (a.IsDead || !a.IsTargetable))) continue;
            bool supplement=AdditionalCast(dungeon,cast.Action.ID);
            if (!supplement && !(highOrthos && AllowCast(world.CurrentZone,a.NameID,cast.Action.ID))) continue;
            if (hasLos && dungeon==3 && cast.Action.ID is 32410 or 32452 or 32467 or 32470 or 32878 or 33043) continue;
            changed=true;
            wide |= Add(hints, a.InstanceID, cast.Action.ID, a.Position, cast.LocXZ,
                cast.Rotation, world.FutureTime(cast.NPCRemainingTime));
        }
        if (changed) hints.ForbiddenZones.Sort(static (x,y) => x.activation.CompareTo(y.activation));
        return wide;
    }

    internal static ShapeDistance? Shape(uint action, WPos origin, Angle rotation) => action switch
    {
        12415 => new SDDonut(origin,9.5f,41),
        12432 or 32444 => new SDDonut(origin,8,30),
        32979 => new SDDonut(origin,8,44),
        33186 => new SDDonut(origin,8,60),
        32410 => new SDCircle(origin,40),
        32452 => new SDCircle(origin,60),
        32467 or 32470 => new SDCircle(origin,30),
        33043 => new SDCircle(origin,50),
        42523 => new SDCircle(origin,45),
        43133 => new SDCircle(origin,46),
        42748 => new SDDonut(origin,10,40),
        44732 => new SDDonut(origin,5,30),
        44758 => new SDDonut(origin,5,60),
        // EO 81-89. Action.TargetArea uses the ground marker. Self-centred abilities
        // use the live caster and the actual cast heading, including rotated sweeps.
        32732 => new SDCircle(origin,40),
        32734 => new SDCone(origin,40,rotation,60f.Degrees()),
        32735 or 32773 or 32780 => new SDCircle(origin,5),
        32739 or 32768 => new SDCircle(origin,12),
        32740 => new SDCone(origin,14,rotation,45f.Degrees()),
        32743 => new SDCone(origin,20,rotation,30f.Degrees()),
        32744 or 32750 or 32758 => new SDCircle(origin,6),
        32749 => new SDCone(origin,6,rotation,45f.Degrees()),
        32756 => new SDRect(origin,rotation,55,0,5),
        32759 => new SDCone(origin,6,rotation,60f.Degrees()),
        32774 => new SDCircle(origin,15),
        32775 => new SDDonut(origin,7,30),
        32776 or 32777 => new SDCone(origin,30,rotation,105f.Degrees()),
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
        var origin = action is 32735 or 32739 or 32750 or 32758 or 32773 or 32780 or 32895 or 32899 or 32928
            ? location : caster;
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
        return action is 32732 or 32772 or 32878 or 32895;
    }

    internal static bool NativeMatch(ShapeDistance existing,WPos at,ShapeDistance expected,WPos origin)
    {
        // Source 0 is shared by unrelated casts. Compare geometry, not just distance at the anchor.
        if (existing is SDDonut)
        {
            var inner = existing.Distance(at);
            // AutoHints assumes 3 m. A different known inner radius belongs to another cast.
            if (Math.Abs(inner - 3) >= 0.05f && Math.Abs(inner - expected.Distance(origin)) >= 0.05f) return false;
        }
        else if (Math.Abs(existing.Distance(at)-expected.Distance(origin)) >= 0.05f) return false;

        float radius = existing is SDDonut ? 65 : 5;
        for (int i = 0; i < 8; ++i)
        {
            var delta = (45f * i).Degrees().ToDirection() * radius;
            if (Math.Abs(existing.Distance(at + delta) - expected.Distance(origin + delta)) >= 0.05f)
                return false;
        }
        return true;
    }

    private static readonly ArenaBoundsSquare Large = new(70f, allowObstacleMap:true);

    internal static EncounterPlanningSnapshot? Capture(ushort zone, DateTime time, WPos player, AIHints hints,
        bool wide, WorldState? world=null)
    {
        var s = EncounterPlanningSnapshot.CaptureLocalHazards(zone,time,player,hints);
        if (s == null) return null;
        // The normal 30m half-grid may have no exit at all from a 40-60m blast.
        // Only expand local sampling, never enlarge a boss arena or an AoE.
        float depth=0;
        for (int i=0; i<s.Hazards.Length; ++i)
        {
            var hazard=s.Hazards[i];
            if (hazard.Shape is not SDCircle) continue;
            depth=MathF.Max(depth,-hazard.Shape.Distance(player));
            if (zone==1108 && hazard.SourceId!=0 && world?.Actors.Find(hazard.SourceId) is
                { CastInfo: { EventHappened:false } cast } source && cast.Action.ID==32874 &&
                MathF.Abs(hazard.Shape.Distance(source.Position)+10f)<0.01f)
            {
                s.Hazards[i] = hazard with { Geometry = new EncounterHazardGeometry(
                    LocalDodgeSafety.Drone,source.Position.X,source.Position.Z,OuterRadius:10f) };
            }
        }
        return wide || depth>=20f
            ? s with { Arena = depth>=42f ? Large : Wide, ArenaCenter = player.Rounded(10f) } : s;
    }
}
