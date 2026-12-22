namespace DeepDungeon.Fsd.Core;

public static class FloorObjectEvidenceRefreshPlanner
{
	public static FloorObjectEvidenceRefreshDecision Decide(in FloorObjectEvidenceRefreshSnapshot snapshot)
	{
		bool flag = snapshot.InvalidationVersion > snapshot.ConsumedInvalidationVersion;
		return new FloorObjectEvidenceRefreshDecision((!snapshot.HasSnapshot || snapshot.LastRefreshMs == 0L || snapshot.NowMs - snapshot.LastRefreshMs >= snapshot.RefreshIntervalMs) | flag, flag);
	}

	public static long NextMaterialVersion(long currentVersion, bool hasSnapshot, bool materialChanged)
	{
		if (!(!hasSnapshot | materialChanged))
		{
			return currentVersion;
		}
		return currentVersion + 1;
	}

	public static long NextCompletedScanCount(long currentCount, bool scanCompleted)
	{
		if (!scanCompleted)
		{
			return currentCount;
		}
		return currentCount + 1;
	}
}
