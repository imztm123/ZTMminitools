using System.Numerics;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;

namespace DeepDungeon.Fsd.Dalamud.Coord;

internal readonly record struct ObjectiveSite(int Id, ObjectiveSiteKind Kind, int RoomIndex, Vector3 Position, float Value, float TaskCost, ObjectiveSiteStatus Status, string? Reason = null, FloorChestKind Chest = FloorChestKind.Bronze, string Key = "", ulong ActorId = 0uL);
