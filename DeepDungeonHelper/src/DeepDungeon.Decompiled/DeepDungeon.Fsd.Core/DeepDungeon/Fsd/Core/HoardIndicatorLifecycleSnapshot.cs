namespace DeepDungeon.Fsd.Core;

public readonly record struct HoardIndicatorLifecycleSnapshot(bool HoardOpenedThisFloor, int FloorHoardBaseline, int ObservedHoardCount);
