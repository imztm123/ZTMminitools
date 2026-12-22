using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DeepDungeon.Fsd.Core;

public static class DetailedMapEvidenceContract
{
	public const string PilgrimsTraverse21To30ScenarioKey = "pt-21-30";

	public const uint PilgrimsTraverse21To30TerritoryId = 1283u;

	public const uint PilgrimsTraverseDungeonId = 4u;

	public const byte FirstCoveredFloor = 21;

	public const byte LastCoveredFloor = 29;

	public const int MaximumRoomCount = 36;

	public const int MaximumPositionCount = 72;

	public const int MaximumCollectorVersionLength = 96;

	public const int MaximumCatalogReleaseLength = 32;

	public const float CoordinateMagnitudeLimit = 1000f;

	private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
	{
		PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
		PropertyNameCaseInsensitive = false,
		DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
		UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
		Converters = { (JsonConverter)new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
	};

	public static DetailedMapEvidenceBatch CreateCanonicalBatch(IEnumerable<DetailedMapFloorEvidence> floors)
	{
		ArgumentNullException.ThrowIfNull(floors, "floors");
		DetailedMapFloorEvidence[] floors2 = floors.OrderBy((DetailedMapFloorEvidence floor) => floor.FloorInstanceId, StringComparer.Ordinal).ToArray();
		DetailedMapEvidenceBatch detailedMapEvidenceBatch = new DetailedMapEvidenceBatch
		{
			Floors = floors2
		};
		Validate(detailedMapEvidenceBatch);
		return detailedMapEvidenceBatch;
	}

	public static byte[] SerializeCanonical(DetailedMapEvidenceBatch batch)
	{
		Validate(batch);
		return JsonSerializer.SerializeToUtf8Bytes(batch, JsonOptions);
	}

	public static DetailedMapEvidenceBatch Parse(ReadOnlySpan<byte> utf8Json)
	{
		DetailedMapEvidenceBatch? detailedMapEvidenceBatch = JsonSerializer.Deserialize<DetailedMapEvidenceBatch>(utf8Json, JsonOptions) ?? throw new InvalidDataException("Detailed-map evidence batch is empty.");
		Validate(detailedMapEvidenceBatch);
		return detailedMapEvidenceBatch;
	}

	public static string ComputeBatchId(ReadOnlySpan<byte> canonicalUtf8Json)
	{
		return Convert.ToHexString(SHA256.HashData(canonicalUtf8Json)).ToLowerInvariant();
	}

	public static void Validate(DetailedMapEvidenceBatch batch)
	{
		ArgumentNullException.ThrowIfNull(batch, "batch");
		if (batch.SchemaVersion != 1)
		{
			throw new InvalidDataException($"Unsupported detailed-map evidence schemaVersion {batch.SchemaVersion}.");
		}
		if (batch.Floors == null || batch.Floors.Length == 0 || batch.Floors.Length > 32)
		{
			throw new InvalidDataException($"Detailed-map evidence must contain 1-{32} floors.");
		}
		HashSet<string> floorIds = new HashSet<string>(StringComparer.Ordinal);
		for (int i = 0; i < batch.Floors.Length; i++)
		{
			ValidateFloor(batch.Floors[i] ?? throw new InvalidDataException($"Detailed-map floor {i} is null."), floorIds);
		}
	}

	private static void ValidateFloor(DetailedMapFloorEvidence floor, HashSet<string> floorIds)
	{
		if (string.IsNullOrWhiteSpace(floor.CollectorVersion) || floor.CollectorVersion.Length > 96)
		{
			throw new InvalidDataException("Detailed-map collectorVersion is invalid.");
		}
		if (!DetailedMapScenarioCatalog.TryGetByKey(floor.ScenarioKey, out DetailedMapScenarioDefinition scenario))
		{
			throw new InvalidDataException("Unsupported detailed-map scenarioKey " + floor.ScenarioKey + ".");
		}
		if (!IsLowerHex(floor.FloorInstanceId, 32) || !floorIds.Add(floor.FloorInstanceId))
		{
			throw new InvalidDataException("Detailed-map floorInstanceId " + floor.FloorInstanceId + " is invalid or duplicated.");
		}
		if (floor.Floor < 1 || floor.Floor < scenario.FirstCoveredFloor || floor.Floor > scenario.LastCoveredFloor || floor.TerritoryId != scenario.TerritoryId)
		{
			throw new InvalidDataException($"Detailed-map floor scope {floor.TerritoryId}/{floor.Floor} is unsupported.");
		}
		int activeLayoutIndex = floor.ActiveLayoutIndex;
		if (activeLayoutIndex < 0 || activeLayoutIndex > 255)
		{
			throw new InvalidDataException("Detailed-map activeLayoutIndex is invalid.");
		}
		string catalogReleaseUsed = floor.CatalogReleaseUsed;
		if (catalogReleaseUsed != null && catalogReleaseUsed.Length > 32)
		{
			throw new InvalidDataException("Detailed-map catalogReleaseUsed is too long.");
		}
		if (floor.RoomBindings == null || floor.RoomBindings.Length == 0 || floor.RoomBindings.Length > 36)
		{
			throw new InvalidDataException($"Detailed-map roomBindings must contain 1-{36} rooms.");
		}
		if (floor.Terminal == null || string.IsNullOrWhiteSpace(floor.Terminal.Reason) || floor.Intuition == null || floor.TrapScan == null || floor.PairEligibility == null)
		{
			throw new InvalidDataException("Detailed-map normalized terminal facts are incomplete.");
		}
		HashSet<int> hashSet = new HashSet<int>();
		for (int i = 0; i < floor.RoomBindings.Length; i++)
		{
			DetailedMapRoomBinding detailedMapRoomBinding = floor.RoomBindings[i] ?? throw new InvalidDataException($"Detailed-map room binding {i} is null.");
			activeLayoutIndex = detailedMapRoomBinding.RoomIndex;
			if (activeLayoutIndex < 0 || activeLayoutIndex >= 36 || !hashSet.Add(detailedMapRoomBinding.RoomIndex))
			{
				throw new InvalidDataException($"Detailed-map room index {detailedMapRoomBinding.RoomIndex} is invalid or duplicated.");
			}
			ValidatePosition(detailedMapRoomBinding.RoomCenter, "room center");
		}
		ValidateObservedPositions(floor.ExactHoards, hashSet, "exact hoard");
		ValidateObservedPositions(floor.TrapScan.Traps, hashSet, "trap");
		if (floor.Intuition.IndicatorPosition.HasValue)
		{
			ValidatePosition(floor.Intuition.IndicatorPosition.Value, "indicator");
		}
		if (floor.Intuition.State == DetailedMapIntuitionState.HoardPresent)
		{
			if (!floor.Intuition.IndicatorPosition.HasValue || floor.Terminal.State != DetailedMapTerminalState.HoardPositive || floor.ExactHoards.Length != 1 || !RawWorldPosition.CanonicallyEquals(floor.Intuition.IndicatorPosition.Value, floor.ExactHoards[0].Position))
			{
				throw new InvalidDataException("Hoard-present Intuition is inconsistent with terminal exact-hoard evidence.");
			}
		}
		else if (floor.Intuition.IndicatorPosition.HasValue)
		{
			throw new InvalidDataException("Only hoard-present Intuition may contain an indicator position.");
		}
		if (floor.Intuition.State == DetailedMapIntuitionState.NoHoard && (floor.Terminal.State != DetailedMapTerminalState.NoHoard || floor.ExactHoards.Length != 0))
		{
			throw new InvalidDataException("No-hoard Intuition is inconsistent with terminal exact-hoard evidence.");
		}
		if (floor.Terminal.State == DetailedMapTerminalState.NoHoard && (floor.Intuition.State != DetailedMapIntuitionState.NoHoard || floor.ExactHoards.Length != 0))
		{
			throw new InvalidDataException("No-hoard terminal evidence requires a no-hoard Intuition result.");
		}
		if (floor.Terminal.State == DetailedMapTerminalState.HoardPositive && floor.ExactHoards.Length != 1)
		{
			throw new InvalidDataException("Hoard-positive terminal evidence requires one exact hoard.");
		}
		if (floor.TrapScan.State == DetailedMapTrapScanState.NotAttempted && (floor.TrapScan.RevealSource != DetailedMapRevealSource.None || floor.TrapScan.Traps.Length != 0))
		{
			throw new InvalidDataException("A non-attempted trap scan cannot contain reveal evidence.");
		}
		if (floor.TrapScan.State == DetailedMapTrapScanState.Complete)
		{
			DetailedMapRevealSource revealSource = floor.TrapScan.RevealSource;
			if (revealSource != DetailedMapRevealSource.Sight && revealSource != DetailedMapRevealSource.Mazeroot)
			{
				throw new InvalidDataException("A complete trap scan requires an authoritative reveal source.");
			}
		}
		if (floor.PairEligibility.Eligible && (!floor.PairEligibility.JointScanComplete || floor.Terminal.State != DetailedMapTerminalState.HoardPositive || floor.TrapScan.State != DetailedMapTrapScanState.Complete || floor.ExactHoards.Length != 1))
		{
			throw new InvalidDataException("Detailed-map pair eligibility is structurally inconsistent.");
		}
	}

	private static void ValidateObservedPositions(DetailedMapObservedPosition[] positions, IReadOnlySet<int> roomIndexes, string label)
	{
		if (positions == null || positions.Length > 72)
		{
			throw new InvalidDataException("Detailed-map " + label + " count is invalid.");
		}
		for (int i = 0; i < positions.Length; i++)
		{
			DetailedMapObservedPosition detailedMapObservedPosition = positions[i] ?? throw new InvalidDataException($"Detailed-map {label} {i} is null.");
			if (!roomIndexes.Contains(detailedMapObservedPosition.RoomIndex))
			{
				throw new InvalidDataException($"Detailed-map {label} references unknown room {detailedMapObservedPosition.RoomIndex}.");
			}
			ValidatePosition(detailedMapObservedPosition.Position, label);
		}
	}

	private static void ValidatePosition(in RawWorldPosition position, string label)
	{
		if (!float.IsFinite(position.X) || !float.IsFinite(position.Y) || !float.IsFinite(position.Z) || MathF.Abs(position.X) > 1000f || MathF.Abs(position.Y) > 1000f || MathF.Abs(position.Z) > 1000f)
		{
			throw new InvalidDataException("Detailed-map " + label + " is outside the accepted coordinate range.");
		}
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
