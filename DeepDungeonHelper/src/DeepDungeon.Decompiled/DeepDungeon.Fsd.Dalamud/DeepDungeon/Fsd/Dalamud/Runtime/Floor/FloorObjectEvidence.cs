using System.Numerics;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

internal readonly record struct FloorObjectEvidence(ushort ObjectIndex, ulong GameObjectId, uint EntityId, uint BaseId, Vector3 Position, bool IsTargetable, string ObjectKind, byte NativeCurrentDistance, ushort SharedTimelineState = 0)
{
    internal uint? LanternArg { get; init; }
}
