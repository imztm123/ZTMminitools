using DeepDungeon.Fsd.Core;

namespace DeepDungeon.Fsd.Dalamud.Runtime;

public readonly record struct RunFloorVisibleChestFact(int RoomIndex, RawWorldPosition Position, RunFloorVisibleChestKind Kind);
