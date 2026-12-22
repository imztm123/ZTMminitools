namespace NewFolder3;

internal sealed class CommunityUsageEvent
{
	public string EventId { get; init; } = string.Empty;

	public string EventType { get; init; } = string.Empty;

	public string OccurredDateUtc { get; init; } = string.Empty;

	public string ClientVersion { get; init; } = string.Empty;

	public string? ScenarioKey { get; init; }
}
