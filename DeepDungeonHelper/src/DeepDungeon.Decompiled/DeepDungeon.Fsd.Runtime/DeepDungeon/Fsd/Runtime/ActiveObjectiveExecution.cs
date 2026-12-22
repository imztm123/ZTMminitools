using DeepDungeon.Fsd.Core;

namespace DeepDungeon.Fsd.Runtime;

public readonly record struct ActiveObjectiveExecution(ObjectiveIdentity Identity, FloorObjectiveKind Kind, bool Required, RoomObjectiveCategory Category);
