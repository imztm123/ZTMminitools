using DeepDungeon.Fsd.Core;
using FFXIVClientStructs.FFXIV.Client.Game.Object;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

internal readonly record struct FloorChestEvidence(FloorObjectEvidence Object, FloorChestKind Kind, bool NativeStateAvailable, NativeTreasureCompletionKind NativeCompletionKind, Treasure.TreasureState State, Treasure.TreasureFlags Flags);
