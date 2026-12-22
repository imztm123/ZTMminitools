namespace NewFolder3;

internal sealed class CommunityRunLogEnvelope
{
	internal const int CurrentSchemaVersion = 1;

	public int SchemaVersion { get; init; } = 1;

	public string ScenarioKey { get; init; } = string.Empty;

	public string ClientVersion { get; init; } = string.Empty;

	public string UploadReason { get; init; } = "longRun";

	public long DurationMilliseconds { get; init; }

	public string LogSha256 { get; init; } = string.Empty;

	public string Compression { get; init; } = "gzip-base64";

	public string LogData { get; init; } = string.Empty;
}
