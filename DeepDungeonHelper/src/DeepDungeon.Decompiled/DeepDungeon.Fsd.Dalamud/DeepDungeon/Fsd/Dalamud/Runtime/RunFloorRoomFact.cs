using DeepDungeon.Fsd.Core;

namespace DeepDungeon.Fsd.Dalamud.Runtime;

public readonly record struct RunFloorRoomFact(int RoomIndex, uint ConnectionFlags, RawWorldPosition Center);
