using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using DeepDungeon.Fsd.Core;

namespace NewFolder3;

internal static class CommunityUsageTelemetryContract
{
	private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
	{
		PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
		PropertyNameCaseInsensitive = false,
		DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
		UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
	};

	internal static CommunityUsageEventBatch CreateBatch(IEnumerable<CommunityUsageEvent> events)
	{
		ArgumentNullException.ThrowIfNull(events, "events");
		CommunityUsageEvent[] events2 = events.OrderBy((CommunityUsageEvent value) => value.EventId, StringComparer.Ordinal).ToArray();
		CommunityUsageEventBatch communityUsageEventBatch = new CommunityUsageEventBatch
		{
			Events = events2
		};
		Validate(communityUsageEventBatch);
		return communityUsageEventBatch;
	}

	internal static byte[] Serialize(CommunityUsageEventBatch batch)
	{
		Validate(batch);
		return JsonSerializer.SerializeToUtf8Bytes(batch, JsonOptions);
	}

	internal static CommunityUsageEventBatch Parse(ReadOnlySpan<byte> utf8Json)
	{
		CommunityUsageEventBatch? communityUsageEventBatch = JsonSerializer.Deserialize<CommunityUsageEventBatch>(utf8Json, JsonOptions) ?? throw new InvalidDataException("Usage telemetry batch is empty.");
		Validate(communityUsageEventBatch);
		return communityUsageEventBatch;
	}

	internal static string ComputeBatchId(ReadOnlySpan<byte> utf8Json)
	{
		return Convert.ToHexString(SHA256.HashData(utf8Json)).ToLowerInvariant();
	}

	private static void Validate(CommunityUsageEventBatch batch)
	{
		ArgumentNullException.ThrowIfNull(batch, "batch");
		if (batch.SchemaVersion != 1)
		{
			throw new InvalidDataException($"Unsupported usage telemetry schemaVersion {batch.SchemaVersion}.");
		}
		if (batch.Events == null || batch.Events.Length == 0 || batch.Events.Length > 32)
		{
			throw new InvalidDataException($"Usage telemetry must contain 1-{32} events.");
		}
		HashSet<string> hashSet = new HashSet<string>(StringComparer.Ordinal);
		CommunityUsageEvent[] events = batch.Events;
		foreach (CommunityUsageEvent communityUsageEvent in events)
		{
			if (!IsLowerHex(communityUsageEvent.EventId, 32) || !hashSet.Add(communityUsageEvent.EventId))
			{
				throw new InvalidDataException("Usage telemetry eventId is invalid or duplicated.");
			}
			if (!CommunityUsageEventTypes.IsSupported(communityUsageEvent.EventType))
			{
				throw new InvalidDataException("Usage telemetry eventType is unsupported.");
			}
			if (!DateOnly.TryParseExact(communityUsageEvent.OccurredDateUtc, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var _))
			{
				throw new InvalidDataException("Usage telemetry occurredDateUtc is invalid.");
			}
			if (string.IsNullOrWhiteSpace(communityUsageEvent.ClientVersion) || communityUsageEvent.ClientVersion.Length > 96)
			{
				throw new InvalidDataException("Usage telemetry clientVersion is invalid.");
			}
			if (communityUsageEvent.EventType != "plugin_active" != (communityUsageEvent.ScenarioKey != null) || (communityUsageEvent.ScenarioKey != null && !IsSupportedScenario(communityUsageEvent.ScenarioKey)))
			{
				throw new InvalidDataException("Usage telemetry scenarioKey is invalid.");
			}
		}
	}

	private static bool IsSupportedScenario(string value)
	{
		DetailedMapScenarioDefinition scenario;
		return DetailedMapScenarioCatalog.TryGetByKey(value, out scenario);
	}

	private static bool IsLowerHex(string value, int expectedLength)
	{
		if (value.Length != expectedLength)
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
