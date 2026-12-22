namespace DeepDungeon.Fsd.Core;

public readonly record struct NaturalRevealInventorySnapshot(bool BaselineEstablished, int PreviousSightCount, int PreviousMazerootCount, int CurrentSightCount, int CurrentMazerootCount, bool FsdRevealAlreadyOwned, bool MazerootSupported);
