using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Channels;
using System.Threading.Tasks;
using Dalamud.Plugin.Services;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Runtime;

namespace NewFolder3;

internal sealed class CommunityUsageTelemetryCollector : IRunTelemetryObserver, IDisposable
{
	private enum UploadAttemptResult
	{
		NoPendingEvents,
		Accepted,
		LocalEntryRejected,
		ServerRejected,
		TransientFailure
	}

	private const int MaximumSpoolFiles = 4096;

	private const long MaximumSpoolBytes = 8388608L;

	private static readonly TimeSpan UploadInterval = TimeSpan.FromSeconds(30L);

	private static readonly TimeSpan MaximumRetryDelay = TimeSpan.FromHours(1);

	private readonly string _pendingDirectory;

	private readonly string _installationToken;

	private readonly string _clientVersion;

	private readonly Uri _endpoint;

	private readonly IPluginLog _log;

	private readonly HttpClient _httpClient;

	private readonly Channel<CommunityUsageEvent> _observations = Channel.CreateUnbounded<CommunityUsageEvent>(new UnboundedChannelOptions
	{
		SingleReader = true,
		SingleWriter = false,
		AllowSynchronousContinuations = false
	});

	private readonly object _stateLock = new object();

	private readonly Task _worker;

	private bool _runActive;

	private bool _stopping;

	private int _consecutiveUploadFailures;

	internal CommunityUsageTelemetryCollector(string pluginConfigDirectory, string installationToken, string clientVersion, Uri endpoint, IPluginLog log, HttpMessageHandler? httpMessageHandler = null)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(pluginConfigDirectory, "pluginConfigDirectory");
		if (!IsLowerHex(installationToken, 32))
		{
			throw new ArgumentException("Installation token must be 32 lowercase hex characters.", "installationToken");
		}
		ArgumentException.ThrowIfNullOrWhiteSpace(clientVersion, "clientVersion");
		ArgumentNullException.ThrowIfNull(endpoint, "endpoint");
		ArgumentNullException.ThrowIfNull(log, "log");
		_pendingDirectory = Path.Combine(pluginConfigDirectory, "UsageTelemetry", "pending");
		_installationToken = installationToken;
		_clientVersion = clientVersion;
		_endpoint = endpoint;
		_log = log;
		_httpClient = ((httpMessageHandler == null) ? new HttpClient() : new HttpClient(httpMessageHandler, disposeHandler: true));
		_httpClient.Timeout = TimeSpan.FromSeconds(20L);
		Directory.CreateDirectory(_pendingDirectory);
		_worker = Task.Run((Func<Task?>)WorkerLoopAsync);
		DateTime utcNow = DateTime.UtcNow;
		QueueEvent("plugin_active", null, CreateDailyPluginActiveEventId(utcNow), utcNow);
	}

	internal void ObserveRunState(bool isRunActive, bool detailedMapEnabled, string? scenarioKey)
	{
		bool flag;
		lock (_stateLock)
		{
			if (_stopping)
			{
				return;
			}
			flag = !_runActive & isRunActive;
			_runActive = isRunActive;
		}
		if (!flag)
		{
			return;
		}
		if (scenarioKey == null || !DetailedMapScenarioCatalog.TryGetByKey(scenarioKey, out DetailedMapScenarioDefinition _))
		{
			_log.Error("Usage telemetry run start ignored because scenario key {ScenarioKey} is invalid.", scenarioKey ?? "<null>");
			return;
		}
		QueueEvent("fsd_started", scenarioKey);
		if (detailedMapEnabled)
		{
			QueueEvent("detailed_map_run_started", scenarioKey);
		}
	}

	public void ObserveWaypointTerminal(in RunWaypointTerminalTelemetry observation)
	{
	}

	public void ObserveFloorBoundary(in RunFloorBoundaryTelemetry observation)
	{
	}

	public void ObserveFloorTerminal(in RunFloorTerminalTelemetry observation)
	{
		if (!observation.ControlledSurvey && observation.Outcome == RunFloorTerminalOutcome.PassageCompleted && TryResolveCompletedScenario(in observation, out string scenarioKey))
		{
			QueueEvent("fsd_completed", scenarioKey);
		}
	}

	public void ObserveFloorState(RunFloorStateTelemetry observation)
	{
	}

	public void ObserveRunRecordingClosed(in RunRecordingClosedTelemetry observation)
	{
	}

	private void QueueEvent(string eventType, string? scenarioKey, string? eventId = null, DateTime? occurredUtc = null)
	{
		lock (_stateLock)
		{
			if (_stopping)
			{
				return;
			}
		}
		CommunityUsageEvent item = new CommunityUsageEvent
		{
			EventId = (eventId ?? Guid.NewGuid().ToString("N")),
			EventType = eventType,
			OccurredDateUtc = (occurredUtc ?? DateTime.UtcNow).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
			ClientVersion = _clientVersion,
			ScenarioKey = scenarioKey
		};
		try
		{
			CommunityUsageTelemetryContract.CreateBatch(new _003C_003Ez__ReadOnlySingleElementList<CommunityUsageEvent>(item));
		}
		catch (InvalidDataException exception)
		{
			_log.Error(exception, "Usage telemetry event {EventType} was invalid and was not queued.", eventType);
			return;
		}
		if (!_observations.Writer.TryWrite(item))
		{
			_log.Error("Usage telemetry event {EventType} could not be queued.", eventType);
		}
	}

	private async Task WorkerLoopAsync()
	{
		DateTime nextUploadAttempt = DateTime.UtcNow;
		try
		{
			bool flag2;
			do
			{
				bool flag = false;
				CommunityUsageEvent item;
				while (_observations.Reader.TryRead(out item))
				{
					await PersistAsync(item).ConfigureAwait(continueOnCapturedContext: false);
					flag = true;
				}
				if (flag && _consecutiveUploadFailures == 0)
				{
					nextUploadAttempt = DateTime.UtcNow;
				}
				lock (_stateLock)
				{
					if (_stopping)
					{
						break;
					}
				}
				if (DateTime.UtcNow >= nextUploadAttempt)
				{
					UploadAttemptResult result = await TryUploadAsync().ConfigureAwait(continueOnCapturedContext: false);
					nextUploadAttempt = DateTime.UtcNow + GetNextDelay(result);
				}
				TimeSpan timeSpan = nextUploadAttempt - DateTime.UtcNow;
				if (timeSpan < TimeSpan.Zero)
				{
					timeSpan = TimeSpan.Zero;
				}
				Task<bool> observationAvailable = _observations.Reader.WaitToReadAsync().AsTask();
				Task task = Task.Delay(timeSpan);
				flag2 = await Task.WhenAny(observationAvailable, task).ConfigureAwait(continueOnCapturedContext: false) == observationAvailable;
				if (flag2)
				{
					flag2 = !(await observationAvailable.ConfigureAwait(continueOnCapturedContext: false));
				}
			}
			while (!flag2);
			CommunityUsageEvent item2;
			while (_observations.Reader.TryRead(out item2))
			{
				await PersistAsync(item2).ConfigureAwait(continueOnCapturedContext: false);
			}
		}
		catch (Exception exception)
		{
			_log.Error(exception, "Usage telemetry worker stopped unexpectedly.");
		}
	}

	private async Task PersistAsync(CommunityUsageEvent value)
	{
		byte[] array = CommunityUsageTelemetryContract.Serialize(CommunityUsageTelemetryContract.CreateBatch(new _003C_003Ez__ReadOnlySingleElementList<CommunityUsageEvent>(value)));
		string finalPath = Path.Combine(_pendingDirectory, value.EventId + ".json");
		if (File.Exists(finalPath))
		{
			return;
		}
		FileInfo[] array2 = new DirectoryInfo(_pendingDirectory).EnumerateFiles("*.json", SearchOption.TopDirectoryOnly).ToArray();
		long num = array2.Sum((FileInfo file) => file.Length);
		if (array2.Length >= 4096 || num + array.Length > 8388608)
		{
			_log.Error("Usage telemetry spool is full ({FileCount} files, {ByteCount} bytes); event {EventId} was not persisted.", array2.Length, num, value.EventId);
			return;
		}
		string temporaryPath = Path.Combine(_pendingDirectory, $".{value.EventId}.{Guid.NewGuid():N}.tmp");
		try
		{
			await File.WriteAllBytesAsync(temporaryPath, array).ConfigureAwait(continueOnCapturedContext: false);
			try
			{
				File.Move(temporaryPath, finalPath);
			}
			catch (IOException) when (File.Exists(finalPath))
			{
				File.Delete(temporaryPath);
			}
		}
		catch
		{
			try
			{
				if (File.Exists(temporaryPath))
				{
					File.Delete(temporaryPath);
				}
			}
			catch
			{
			}
			throw;
		}
	}

	private async Task<UploadAttemptResult> TryUploadAsync()
	{
		string[] selectedFiles = Directory.EnumerateFiles(_pendingDirectory, "*.json", SearchOption.TopDirectoryOnly).OrderBy((string path) => Path.GetFileName(path), StringComparer.Ordinal).Take(32)
			.ToArray();
		if (selectedFiles.Length == 0)
		{
			return UploadAttemptResult.NoPendingEvents;
		}
		List<CommunityUsageEvent> events = new List<CommunityUsageEvent>(selectedFiles.Length);
		string[] array = selectedFiles;
		foreach (string file in array)
		{
			try
			{
				CommunityUsageEventBatch communityUsageEventBatch = CommunityUsageTelemetryContract.Parse(await File.ReadAllBytesAsync(file).ConfigureAwait(continueOnCapturedContext: false));
				if (communityUsageEventBatch.Events.Length != 1)
				{
					throw new InvalidDataException("Spool entry must contain exactly one event.");
				}
				events.Add(communityUsageEventBatch.Events[0]);
			}
			catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidDataException)
			{
				File.Delete(file);
				_log.Error(ex, "Usage telemetry spool entry {FileName} is invalid and was deleted.", Path.GetFileName(file));
				return UploadAttemptResult.LocalEntryRejected;
			}
		}
		byte[] array2;
		string batchId;
		try
		{
			array2 = CommunityUsageTelemetryContract.Serialize(CommunityUsageTelemetryContract.CreateBatch(events));
			batchId = CommunityUsageTelemetryContract.ComputeBatchId(array2);
		}
		catch (InvalidDataException exception)
		{
			string[] array3 = selectedFiles;
			for (int num2 = 0; num2 < array3.Length; num2++)
			{
				File.Delete(array3[num2]);
			}
			_log.Error(exception, "Usage telemetry batch was invalid and its entries were deleted.");
			return UploadAttemptResult.LocalEntryRejected;
		}
		try
		{
			using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, _endpoint);
			request.Headers.Add("x-installation-token", _installationToken);
			request.Headers.Add("x-telemetry-sha256", batchId);
			request.Content = new ByteArrayContent(array2);
			request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
			using HttpResponseMessage httpResponseMessage = await _httpClient.SendAsync(request).ConfigureAwait(continueOnCapturedContext: false);
			HttpStatusCode statusCode = httpResponseMessage.StatusCode;
			if (statusCode == HttpStatusCode.OK || statusCode == HttpStatusCode.Accepted)
			{
				string[] array3 = selectedFiles;
				for (int num2 = 0; num2 < array3.Length; num2++)
				{
					File.Delete(array3[num2]);
				}
				return UploadAttemptResult.Accepted;
			}
			statusCode = httpResponseMessage.StatusCode;
			if (statusCode == HttpStatusCode.BadRequest || statusCode == HttpStatusCode.RequestEntityTooLarge || statusCode == HttpStatusCode.UnsupportedMediaType)
			{
				string[] array3 = selectedFiles;
				for (int num2 = 0; num2 < array3.Length; num2++)
				{
					File.Delete(array3[num2]);
				}
				_log.Error("Usage telemetry batch {BatchId} was permanently rejected with HTTP {StatusCode}.", batchId, (int)httpResponseMessage.StatusCode);
				return UploadAttemptResult.ServerRejected;
			}
			_log.Warning("Usage telemetry upload returned HTTP {StatusCode}; pending events will be retried.", (int)httpResponseMessage.StatusCode);
			return UploadAttemptResult.TransientFailure;
		}
		catch (Exception ex2) when (ex2 is HttpRequestException || ex2 is TaskCanceledException || ex2 is IOException)
		{
			_log.Warning(ex2, "Usage telemetry upload failed; pending events will be retried.");
			return UploadAttemptResult.TransientFailure;
		}
	}

	private TimeSpan GetNextDelay(UploadAttemptResult result)
	{
		if ((uint)result <= 3u)
		{
			_consecutiveUploadFailures = 0;
			if (result != UploadAttemptResult.Accepted)
			{
				return UploadInterval;
			}
			return TimeSpan.Zero;
		}
		_consecutiveUploadFailures = Math.Min(_consecutiveUploadFailures + 1, 11);
		double num = Math.Min(UploadInterval.TotalSeconds * Math.Pow(2.0, _consecutiveUploadFailures - 1), MaximumRetryDelay.TotalSeconds);
		double num2 = 0.85 + Random.Shared.NextDouble() * 0.3;
		return TimeSpan.FromSeconds(num * num2);
	}

	private string CreateDailyPluginActiveEventId(DateTime nowUtc)
	{
		InlineArray3<string> buffer = default;
		buffer[0] = _installationToken;
		buffer[1] = "plugin_active";
		buffer[2] = nowUtc.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
		string s = string.Join('\n', (ReadOnlySpan<string?>)buffer);
		return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant().Substring(0, 32);
	}

	private static bool TryResolveCompletedScenario(in RunFloorTerminalTelemetry observation, out string? scenarioKey)
	{
		scenarioKey = null;
		if (observation.DungeonId != 4)
		{
			return false;
		}
		if (observation.FloorsetStart == 21 && observation.Floor == 29)
		{
			scenarioKey = "pt-21-30";
			return true;
		}
		if (observation.FloorsetStart == 31 && observation.Floor == 39)
		{
			scenarioKey = DetailedMapScenarioCatalog.PilgrimsTraverse31To40.Key;
			return true;
		}
		return false;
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

	public void Dispose()
	{
		lock (_stateLock)
		{
			if (_stopping)
			{
				return;
			}
			_stopping = true;
			_runActive = false;
		}
		_observations.Writer.TryComplete();
		try
		{
			_worker.GetAwaiter().GetResult();
		}
		finally
		{
			_httpClient.Dispose();
		}
	}

	void IRunTelemetryObserver.ObserveWaypointTerminal(in RunWaypointTerminalTelemetry observation)
	{
		ObserveWaypointTerminal(in observation);
	}

	void IRunTelemetryObserver.ObserveFloorBoundary(in RunFloorBoundaryTelemetry observation)
	{
		ObserveFloorBoundary(in observation);
	}

	void IRunTelemetryObserver.ObserveFloorTerminal(in RunFloorTerminalTelemetry observation)
	{
		ObserveFloorTerminal(in observation);
	}

	void IRunTelemetryObserver.ObserveRunRecordingClosed(in RunRecordingClosedTelemetry observation)
	{
		ObserveRunRecordingClosed(in observation);
	}
}
