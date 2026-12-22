namespace DeepDungeon.Fsd.Core;

public readonly record struct ObjectiveIdentity(long FloorGeneration, long ObjectiveId, int Attempt = 0);
