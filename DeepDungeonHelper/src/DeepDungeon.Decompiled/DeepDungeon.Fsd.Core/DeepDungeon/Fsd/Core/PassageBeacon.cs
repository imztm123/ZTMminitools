using System.Numerics;

namespace DeepDungeon.Fsd.Core;

public readonly record struct PassageBeacon(ulong ActorId, uint BaseId, ushort State, int Room, Vector3 Position);
