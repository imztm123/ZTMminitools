using DeepDungeon.Fsd.Core;

namespace DeepDungeon.Fsd.Dalamud.Runtime;

public readonly record struct RunFloorRoutePointFact(int RoomIndex, RawWorldPosition Position, RunFloorRoutePointKind Kind);
