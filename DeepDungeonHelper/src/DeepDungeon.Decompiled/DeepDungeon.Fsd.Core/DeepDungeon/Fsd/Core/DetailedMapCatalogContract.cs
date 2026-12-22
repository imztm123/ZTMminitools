using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DeepDungeon.Fsd.Core;

public static class DetailedMapCatalogContract
{
	private sealed class DetailedMapCatalogModel
	{
		public string ScenarioKey { get; init; } = string.Empty;

		public string DisplayName { get; init; } = string.Empty;

		public string? HoardYieldSha256 { get; init; }

		public uint TerritoryId { get; init; }

		public int[] Floors { get; init; } = Array.Empty<int>();

		public DetailedMapCatalogFloorSample[] FloorSamples { get; init; } = Array.Empty<DetailedMapCatalogFloorSample>();

		public DetailedMapCatalogRoom[] Rooms { get; init; } = Array.Empty<DetailedMapCatalogRoom>();
	}

	public const int MaximumCatalogRoomCount = 64;

	public const int MaximumRoomIndexExclusive = 36;

	public const int MaximumCandidatesPerRoom = 72;

	public const string SignatureFileName = "catalog.sig.json";

	public const string CatalogFileName = "catalog.json";

	public const string LatestFileName = "latest.json";

	private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
	{
		PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
		PropertyNameCaseInsensitive = false,
		DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
		UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
		Converters = { (JsonConverter)new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
	};

	public static byte[] SerializeCanonical(DetailedMapCatalog catalog)
	{
		Validate(catalog);
		return JsonSerializer.SerializeToUtf8Bytes(catalog, JsonOptions);
	}

	public static DetailedMapCatalog Parse(ReadOnlySpan<byte> utf8Json)
	{
		DetailedMapCatalog? detailedMapCatalog = JsonSerializer.Deserialize<DetailedMapCatalog>(utf8Json, JsonOptions) ?? throw new InvalidDataException("Detailed-map catalog is empty.");
		Validate(detailedMapCatalog);
		return detailedMapCatalog;
	}

	public static byte[] SerializeSignature(DetailedMapCatalogSignature signature)
	{
		ValidateSignature(signature);
		return JsonSerializer.SerializeToUtf8Bytes(signature, JsonOptions);
	}

	public static DetailedMapCatalogSignature ParseSignature(ReadOnlySpan<byte> utf8Json)
	{
		DetailedMapCatalogSignature? detailedMapCatalogSignature = JsonSerializer.Deserialize<DetailedMapCatalogSignature>(utf8Json, JsonOptions) ?? throw new InvalidDataException("Detailed-map catalog signature is empty.");
		ValidateSignature(detailedMapCatalogSignature);
		return detailedMapCatalogSignature;
	}

	public static byte[] SerializeLatest(DetailedMapCatalogLatest latest)
	{
		ValidateLatest(latest);
		return JsonSerializer.SerializeToUtf8Bytes(latest, JsonOptions);
	}

	public static DetailedMapCatalogLatest ParseLatest(ReadOnlySpan<byte> utf8Json)
	{
		DetailedMapCatalogLatest? detailedMapCatalogLatest = JsonSerializer.Deserialize<DetailedMapCatalogLatest>(utf8Json, JsonOptions) ?? throw new InvalidDataException("Detailed-map latest pointer is empty.");
		ValidateLatest(detailedMapCatalogLatest);
		return detailedMapCatalogLatest;
	}

	public static string ComputeSha256(ReadOnlySpan<byte> bytes)
	{
		return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
	}

	public static string ComputeModelSha256(DetailedMapCatalog catalog)
	{
		ArgumentNullException.ThrowIfNull(catalog, "catalog");
		return ComputeSha256(JsonSerializer.SerializeToUtf8Bytes(new DetailedMapCatalogModel
		{
			ScenarioKey = catalog.ScenarioKey,
			DisplayName = catalog.DisplayName,
			HoardYieldSha256 = catalog.HoardYieldSha256,
			TerritoryId = catalog.TerritoryId,
			Floors = catalog.Floors,
			FloorSamples = catalog.FloorSamples,
			Rooms = catalog.Rooms
		}, JsonOptions));
	}

	public static DetailedMapCatalogSignature Sign(ReadOnlySpan<byte> canonicalCatalog, string keyId, ReadOnlySpan<byte> pkcs8PrivateKey)
	{
		if (string.IsNullOrWhiteSpace(keyId) || keyId.Length > 64)
		{
			throw new InvalidDataException("Detailed-map signing keyId is invalid.");
		}
		using ECDsa eCDsa = ECDsa.Create();
		eCDsa.ImportPkcs8PrivateKey(pkcs8PrivateKey, out var bytesRead);
		if (bytesRead != pkcs8PrivateKey.Length || eCDsa.KeySize != 256)
		{
			throw new InvalidDataException("Detailed-map signing key must be one P-256 PKCS#8 key.");
		}
		byte[] inArray = eCDsa.SignData(canonicalCatalog, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
		return new DetailedMapCatalogSignature
		{
			KeyId = keyId,
			CatalogSha256 = ComputeSha256(canonicalCatalog),
			Signature = Convert.ToBase64String(inArray)
		};
	}

	public static bool Verify(ReadOnlySpan<byte> canonicalCatalog, DetailedMapCatalogSignature signature, ReadOnlySpan<byte> subjectPublicKeyInfo)
	{
		ValidateSignature(signature);
		if (!string.Equals(ComputeSha256(canonicalCatalog), signature.CatalogSha256, StringComparison.Ordinal))
		{
			return false;
		}
		byte[] array;
		try
		{
			array = Convert.FromBase64String(signature.Signature);
		}
		catch (FormatException)
		{
			return false;
		}
		using ECDsa eCDsa = ECDsa.Create();
		eCDsa.ImportSubjectPublicKeyInfo(subjectPublicKeyInfo, out var bytesRead);
		if (bytesRead != subjectPublicKeyInfo.Length || eCDsa.KeySize != 256)
		{
			return false;
		}
		return eCDsa.VerifyData(canonicalCatalog, array, HashAlgorithmName.SHA256, DSASignatureFormat.Rfc3279DerSequence);
	}

	public static void Validate(DetailedMapCatalog catalog)
	{
		ArgumentNullException.ThrowIfNull(catalog, "catalog");
		if (catalog.SchemaVersion != 1)
		{
			throw new InvalidDataException("Unsupported detailed-map catalog schemaVersion.");
		}
		ValidateScope(catalog.ScenarioKey, catalog.TerritoryId, catalog.Floors, catalog.ReleaseId);
		if (!IsLowerHex(catalog.ModelSha256, 64) || !string.Equals(catalog.ModelSha256, ComputeModelSha256(catalog), StringComparison.Ordinal))
		{
			throw new InvalidDataException("Detailed-map catalog modelSha256 is invalid.");
		}
		if (catalog.HoardYieldSha256 != null && !IsLowerHex(catalog.HoardYieldSha256, 64))
		{
			throw new InvalidDataException("Detailed-map hoardYieldSha256 is invalid.");
		}
		if (string.IsNullOrWhiteSpace(catalog.DisplayName) || catalog.DisplayName.Length > 96)
		{
			throw new InvalidDataException("Detailed-map catalog displayName is invalid.");
		}
		if (catalog.FloorSamples == null || catalog.FloorSamples.Length != catalog.Floors.Length)
		{
			throw new InvalidDataException("Detailed-map catalog floorSamples are incomplete.");
		}
		if (catalog.Rooms == null || catalog.Rooms.Length == 0 || catalog.Rooms.Length > 64)
		{
			throw new InvalidDataException("Detailed-map catalog room count is invalid.");
		}
		for (int i = 0; i < catalog.FloorSamples.Length; i++)
		{
			DetailedMapCatalogFloorSample detailedMapCatalogFloorSample = catalog.FloorSamples[i] ?? throw new InvalidDataException($"Detailed-map floor sample {i} is null.");
			if (detailedMapCatalogFloorSample.Floor != catalog.Floors[i] || detailedMapCatalogFloorSample.ObservationCount < 0 || detailedMapCatalogFloorSample.HoardPositiveCount < 0 || detailedMapCatalogFloorSample.NoHoardCount < 0 || detailedMapCatalogFloorSample.ObservationCount != detailedMapCatalogFloorSample.HoardPositiveCount + detailedMapCatalogFloorSample.NoHoardCount)
			{
				throw new InvalidDataException($"Detailed-map floor sample {detailedMapCatalogFloorSample.Floor} is inconsistent.");
			}
		}
		HashSet<(int, int)> hashSet = new HashSet<(int, int)>();
		int[] array = new int[catalog.Floors.Length];
		DetailedMapCatalogRoom[] rooms = catalog.Rooms;
		int num = 0;
		while (num < rooms.Length)
		{
			DetailedMapCatalogRoom detailedMapCatalogRoom = rooms[num];
			if (detailedMapCatalogRoom != null)
			{
				int layoutIndex = detailedMapCatalogRoom.LayoutIndex;
				if (layoutIndex >= 0 && layoutIndex <= 255)
				{
					layoutIndex = detailedMapCatalogRoom.RoomIndex;
					if (layoutIndex >= 0 && layoutIndex < 36 && hashSet.Add((detailedMapCatalogRoom.LayoutIndex, detailedMapCatalogRoom.RoomIndex)) && detailedMapCatalogRoom.Candidates != null && detailedMapCatalogRoom.Candidates.Length != 0 && detailedMapCatalogRoom.Candidates.Length <= 72)
					{
						for (int j = 0; j < detailedMapCatalogRoom.Candidates.Length; j++)
						{
							DetailedMapCatalogCandidate detailedMapCatalogCandidate = detailedMapCatalogRoom.Candidates[j] ?? throw new InvalidDataException("Detailed-map catalog candidate is null.");
							ValidatePosition(detailedMapCatalogCandidate.Position, "candidate");
							for (int k = 0; k < j; k++)
							{
								if (RawWorldPosition.CanonicallyEquals(detailedMapCatalogRoom.Candidates[k].Position, detailedMapCatalogCandidate.Position))
								{
									throw new InvalidDataException("Detailed-map catalog contains duplicate canonical candidates.");
								}
							}
							if (detailedMapCatalogCandidate.HoardCountsByFloor == null || detailedMapCatalogCandidate.HoardCountsByFloor.Length != catalog.Floors.Length || detailedMapCatalogCandidate.HoardCountsByFloor.Any((int value) => value < 0))
							{
								throw new InvalidDataException("Detailed-map candidate hoardCountsByFloor is invalid.");
							}
							for (int num2 = 0; num2 < detailedMapCatalogCandidate.HoardCountsByFloor.Length; num2++)
							{
								array[num2] += detailedMapCatalogCandidate.HoardCountsByFloor[num2];
							}
							DetailedMapCatalogSuccessor detailedMapCatalogSuccessor = detailedMapCatalogCandidate.Successor ?? throw new InvalidDataException("Detailed-map candidate successor is null.");
							if (detailedMapCatalogSuccessor.ObservationCount < 0)
							{
								throw new InvalidDataException("Detailed-map successor count cannot be negative.");
							}
							switch (detailedMapCatalogSuccessor.State)
							{
							case DetailedMapSuccessorState.Unknown:
								if (detailedMapCatalogSuccessor.Target.HasValue || detailedMapCatalogSuccessor.ObservationCount != 0)
								{
									throw new InvalidDataException("Unknown detailed-map successor cannot contain evidence.");
								}
								break;
							case DetailedMapSuccessorState.ObservedUnique:
								if (!detailedMapCatalogSuccessor.Target.HasValue || detailedMapCatalogSuccessor.ObservationCount <= 0 || FindUniqueCandidate(detailedMapCatalogRoom.Candidates, detailedMapCatalogSuccessor.Target.Value) < 0 || RawWorldPosition.CanonicallyEquals(detailedMapCatalogCandidate.Position, detailedMapCatalogSuccessor.Target.Value))
								{
									throw new InvalidDataException("Observed detailed-map successor is invalid.");
								}
								break;
							case DetailedMapSuccessorState.Conflict:
								if (detailedMapCatalogSuccessor.Target.HasValue || detailedMapCatalogSuccessor.ObservationCount <= 1)
								{
									throw new InvalidDataException("Conflicted detailed-map successor is invalid.");
								}
								break;
							default:
								throw new InvalidDataException("Unsupported detailed-map successor state.");
							}
						}
						num++;
						continue;
					}
				}
			}
			throw new InvalidDataException("Detailed-map catalog room is invalid or duplicated.");
		}
		for (int num3 = 0; num3 < array.Length; num3++)
		{
			if (array[num3] != catalog.FloorSamples[num3].HoardPositiveCount)
			{
				throw new InvalidDataException($"Detailed-map floor {catalog.Floors[num3]} hoard counts are inconsistent.");
			}
		}
	}

	public static void ValidateSignature(DetailedMapCatalogSignature signature)
	{
		ArgumentNullException.ThrowIfNull(signature, "signature");
		if (signature.SchemaVersion != 1 || !string.Equals(signature.Algorithm, "ecdsa-p256-sha256", StringComparison.Ordinal) || string.IsNullOrWhiteSpace(signature.KeyId) || signature.KeyId.Length > 64 || !IsLowerHex(signature.CatalogSha256, 64) || string.IsNullOrWhiteSpace(signature.Signature))
		{
			throw new InvalidDataException("Detailed-map catalog signature envelope is invalid.");
		}
		try
		{
			Convert.FromBase64String(signature.Signature);
		}
		catch (FormatException innerException)
		{
			throw new InvalidDataException("Detailed-map catalog signature is not valid Base64.", innerException);
		}
	}

	public static void ValidateLatest(DetailedMapCatalogLatest latest)
	{
		ArgumentNullException.ThrowIfNull(latest, "latest");
		if (latest.SchemaVersion != 1 || !DetailedMapScenarioCatalog.TryGetByKey(latest.ScenarioKey, out DetailedMapScenarioDefinition _) || !IsReleaseId(latest.ReleaseId) || !IsSafeRelativeObjectPath(latest.CatalogPath) || !IsSafeRelativeObjectPath(latest.SignaturePath) || !IsLowerHex(latest.CatalogSha256, 64) || !IsLowerHex(latest.ModelSha256, 64))
		{
			throw new InvalidDataException("Detailed-map latest pointer is invalid.");
		}
	}

	public static bool IsReleaseId(string value)
	{
		if (string.IsNullOrEmpty(value))
		{
			return false;
		}
		int num = value.LastIndexOf('.');
		if (num != 10 || !DateOnly.TryParseExact(value.AsSpan(0, num), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var _) || !int.TryParse(value.AsSpan(num + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var result2) || result2 <= 0)
		{
			return false;
		}
		return true;
	}

	private static void ValidateScope(string scenarioKey, uint territoryId, int[] floors, string releaseId)
	{
		if (!DetailedMapScenarioCatalog.TryGetByKey(scenarioKey, out DetailedMapScenarioDefinition scenario) || territoryId != scenario.TerritoryId || floors == null || !floors.SequenceEqual(scenario.Floors) || !IsReleaseId(releaseId))
		{
			throw new InvalidDataException("Detailed-map catalog scope or releaseId is invalid.");
		}
	}

	private static int FindUniqueCandidate(IReadOnlyList<DetailedMapCatalogCandidate> candidates, in RawWorldPosition position)
	{
		int num = -1;
		for (int i = 0; i < candidates.Count; i++)
		{
			if (RawWorldPosition.CanonicallyEquals(candidates[i].Position, in position))
			{
				if (num >= 0)
				{
					return -1;
				}
				num = i;
			}
		}
		return num;
	}

	private static void ValidatePosition(in RawWorldPosition position, string label)
	{
		if (!float.IsFinite(position.X) || !float.IsFinite(position.Y) || !float.IsFinite(position.Z) || MathF.Abs(position.X) > 1000f || MathF.Abs(position.Y) > 1000f || MathF.Abs(position.Z) > 1000f)
		{
			throw new InvalidDataException("Detailed-map catalog " + label + " position is invalid.");
		}
	}

	private static bool IsSafeRelativeObjectPath(string value)
	{
		if (string.IsNullOrWhiteSpace(value) || value.StartsWith("/", StringComparison.Ordinal) || value.Contains('\\') || value.Contains("..", StringComparison.Ordinal))
		{
			return false;
		}
		return value.Split('/').All((string part) => part.Length > 0 && part.All((char character) => char.IsAsciiLetterOrDigit(character) || character == '-' || character == '.' || character == '_'));
	}

	private static bool IsLowerHex(string value, int length)
	{
		if (value.Length != length)
		{
			return false;
		}
		for (int i = 0; i < value.Length; i++)
		{
			bool flag;
			switch (value[i])
			{
			default:
				flag = true;
				break;
			case '0':
			case '1':
			case '2':
			case '3':
			case '4':
			case '5':
			case '6':
			case '7':
			case '8':
			case '9':
			case 'a':
			case 'b':
			case 'c':
			case 'd':
			case 'e':
			case 'f':
				flag = false;
				break;
			}
			if (flag)
			{
				return false;
			}
		}
		return true;
	}
}
