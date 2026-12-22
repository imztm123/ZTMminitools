namespace DeepDungeon.Fsd.Core;

public readonly record struct FarmingSessionDecision(bool CountCycle, int NextFloor, bool DeleteOwnedSave, bool RecoverFailure, string Error);
