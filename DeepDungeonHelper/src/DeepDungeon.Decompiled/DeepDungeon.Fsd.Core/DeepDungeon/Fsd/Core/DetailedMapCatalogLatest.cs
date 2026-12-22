namespace DeepDungeon.Fsd.Core;

public sealed class DetailedMapCatalogLatest
{
	public const int CurrentSchemaVersion = 1;

	public int SchemaVersion { get; init; } = 1;

	public string ScenarioKey { get; init; } = string.Empty;

	public string ReleaseId { get; init; } = string.Empty;

	public string CatalogPath { get; init; } = string.Empty;

	public string SignaturePath { get; init; } = string.Empty;

	public string CatalogSha256 { get; init; } = string.Empty;

	public string ModelSha256 { get; init; } = string.Empty;
}
