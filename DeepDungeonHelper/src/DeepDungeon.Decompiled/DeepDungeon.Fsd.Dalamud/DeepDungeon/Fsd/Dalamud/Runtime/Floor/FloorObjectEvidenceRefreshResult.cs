namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

internal readonly record struct FloorObjectEvidenceRefreshResult(bool Attempted, bool WasInvalidated, bool MaterialChanged, bool ScanCompleted, FloorObjectEvidenceSnapshot? Snapshot);
