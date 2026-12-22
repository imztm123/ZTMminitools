namespace DeepDungeon.Fsd.Core;

public readonly record struct SightResearchSnapshot(bool StableFloor, IntuitionFloorResolution IntuitionResolution, bool ExactHoardIndicatorAvailable, bool AcceptedIncomingEdgeKnown, bool SightUseBlocked, int SightStock, int MazerootStock, bool RevealDispatchedThisFloor, bool AuthoritativeRevealConfirmed, bool MazerootSupported, bool MazerootUsableThisFloor, bool BandedHoardEvidenceAvailable = false, bool SightActive = false);
