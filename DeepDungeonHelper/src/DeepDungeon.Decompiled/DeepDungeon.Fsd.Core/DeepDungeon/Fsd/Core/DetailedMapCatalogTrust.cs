using System;
using System.Linq;

namespace DeepDungeon.Fsd.Core;

public static class DetailedMapCatalogTrust
{
	public const string KeyId = "catalog-p256-v1";

	private const string SubjectPublicKeyInfoBase64 = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEhBosvNVpQ5c/vqFH1NKIca7RemC8wK0YYDxhHrFO+jGwXv+9Uf9/dH91rMNmtVJzFehf3fo1JTYG36LUiI273Q==";

	private static readonly byte[] SubjectPublicKeyInfo = Convert.FromBase64String("MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEhBosvNVpQ5c/vqFH1NKIca7RemC8wK0YYDxhHrFO+jGwXv+9Uf9/dH91rMNmtVJzFehf3fo1JTYG36LUiI273Q==");

	public static bool Verify(ReadOnlySpan<byte> canonicalCatalog, DetailedMapCatalogSignature signature)
	{
		if (string.Equals(signature.KeyId, "catalog-p256-v1", StringComparison.Ordinal))
		{
			return DetailedMapCatalogContract.Verify(canonicalCatalog, signature, SubjectPublicKeyInfo);
		}
		return false;
	}

	public static byte[] ExportSubjectPublicKeyInfo()
	{
		return SubjectPublicKeyInfo.ToArray();
	}
}
