using System.Numerics;

namespace DeepDungeon.Fsd.Core;

public readonly record struct PassageSearchPoint(int Room, Vector3 Position, int Door = 0);
