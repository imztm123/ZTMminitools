using System;

namespace NewFolder3;

internal sealed class CommunityUsageEventBatch
{
	internal const int CurrentSchemaVersion = 1;

	internal const int MaximumEventCount = 32;

	public int SchemaVersion { get; init; } = 1;

	public CommunityUsageEvent[] Events { get; init; } = Array.Empty<CommunityUsageEvent>();
}
