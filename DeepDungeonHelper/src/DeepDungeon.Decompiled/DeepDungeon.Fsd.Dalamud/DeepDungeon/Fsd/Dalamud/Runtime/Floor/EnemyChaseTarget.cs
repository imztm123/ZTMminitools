using System.Numerics;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

internal readonly record struct EnemyChaseTarget(ulong GameObjectId, Vector3 LivePosition);
