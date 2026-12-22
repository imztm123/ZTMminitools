using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Runtime;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

internal readonly record struct FloorItemUseResolution(PendingFloorItemUse Pending, FloorItemUseConfirmationDecisionKind Decision, int CurrentCount);
