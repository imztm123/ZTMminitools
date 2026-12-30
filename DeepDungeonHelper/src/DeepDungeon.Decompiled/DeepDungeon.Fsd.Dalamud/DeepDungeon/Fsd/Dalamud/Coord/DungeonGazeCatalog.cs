#nullable enable
using System;
using BossMod;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Runtime;

namespace DeepDungeon.Fsd.Dalamud.Coord;

internal enum GazeKind : byte { None, Circle, Cone, Target, Unconfirmed, Excluded }

internal readonly record struct GazeRule(GazeKind Kind, float Range, float HalfCone = 0, float Lead = 1.15f)
{
    internal static readonly GazeRule Watch = new(GazeKind.Unconfirmed, 0);
    internal static readonly GazeRule Ignore = new(GazeKind.Excluded, 0);
    internal static GazeRule Around(float range, float lead = 1.15f) => new(GazeKind.Circle, range, Lead: lead);
    internal static GazeRule Fan(float range, float half, float lead = 1.15f) => new(GazeKind.Cone, range, half, lead);

    internal bool Includes(float distanceSq, Angle rotation, float bearing, ulong target, ulong self)
    {
        if (!float.IsFinite(distanceSq) || distanceSq < 0.0001f || !float.IsFinite(bearing)) return false;
        // A selected player remains the target even if they move out of the initial cast range.
        if (Kind == GazeKind.Target) return self != 0 && self != 0xE0000000 && target == self;
        if (distanceSq > (Range + 1) * (Range + 1)) return false;
        return Kind == GazeKind.Circle || Kind == GazeKind.Cone && float.IsFinite(rotation.Rad) &&
            DeepDungeonGaze.Difference(rotation.Rad, bearing + MathF.PI) <= HalfCone + 0.001f;
    }
}

internal static class DungeonGazeCatalog
{
    // Validate independently of BossModule activation. Orbit and emergency runs may
    // have a real boss and a real cast before any BossModule has entered a phase.
    internal static bool InScope(ushort zone, uint dungeon, int floor, bool activeBossModule, out bool boss)
    {
        var kind = DeepDungeonFloorClassifier.Classify(dungeon, floor);
        boss = kind == DeepDungeonFloorKind.Boss;
        return (boss || kind == DeepDungeonFloorKind.Mob && !activeBossModule) &&
            zone != 1333 && DungeonCatalog.TryGetByTerritoryId(zone, out var data) && data.DungeonId == dungeon &&
            data.TerritoryFloorRanges.TryGetValue(zone, out var band) &&
            floor >= band.startFloor && floor <= band.endFloor;
    }

    internal static GazeRule Describe(uint dungeon, ushort zone, int floor, bool boss,
        uint action, uint nameId, float hitbox, bool otter)
    {
        // NameId here is the numeric BNpcName key, never a localized display string.
        // Watch records evidence only. It cannot create a turn without an independent live hint.
        if (boss)
            return (dungeon, floor, action) switch
            {
                (1, 50, 6403) => GazeRule.Around(40),
                (2, 20, 11900) => GazeRule.Around(50),
                (2, 50, 11922) => GazeRule.Around(40),
                _ => default
            };
        float radius = float.IsFinite(hitbox) ? Math.Clamp(hitbox, 0, 20) : 0;
        return (dungeon, action) switch
        {
            (1, 6351) when nameId == 4997 => new(GazeKind.Target, 25),
            (1, 6351) => GazeRule.Watch,
            (1, 6356) when nameId == 5003 => GazeRule.Fan(8.2f, MathF.PI / 4),
            (1, 6953) => GazeRule.Around(30),
            (1, 6356 or 6379 or 6939 or 6957 or 7034 or 6444 or 7043) => GazeRule.Watch,

            (2, 12322) => GazeRule.Around(30 + radius),
            (2, 12174) => GazeRule.Around(25),
            (2, 12357) => otter ? GazeRule.Ignore : GazeRule.Around(30 + radius),
            (2, 12416) => GazeRule.Around(40),
            (2, 12261) => GazeRule.Around(38 + radius),
            (2, 12442) => GazeRule.Around(30),
            (2, 6351 or 11973 or 12190 or 12397 or 12281) => GazeRule.Watch,

            (3, _) => EoGazeGuard.Describe(zone, action, nameId),

            (4, 44687 or 44782 or 44355) => GazeRule.Watch,
            // Forgiven Gluttony: normal 90-degree damaging cone, not a gaze.
            (4, 44746) => GazeRule.Ignore,
            _ => default
        };
    }

    internal static bool HasSingleTargetOrDisputedBinding(uint action) =>
        action is 6351 or 11973 or 7034 or 6444 or 32721 or 32722 or 32723;

    internal static bool BossHasGaze(uint dungeon, int floor) =>
        (dungeon, floor) is (1, 50) or (2, 20 or 50);
}
