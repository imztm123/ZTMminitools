using DeepDungeon.Fsd.Core;

namespace DeepDungeon.Fsd.Runtime;

public readonly record struct RoomObjectiveKey(int RoomIndex, RoomObjectiveCategory Category, FloorObjectiveKind Kind);
