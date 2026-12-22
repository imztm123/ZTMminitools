using System.Numerics;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;

namespace DeepDungeon.Fsd.Dalamud;

internal readonly record struct ChestInteractionTarget(Vector3 Position, FloorChestKind Kind);
