using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading.Channels;
using System.Threading.Tasks;
using Dalamud.Plugin.Services;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Runtime;

namespace NewFolder3;

internal sealed class CommunityLongRunLogCollector : IRunTelemetryObserver, IDisposable
{
	private readonly record struct PendingRunLog(RunRecordingClosedTelemetry Observation, string UploadReason);

	private enum UploadAttemptResult
	{
		NoPendingLogs,
		Accepted,
		LocalEntryRejected,
		ServerRejected,
		TransientFailure
	}

	private const int MaximumSpoolFiles = 128;

	private const long MaximumSpoolBytes = 67108864L;

	private static readonly TimeSpan UploadInterval = TimeSpan.FromSeconds(30L);

	private static readonly TimeSpan MaximumRetryDelay = TimeSpan.FromHours(1);

	private readonly string _pendingDirectory;

	private readonly string _installationToken;

	private readonly string _clientVersion;

	private readonly Uri _endpoint;

	private readonly IPluginLog _log;

	private readonly HttpClient _httpClient;

	private readonly Channel<PendingRunLog> _observations = Channel.CreateUnbounded<PendingRunLog>(new UnboundedChannelOptions
	{
		SingleReader = true,
		SingleWriter = false,
		AllowSynchronousContinuations = false
	});

	private readonly object _stateLock = new object();

	private readonly Task _worker;

	private bool _stopping;

	private long _candidateFloorGeneration = long.MinValue;

	private RawWorldPosition[] _frozenFloorCandidates = Array.Empty<RawWorldPosition>();

	private bool _unmatchedHoardObservedInCurrentRun;

	private int _consecutiveUploadFailures;

	internal CommunityLongRunLogCollector(string pluginConfigDirectory, string installationToken, string clientVersion, Uri endpoint, IPluginLog log, HttpMessageHandler? httpMessageHandler = null)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(pluginConfigDirectory, "pluginConfigDirectory");
		if (!IsLowerHex(installationToken, 32))
		{
			throw new ArgumentException("Installation token must be 32 lowercase hex characters.", "installationToken");
		}
		ArgumentException.ThrowIfNullOrWhiteSpace(clientVersion, "clientVersion");
		ArgumentNullException.ThrowIfNull(endpoint, "endpoint");
		ArgumentNullException.ThrowIfNull(log, "log");
		_pendingDirectory = Path.Combine(pluginConfigDirectory, "LongRunLogs", "pending");
		_installationToken = installationToken;
		_clientVersion = clientVersion;
		_endpoint = endpoint;
		_log = log;
		_httpClient = ((httpMessageHandler == null) ? new HttpClient() : new HttpClient(httpMessageHandler, disposeHandler: true));
		_httpClient.Timeout = TimeSpan.FromSeconds(30L);
		Directory.CreateDirectory(_pendingDirectory);
		_worker = Task.Run((Func<Task?>)WorkerLoopAsync);
	}

	public void ObserveWaypointTerminal(in RunWaypointTerminalTelemetry observation)
	{
	}

	public void ObserveFloorBoundary(in RunFloorBoundaryTelemetry observation)
	{
	}

	public void ObserveFloorTerminal(in RunFloorTerminalTelemetry observation)
	{
	}

	public void ObserveFloorState(RunFloorStateTelemetry observation)
	{
		lock (_stateLock)
		{
			if (_stopping || !observation.DetailedMapActive || observation.ControlledSurvey)
			{
				return;
			}
			if (_candidateFloorGeneration != observation.FloorGeneration)
			{
				_candidateFloorGeneration = observation.FloorGeneration;
				_frozenFloorCandidates = observation.Candidates.Select((RunFloorCandidateFact candidate) => candidate.Position).ToArray();
			}
			if (_frozenFloorCandidates.Length != 0 && (IsUnmatched(observation.ExactHoardIndicator) || IsUnmatched(observation.VisibleBanded)))
			{
				_unmatchedHoardObservedInCurrentRun = true;
			}
		}
	}

	public void ObserveRunRecordingClosed(in RunRecordingClosedTelemetry observation)
	{
		bool unmatchedHoardObservedInCurrentRun;
		lock (_stateLock)
		{
			if (_stopping)
			{
				return;
			}
			unmatchedHoardObservedInCurrentRun = _unmatchedHoardObservedInCurrentRun;
			_unmatchedHoardObservedInCurrentRun = false;
			_candidateFloorGeneration = long.MinValue;
			_frozenFloorCandidates = Array.Empty<RawWorldPosition>();
		}
		if (!observation.DetailedMapActive || observation.ControlledSurvey)
		{
			return;
		}
		string reason = observation.Reason;
		if (!(reason == "fsd-loop-complete") && !(reason == "fsd-final-loop-complete"))
		{
			return;
		}
		string scenarioKey = observation.ScenarioKey;
		if (scenarioKey != null && DetailedMapScenarioCatalog.TryGetByKey(scenarioKey, out DetailedMapScenarioDefinition _))
		{
			string text;
			if (unmatchedHoardObservedInCurrentRun)
			{
				text = "unmatchedHoard";
			}
			else
			{
				text = ((observation.ClosedAtUtc - observation.StartedAtUtc > CommunityRunLogContract.MinimumDuration) ? "longRun" : null);
			}
			if (text != null && !_observations.Writer.TryWrite(new PendingRunLog(observation, text)))
			{
				_log.Error("Completed long-run log {FileName} could not be queued.", Path.GetFileName(observation.FilePath));
			}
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
				PendingRunLog item;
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
			PendingRunLog item2;
			while (_observations.Reader.TryRead(out item2))
			{
				await PersistAsync(item2).ConfigureAwait(continueOnCapturedContext: false);
			}
		}
		catch (Exception exception)
		{
			_log.Error(exception, "Long detailed-map run-log worker stopped unexpectedly.");
		}
	}

	private async Task PersistAsync(PendingRunLog pending)
	{
		RunRecordingClosedTelemetry observation = pending.Observation;
		try
		{
			CommunityRunLogEnvelope communityRunLogEnvelope = CommunityRunLogContract.CreateEnvelope(await File.ReadAllBytesAsync(observation.FilePath).ConfigureAwait(continueOnCapturedContext: false), observation.ScenarioKey, _clientVersion, pending.UploadReason);
			byte[] array = CommunityRunLogContract.Serialize(communityRunLogEnvelope);
			string finalPath = Path.Combine(_pendingDirectory, communityRunLogEnvelope.LogSha256 + ".json");
			if (File.Exists(finalPath))
			{
				return;
			}
			FileInfo[] array2 = new DirectoryInfo(_pendingDirectory).EnumerateFiles("*.json", SearchOption.TopDirectoryOnly).ToArray();
			long num = array2.Sum((FileInfo file) => file.Length);
			if (array2.Length >= 128 || num + array.Length > 67108864)
			{
				_log.Error("Long-run log spool is full ({FileCount} files, {ByteCount} bytes); {FileName} was not persisted.", array2.Length, num, Path.GetFileName(observation.FilePath));
				return;
			}
			string temporaryPath = Path.Combine(_pendingDirectory, $".{communityRunLogEnvelope.LogSha256}.{Guid.NewGuid():N}.tmp");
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
		catch (Exception ex2) when (ex2 is IOException || ex2 is UnauthorizedAccessException || ex2 is InvalidDataException)
		{
			_log.Error(ex2, "Completed long-run log {FileName} was not eligible for upload.", Path.GetFileName(observation.FilePath));
		}
	}

	private bool IsUnmatched(RawWorldPosition? exactHoard)
	{
		if (!exactHoard.HasValue)
		{
			return false;
		}
		for (int i = 0; i < _frozenFloorCandidates.Length; i++)
		{
			if (RawWorldPosition.CanonicallyEquals(in _frozenFloorCandidates[i], exactHoard.Value))
			{
				return false;
			}
		}
		return true;
	}

	private async Task<UploadAttemptResult> TryUploadAsync()
	{
		string selectedFile = Directory.EnumerateFiles(_pendingDirectory, "*.json", SearchOption.TopDirectoryOnly).OrderBy((string path) => Path.GetFileName(path), StringComparer.Ordinal).FirstOrDefault();
		if (selectedFile == null)
		{
			return UploadAttemptResult.NoPendingLogs;
		}
		byte[] array;
		string payloadId;
		try
		{
			array = await File.ReadAllBytesAsync(selectedFile).ConfigureAwait(continueOnCapturedContext: false);
			CommunityRunLogContract.GetRawLog(CommunityRunLogContract.Parse(array));
			payloadId = CommunityRunLogContract.ComputePayloadId(array);
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidDataException)
		{
			File.Delete(selectedFile);
			_log.Error(ex, "Long-run log spool entry {FileName} is invalid and was deleted.", Path.GetFileName(selectedFile));
			return UploadAttemptResult.LocalEntryRejected;
		}
		try
		{
			using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, _endpoint);
			request.Headers.Add("x-installation-token", _installationToken);
			request.Headers.Add("x-run-log-sha256", payloadId);
			request.Content = new ByteArrayContent(array);
			request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
			using HttpResponseMessage httpResponseMessage = await _httpClient.SendAsync(request).ConfigureAwait(continueOnCapturedContext: false);
			HttpStatusCode statusCode = httpResponseMessage.StatusCode;
			if (statusCode == HttpStatusCode.OK || statusCode == HttpStatusCode.Accepted)
			{
				File.Delete(selectedFile);
				return UploadAttemptResult.Accepted;
			}
			statusCode = httpResponseMessage.StatusCode;
			if (statusCode == HttpStatusCode.BadRequest || statusCode == HttpStatusCode.RequestEntityTooLarge || statusCode == HttpStatusCode.UnsupportedMediaType)
			{
				File.Delete(selectedFile);
				_log.Error("Long-run log {PayloadId} was permanently rejected with HTTP {StatusCode}.", payloadId, (int)httpResponseMessage.StatusCode);
				return UploadAttemptResult.ServerRejected;
			}
			_log.Warning("Long-run log upload returned HTTP {StatusCode}; the pending log will be retried.", (int)httpResponseMessage.StatusCode);
			return UploadAttemptResult.TransientFailure;
		}
		catch (Exception ex2) when (ex2 is HttpRequestException || ex2 is TaskCanceledException || ex2 is IOException)
		{
			_log.Warning(ex2, "Long-run log upload failed; the pending log will be retried.");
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
