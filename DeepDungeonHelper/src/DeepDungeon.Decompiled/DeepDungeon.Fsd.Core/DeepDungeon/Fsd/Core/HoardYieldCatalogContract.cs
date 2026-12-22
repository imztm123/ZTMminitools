using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DeepDungeon.Fsd.Core;

public static class HoardYieldCatalogContract
{
	public const string FileName = "hoard-yield-catalog.json";

	private const double WeightTolerance = 1E-08;

	private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
	{
		PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
		PropertyNameCaseInsensitive = false,
		DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
		UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
	};

	public static byte[] SerializeCanonical(HoardYieldCatalog catalog)
	{
		Validate(catalog);
		return JsonSerializer.SerializeToUtf8Bytes(catalog, JsonOptions);
	}

	public static HoardYieldCatalog Parse(ReadOnlySpan<byte> utf8Json)
	{
		HoardYieldCatalog? hoardYieldCatalog = JsonSerializer.Deserialize<HoardYieldCatalog>(utf8Json, JsonOptions) ?? throw new InvalidDataException("Hoard-yield catalog is empty.");
		Validate(hoardYieldCatalog);
		return hoardYieldCatalog;
	}

	public static string ComputeSha256(ReadOnlySpan<byte> bytes)
	{
		return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
	}

	public static void Validate(HoardYieldCatalog catalog)
	{
		ArgumentNullException.ThrowIfNull(catalog, "catalog");
		if (catalog.SchemaVersion != 1)
		{
			throw new InvalidDataException("Unsupported hoard-yield catalog schemaVersion.");
		}
		if (!DetailedMapScenarioCatalog.TryGetByKey(catalog.ScenarioKey, out DetailedMapScenarioDefinition scenario) || catalog.TerritoryId != scenario.TerritoryId || catalog.Floors == null || !catalog.Floors.SequenceEqual(scenario.Floors))
		{
			throw new InvalidDataException("Hoard-yield catalog scope is invalid.");
		}
		if (!IsFinitePositive(catalog.FiniteCandidatePrior) || !IsFinitePositive(catalog.ExactFloorPriorStrength))
		{
			throw new InvalidDataException("Hoard-yield prior parameters are invalid.");
		}
		if (catalog.FloorEstimates == null || catalog.FloorEstimates.Length != catalog.Floors.Length)
		{
			throw new InvalidDataException("Hoard-yield floor estimates are incomplete.");
		}
		for (int i = 0; i < catalog.FloorEstimates.Length; i++)
		{
			HoardYieldFloorEstimate hoardYieldFloorEstimate = catalog.FloorEstimates[i] ?? throw new InvalidDataException("Hoard-yield floor estimate is null.");
			if (hoardYieldFloorEstimate.Floor != catalog.Floors[i] || hoardYieldFloorEstimate.EligibleExposureCount < 0 || hoardYieldFloorEstimate.HoardPositiveCount < 0 || hoardYieldFloorEstimate.HoardPositiveCount > hoardYieldFloorEstimate.EligibleExposureCount || !IsProbability(hoardYieldFloorEstimate.EstimatedHoardProbability))
			{
				throw new InvalidDataException("Hoard-yield floor estimate is invalid.");
			}
		}
		if (catalog.Rooms == null || catalog.Rooms.Length == 0)
		{
			throw new InvalidDataException("Hoard-yield catalog contains no rooms.");
		}
		HashSet<(int, int)> hashSet = new HashSet<(int, int)>();
		foreach (IGrouping<int, HoardYieldRoom> item in from room in catalog.Rooms
			group room by room.LayoutIndex)
		{
			List<HoardYieldCandidate> list = new List<HoardYieldCandidate>();
			foreach (HoardYieldRoom item2 in item)
			{
				if (item2 != null)
				{
					int layoutIndex = item2.LayoutIndex;
					if (layoutIndex >= 0 && layoutIndex <= 255)
					{
						layoutIndex = item2.RoomIndex;
						if (layoutIndex >= 0 && layoutIndex < 36 && hashSet.Add((item2.LayoutIndex, item2.RoomIndex)) && item2.Candidates != null && item2.Candidates.Length != 0)
						{
							HoardYieldCandidate[] candidates = item2.Candidates;
							foreach (HoardYieldCandidate hoardYieldCandidate in candidates)
							{
								ValidateCandidate(hoardYieldCandidate, catalog.Floors);
								list.Add(hoardYieldCandidate);
							}
							continue;
						}
					}
				}
				throw new InvalidDataException("Hoard-yield room is invalid or duplicated.");
			}
			if (Math.Abs(list.Sum((HoardYieldCandidate value) => value.FloorsetPosteriorWeight) - 1.0) > 1E-08)
			{
				throw new InvalidDataException("Hoard-yield floorset weights do not sum to one per layout.");
			}
			int floorIndex;
			for (floorIndex = 0; floorIndex < catalog.Floors.Length; floorIndex++)
			{
				if (Math.Abs(list.Sum((HoardYieldCandidate value) => value.Floors[floorIndex].PosteriorWeight) - 1.0) > 1E-08)
				{
					throw new InvalidDataException("Hoard-yield exact-floor weights do not sum to one per layout.");
				}
			}
		}
	}

	public static void ValidateCompatibility(DetailedMapCatalog detailedMap, HoardYieldCatalog yield)
	{
		ArgumentNullException.ThrowIfNull(detailedMap, "detailedMap");
		Validate(yield);
		if (!string.Equals(detailedMap.ScenarioKey, yield.ScenarioKey, StringComparison.Ordinal) || detailedMap.TerritoryId != yield.TerritoryId || !detailedMap.Floors.SequenceEqual(yield.Floors))
		{
			throw new InvalidDataException("Hoard-yield catalog does not match its detailed-map release.");
		}
		DetailedMapCatalogRoom[] rooms = detailedMap.Rooms;
		foreach (DetailedMapCatalogRoom room in rooms)
		{
			HoardYieldRoom hoardYieldRoom = yield.Rooms.SingleOrDefault((HoardYieldRoom value) => value.LayoutIndex == room.LayoutIndex && value.RoomIndex == room.RoomIndex) ?? throw new InvalidDataException("Hoard-yield catalog is missing a detailed-map room.");
			if (hoardYieldRoom.Candidates.Length != room.Candidates.Length)
			{
				throw new InvalidDataException("Hoard-yield candidate universe is incomplete.");
			}
			DetailedMapCatalogCandidate[] candidates = room.Candidates;
			foreach (DetailedMapCatalogCandidate candidate in candidates)
			{
				if (hoardYieldRoom.Candidates.Count((HoardYieldCandidate value) => RawWorldPosition.CanonicallyEquals(value.Position, candidate.Position)) != 1)
				{
					throw new InvalidDataException("Hoard-yield candidate universe does not match detailed map.");
				}
			}
		}
		if (yield.Rooms.Length != detailedMap.Rooms.Length)
		{
			throw new InvalidDataException("Hoard-yield catalog contains unexpected rooms.");
		}
	}

	private static void ValidateCandidate(HoardYieldCandidate candidate, IReadOnlyList<int> floors)
	{
		if (candidate == null || !IsPositionValid(candidate.Position) || candidate.FloorsetHoardCount < 0 || candidate.EligibleExposureCount < candidate.FloorsetHoardCount || !IsFinitePositive(candidate.FloorsetPosteriorWeight) || candidate.Floors == null || candidate.Floors.Length != floors.Count)
		{
			throw new InvalidDataException("Hoard-yield candidate is invalid.");
		}
		int num = 0;
		for (int i = 0; i < candidate.Floors.Length; i++)
		{
			HoardYieldCandidateFloor hoardYieldCandidateFloor = candidate.Floors[i] ?? throw new InvalidDataException("Hoard-yield candidate floor is null.");
			if (hoardYieldCandidateFloor.Floor != floors[i] || hoardYieldCandidateFloor.ExactHoardCount < 0 || hoardYieldCandidateFloor.EligibleExposureCount < hoardYieldCandidateFloor.ExactHoardCount || !IsFinitePositive(hoardYieldCandidateFloor.PosteriorWeight))
			{
				throw new InvalidDataException("Hoard-yield candidate floor is invalid.");
			}
			num += hoardYieldCandidateFloor.ExactHoardCount;
		}
		if (num != candidate.FloorsetHoardCount)
		{
			throw new InvalidDataException("Hoard-yield candidate raw counts are inconsistent.");
		}
	}

	private static bool IsPositionValid(in RawWorldPosition position)
	{
		if (float.IsFinite(position.X) && float.IsFinite(position.Y) && float.IsFinite(position.Z) && MathF.Abs(position.X) <= 1000f && MathF.Abs(position.Y) <= 1000f)
		{
			return MathF.Abs(position.Z) <= 1000f;
		}
		return false;
	}

	private static bool IsFinitePositive(double value)
	{
		if (double.IsFinite(value))
		{
			return value > 0.0;
		}
		return false;
	}

	private static bool IsProbability(double value)
	{
		if (double.IsFinite(value) && value >= 0.0)
		{
			return value <= 1.0;
		}
		return false;
	}
}
