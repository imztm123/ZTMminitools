using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using DeepDungeon.Fsd.Core;

namespace NewFolder3;

internal static class CommunityRunLogContract
{
	internal const string GzipBase64Encoding = "gzip-base64";

	internal const string LongRunReason = "longRun";

	internal const string UnmatchedHoardReason = "unmatchedHoard";

	internal const int MaximumRawLogBytes = 16777216;

	internal const int MaximumCompressedLogBytes = 1048576;

	internal static readonly TimeSpan MinimumDuration = TimeSpan.FromMinutes(30L);

	private static readonly UTF8Encoding StrictUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

	private static readonly JsonSerializerOptions JsonOptions = new JsonSerializerOptions
	{
		PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
		PropertyNameCaseInsensitive = false,
		UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
	};

	private static readonly HashSet<string> PersonalIdentityPropertyNames = new HashSet<string>(new _003C_003Ez__ReadOnlyArray<string>(new string[8] { "accountId", "characterName", "contentId", "homeWorld", "homeWorldId", "playerName", "recorderPath", "worldName" }), StringComparer.OrdinalIgnoreCase);

	internal static CommunityRunLogEnvelope CreateEnvelope(ReadOnlySpan<byte> rawLog, string scenarioKey, string clientVersion, string uploadReason = "longRun")
	{
		ValidateScenarioAndVersion(scenarioKey, clientVersion);
		TimeSpan duration = ValidateRunLog(rawLog);
		ValidateDurationForReason(duration, uploadReason);
		byte[] array = Compress(rawLog);
		if (array.Length > 1048576)
		{
			throw new InvalidDataException($"Compressed run log exceeds {1048576} bytes.");
		}
		return new CommunityRunLogEnvelope
		{
			ScenarioKey = scenarioKey,
			ClientVersion = clientVersion,
			UploadReason = uploadReason,
			DurationMilliseconds = checked((long)duration.TotalMilliseconds),
			LogSha256 = Convert.ToHexString(SHA256.HashData(rawLog)).ToLowerInvariant(),
			LogData = Convert.ToBase64String(array)
		};
	}

	internal static byte[] Serialize(CommunityRunLogEnvelope envelope)
	{
		ValidateEnvelope(envelope);
		return JsonSerializer.SerializeToUtf8Bytes(envelope, JsonOptions);
	}

	internal static CommunityRunLogEnvelope Parse(ReadOnlySpan<byte> utf8Json)
	{
		CommunityRunLogEnvelope? communityRunLogEnvelope = JsonSerializer.Deserialize<CommunityRunLogEnvelope>(utf8Json, JsonOptions) ?? throw new InvalidDataException("Run-log envelope is empty.");
		ValidateEnvelope(communityRunLogEnvelope);
		return communityRunLogEnvelope;
	}

	internal static byte[] GetRawLog(CommunityRunLogEnvelope envelope)
	{
		ValidateEnvelope(envelope);
		byte[] array;
		try
		{
			array = Convert.FromBase64String(envelope.LogData);
		}
		catch (FormatException innerException)
		{
			throw new InvalidDataException("Run-log payload is not canonical base64.", innerException);
		}
		if (array.Length == 0 || array.Length > 1048576)
		{
			throw new InvalidDataException("Compressed run-log payload size is invalid.");
		}
		byte[] array3;
		try
		{
			using MemoryStream stream = new MemoryStream(array, writable: false);
			using GZipStream gZipStream = new GZipStream(stream, CompressionMode.Decompress);
			using MemoryStream memoryStream = new MemoryStream();
			byte[] array2 = new byte[81920];
			while (true)
			{
				int num = gZipStream.Read(array2, 0, array2.Length);
				if (num == 0)
				{
					break;
				}
				if (memoryStream.Length + num > 16777216)
				{
					throw new InvalidDataException("Decompressed run log exceeds the size limit.");
				}
				memoryStream.Write(array2, 0, num);
			}
			array3 = memoryStream.ToArray();
		}
		catch (InvalidDataException)
		{
			throw;
		}
		catch (Exception ex2) when (ex2 is IOException || ex2 is NotSupportedException)
		{
			throw new InvalidDataException("Run-log gzip payload is invalid.", ex2);
		}
		TimeSpan duration = ValidateRunLog(array3);
		ValidateDurationForReason(duration, envelope.UploadReason);
		if (!string.Equals(Convert.ToHexString(SHA256.HashData(array3)).ToLowerInvariant(), envelope.LogSha256, StringComparison.Ordinal))
		{
			throw new InvalidDataException("Run-log SHA-256 does not match the payload.");
		}
		if (Math.Abs(duration.TotalMilliseconds - (double)envelope.DurationMilliseconds) >= 1.0)
		{
			throw new InvalidDataException("Run-log duration does not match the payload.");
		}
		return array3;
	}

	internal static string ComputePayloadId(ReadOnlySpan<byte> utf8Json)
	{
		return Convert.ToHexString(SHA256.HashData(utf8Json)).ToLowerInvariant();
	}

	private static void ValidateEnvelope(CommunityRunLogEnvelope envelope)
	{
		ArgumentNullException.ThrowIfNull(envelope, "envelope");
		if (envelope.SchemaVersion != 1)
		{
			throw new InvalidDataException($"Unsupported run-log schemaVersion {envelope.SchemaVersion}.");
		}
		ValidateScenarioAndVersion(envelope.ScenarioKey, envelope.ClientVersion);
		if (envelope.DurationMilliseconds <= 0 || (double)envelope.DurationMilliseconds > TimeSpan.FromHours(24).TotalMilliseconds)
		{
			throw new InvalidDataException("Run-log duration is outside the accepted range.");
		}
		ValidateDurationForReason(TimeSpan.FromMilliseconds(envelope.DurationMilliseconds), envelope.UploadReason);
		if (!IsLowerHex(envelope.LogSha256, 64))
		{
			throw new InvalidDataException("Run-log SHA-256 is invalid.");
		}
		if (!string.Equals(envelope.Compression, "gzip-base64", StringComparison.Ordinal))
		{
			throw new InvalidDataException("Run-log compression is unsupported.");
		}
		if (string.IsNullOrEmpty(envelope.LogData))
		{
			throw new InvalidDataException("Run-log payload is empty.");
		}
	}

	private static void ValidateScenarioAndVersion(string scenarioKey, string clientVersion)
	{
		if (!DetailedMapScenarioCatalog.TryGetByKey(scenarioKey, out DetailedMapScenarioDefinition _))
		{
			throw new InvalidDataException("Run-log scenario key is unsupported.");
		}
		if (string.IsNullOrWhiteSpace(clientVersion) || clientVersion.Length > 96)
		{
			throw new InvalidDataException("Run-log client version is invalid.");
		}
	}

	private static TimeSpan ValidateRunLog(ReadOnlySpan<byte> rawLog)
	{
		if (rawLog.Length == 0 || rawLog.Length > 16777216)
		{
			throw new InvalidDataException("Run-log size is invalid.");
		}
		string s;
		try
		{
			s = StrictUtf8.GetString(rawLog);
		}
		catch (DecoderFallbackException innerException)
		{
			throw new InvalidDataException("Run log is not valid UTF-8.", innerException);
		}
		DateTimeOffset? dateTimeOffset = null;
		DateTimeOffset? dateTimeOffset2 = null;
		string text = null;
		string text2 = null;
		string text3 = null;
		int num = 0;
		using StringReader stringReader = new StringReader(s);
		while (true)
		{
			string text4 = stringReader.ReadLine();
			if (text4 == null)
			{
				break;
			}
			if (string.IsNullOrWhiteSpace(text4))
			{
				continue;
			}
			num++;
			if (num > 250000)
			{
				throw new InvalidDataException("Run log contains too many events.");
			}
			try
			{
				using JsonDocument jsonDocument = JsonDocument.Parse(text4);
				JsonElement rootElement = jsonDocument.RootElement;
				if (rootElement.ValueKind != JsonValueKind.Object || !rootElement.TryGetProperty("timestampUtc", out var value) || !rootElement.TryGetProperty("eventType", out var value2) || !rootElement.TryGetProperty("data", out var value3) || value.ValueKind != JsonValueKind.String || value2.ValueKind != JsonValueKind.String || !value.TryGetDateTimeOffset(out var value4))
				{
					throw new InvalidDataException("Run-log event envelope is invalid.");
				}
				RejectPersonalIdentityProperties(rootElement);
				string text5 = value2.GetString() ?? string.Empty;
				dateTimeOffset.GetValueOrDefault();
				if (!dateTimeOffset.HasValue)
				{
					DateTimeOffset value5 = value4;
					dateTimeOffset = value5;
				}
				if (text == null)
				{
					text = text5;
				}
				dateTimeOffset2 = value4;
				text2 = text5;
				text3 = ((text5 == "run-recorder-closing" && value3.ValueKind == JsonValueKind.Object && value3.TryGetProperty("reason", out var value6) && value6.ValueKind == JsonValueKind.String) ? value6.GetString() : null);
			}
			catch (JsonException innerException2)
			{
				throw new InvalidDataException("Run log contains invalid JSON.", innerException2);
			}
		}
		if (!dateTimeOffset.HasValue || !dateTimeOffset2.HasValue || text != "controller-initialized" || text2 != "run-recorder-closing" || (!(text3 == "fsd-loop-complete") && !(text3 == "fsd-final-loop-complete")))
		{
			throw new InvalidDataException("Run log is not one completed FSD loop.");
		}
		TimeSpan timeSpan = dateTimeOffset2.Value - dateTimeOffset.Value;
		if (timeSpan <= TimeSpan.Zero || timeSpan > TimeSpan.FromHours(24))
		{
			throw new InvalidDataException("Completed FSD loop duration is outside the accepted range.");
		}
		return timeSpan;
	}

	private static void ValidateDurationForReason(TimeSpan duration, string uploadReason)
	{
		if (uploadReason == "longRun")
		{
			if (duration <= MinimumDuration)
			{
				throw new InvalidDataException("Completed FSD loop did not exceed 30 minutes.");
			}
		}
		else if (uploadReason != "unmatchedHoard")
		{
			throw new InvalidDataException("Run-log upload reason is unsupported.");
		}
	}

	private static void RejectPersonalIdentityProperties(JsonElement value)
	{
		if (value.ValueKind == JsonValueKind.Object)
		{
			foreach (JsonProperty item in value.EnumerateObject())
			{
				if (PersonalIdentityPropertyNames.Contains(item.Name))
				{
					throw new InvalidDataException("Run log contains forbidden identity property '" + item.Name + "'.");
				}
				RejectPersonalIdentityProperties(item.Value);
			}
			return;
		}
		if (value.ValueKind != JsonValueKind.Array)
		{
			return;
		}
		foreach (JsonElement item2 in value.EnumerateArray())
		{
			RejectPersonalIdentityProperties(item2);
		}
	}

	private static byte[] Compress(ReadOnlySpan<byte> rawLog)
	{
		using MemoryStream memoryStream = new MemoryStream();
		using (GZipStream gZipStream = new GZipStream(memoryStream, CompressionLevel.Optimal, leaveOpen: true))
		{
			gZipStream.Write(rawLog);
		}
		return memoryStream.ToArray();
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
