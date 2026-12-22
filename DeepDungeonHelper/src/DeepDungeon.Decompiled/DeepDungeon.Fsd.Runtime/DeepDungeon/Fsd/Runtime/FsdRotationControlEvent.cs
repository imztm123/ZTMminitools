namespace DeepDungeon.Fsd.Runtime;

public readonly record struct FsdRotationControlEvent(FsdRotationProvider Provider, bool Enabled, FsdRotationState Before, FsdRotationState After, bool Accepted, string Reason, uint DungeonId, byte Floor);
