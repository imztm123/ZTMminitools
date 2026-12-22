namespace DeepDungeon.Fsd.Core;

public readonly record struct EvidenceVersionAcknowledgement(long ReconciledVersion, bool RefreshPending);
