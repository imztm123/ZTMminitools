using DeepDungeon.Fsd.Core;

namespace DeepDungeon.Fsd.Dalamud.Runtime;

public readonly record struct RunFloorCandidateFact(int RoomIndex, RawWorldPosition Position, double PosteriorWeight, bool DirectSightSuccessor);
