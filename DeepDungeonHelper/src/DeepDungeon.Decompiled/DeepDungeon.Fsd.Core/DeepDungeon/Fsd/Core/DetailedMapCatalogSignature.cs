namespace DeepDungeon.Fsd.Core;

public sealed class DetailedMapCatalogSignature
{
	public const int CurrentSchemaVersion = 1;

	public const string EcdsaP256Sha256 = "ecdsa-p256-sha256";

	public int SchemaVersion { get; init; } = 1;

	public string Algorithm { get; init; } = "ecdsa-p256-sha256";

	public string KeyId { get; init; } = string.Empty;

	public string CatalogSha256 { get; init; } = string.Empty;

	public string Signature { get; init; } = string.Empty;
}
