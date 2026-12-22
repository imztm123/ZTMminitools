namespace DeepDungeon.Fsd.Core;

public readonly record struct NaturalPassageAccelerationSnapshot(bool EntryWindowOpen, bool PassageOpen, int PoisonfruitStock, bool PoisonfruitAttemptedThisFloor, int MazerootStock, bool MazerootAttemptedOrAdopted, bool CanDispatch, bool PassageDispatchSafe, bool PtStoneSupported, bool PtStoneUsableThisFloor);
