namespace DeepDungeon.Fsd.Core;

public readonly record struct FloorObjectEvidenceRefreshSnapshot(long NowMs, long LastRefreshMs, long InvalidationVersion, long ConsumedInvalidationVersion, bool HasSnapshot, long RefreshIntervalMs);
