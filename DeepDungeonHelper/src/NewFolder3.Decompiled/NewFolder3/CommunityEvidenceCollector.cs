using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading.Channels;
using System.Threading.Tasks;
using Dalamud.Plugin.Services;
using DeepDungeon.Fsd.Core;

namespace NewFolder3;

internal sealed class CommunityEvidenceCollector : IFloorEvidenceObserver, IDisposable
{
	private enum UploadAttemptResult
	{
		NoPendingEvidence,
		Accepted,
		LocalEntryRejected,
		ServerRejected,
		TransientFailure
	}

	private const int MaximumSpoolFiles = 4096;

	private const long MaximumSpoolBytes = 67108864L;

	private static readonly TimeSpan UploadInterval = TimeSpan.FromSeconds(30L);

	private static readonly TimeSpan MaximumRetryDelay = TimeSpan.FromHours(1);

	private readonly string _pendingDirectory;

	private readonly string _installationToken;

	private readonly Uri _endpoint;

	private readonly IPluginLog _log;

	private readonly HttpClient _httpClient;

	private readonly Channel<DetailedMapFloorEvidence> _observations = Channel.CreateUnbounded<DetailedMapFloorEvidence>(new UnboundedChannelOptions
	{
		SingleReader = true,
		SingleWriter = false,
		AllowSynchronousContinuations = false
	});

	private readonly object _runStateLock = new object();

	private readonly Task _worker;

	private bool _runActive;

	private bool _captureCurrentRun;

	private string? _catalogReleaseForCurrentRun;

	private bool _stopping;

	private int _consecutiveUploadFailures;

	public CommunityEvidenceCollector(string pluginConfigDirectory, string installationToken, Uri endpoint, IPluginLog log, HttpMessageHandler? httpMessageHandler = null)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(pluginConfigDirectory, "pluginConfigDirectory");
		ArgumentException.ThrowIfNullOrWhiteSpace(installationToken, "installationToken");
		ArgumentNullException.ThrowIfNull(endpoint, "endpoint");
		ArgumentNullException.ThrowIfNull(log, "log");
		_pendingDirectory = Path.Combine(pluginConfigDirectory, "DetailedMapEvidence", "pending");
		_installationToken = installationToken;
		_endpoint = endpoint;
		_log = log;
		_httpClient = ((httpMessageHandler == null) ? new HttpClient() : new HttpClient(httpMessageHandler, disposeHandler: true));
		_httpClient.Timeout = TimeSpan.FromSeconds(20L);
		Directory.CreateDirectory(_pendingDirectory);
		_worker = Task.Run((Func<Task?>)WorkerLoopAsync);
	}

	public void ObserveRunState(bool isRunActive, bool detailedMapEnabled, string? catalogReleaseUsed)
	{
		lock (_runStateLock)
		{
			if (!_stopping)
			{
				if (!_runActive & isRunActive)
				{
					_captureCurrentRun = detailedMapEnabled;
					_catalogReleaseForCurrentRun = (detailedMapEnabled ? catalogReleaseUsed : null);
				}
				else if (_runActive && !isRunActive)
				{
					_captureCurrentRun = false;
					_catalogReleaseForCurrentRun = null;
				}
				_runActive = isRunActive;
			}
		}
	}

	public void OnFloorEvidencePersisted(FloorEvidenceBundle bundle)
	{
		ArgumentNullException.ThrowIfNull(bundle, "bundle");
		string catalogReleaseForCurrentRun;
		lock (_runStateLock)
		{
			if (_stopping || !_captureCurrentRun)
			{
				return;
			}
			catalogReleaseForCurrentRun = _catalogReleaseForCurrentRun;
		}
		if (!DetailedMapEvidenceProjector.TryProject(bundle, catalogReleaseForCurrentRun, out DetailedMapFloorEvidence evidence, out string rejectionReason))
		{
			if (!string.Equals(rejectionReason, "unsupported-scenario-scope", StringComparison.Ordinal))
			{
				_log.Warning("Detailed-map evidence projection rejected floor {FloorInstanceId}: {Reason}", bundle.FloorInstanceId, rejectionReason);
			}
		}
		else if (evidence == null || !_observations.Writer.TryWrite(evidence))
		{
			_log.Error("Detailed-map evidence could not be queued for floor {FloorInstanceId}.", bundle.FloorInstanceId);
		}
	}

	private async Task WorkerLoopAsync()
	{
		DateTime nextUploadAttempt = DateTime.UtcNow;
		try
		{
			while (true)
			{
				if (_observations.Reader.TryRead(out DetailedMapFloorEvidence item))
				{
					await PersistAsync(item).ConfigureAwait(continueOnCapturedContext: false);
					continue;
				}
				lock (_runStateLock)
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
				bool flag = await Task.WhenAny(observationAvailable, task).ConfigureAwait(continueOnCapturedContext: false) == observationAvailable;
				if (flag)
				{
					flag = !(await observationAvailable.ConfigureAwait(continueOnCapturedContext: false));
				}
				if (flag)
				{
					break;
				}
			}
			DetailedMapFloorEvidence item2;
			while (_observations.Reader.TryRead(out item2))
			{
				await PersistAsync(item2).ConfigureAwait(continueOnCapturedContext: false);
			}
		}
		catch (Exception exception)
		{
			_log.Error(exception, "Detailed-map community evidence worker stopped unexpectedly.");
		}
	}

	private async Task PersistAsync(DetailedMapFloorEvidence evidence)
	{
		byte[] array = DetailedMapEvidenceContract.SerializeCanonical(DetailedMapEvidenceContract.CreateCanonicalBatch(new _003C_003Ez__ReadOnlySingleElementList<DetailedMapFloorEvidence>(evidence)));
		string text = DetailedMapEvidenceContract.ComputeBatchId(array);
		string finalPath = Path.Combine(_pendingDirectory, text + ".json");
		if (File.Exists(finalPath))
		{
			return;
		}
		FileInfo[] array2 = new DirectoryInfo(_pendingDirectory).EnumerateFiles("*.json", SearchOption.TopDirectoryOnly).ToArray();
		long num = array2.Sum((FileInfo file) => file.Length);
		if (array2.Length >= 4096 || num + array.Length > 67108864)
		{
			_log.Error("Detailed-map evidence spool is full ({FileCount} files, {ByteCount} bytes); floor {FloorInstanceId} was not persisted.", array2.Length, num, evidence.FloorInstanceId);
			return;
		}
		string temporaryPath = Path.Combine(_pendingDirectory, $".{text}.{Guid.NewGuid():N}.tmp");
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
			return UploadAttemptResult.NoPendingEvidence;
		}
		List<DetailedMapFloorEvidence> floors = new List<DetailedMapFloorEvidence>(selectedFiles.Length);
		string[] array = selectedFiles;
		foreach (string file in array)
		{
			try
			{
				DetailedMapEvidenceBatch detailedMapEvidenceBatch = DetailedMapEvidenceContract.Parse(await File.ReadAllBytesAsync(file).ConfigureAwait(continueOnCapturedContext: false));
				if (detailedMapEvidenceBatch.Floors.Length != 1)
				{
					throw new InvalidDataException("Spool entry must contain exactly one floor.");
				}
				floors.Add(detailedMapEvidenceBatch.Floors[0]);
			}
			catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidDataException)
			{
				File.Delete(file);
				_log.Error(ex, "Detailed-map evidence spool entry {FileName} is invalid and was deleted.", Path.GetFileName(file));
				return UploadAttemptResult.LocalEntryRejected;
			}
		}
		byte[] array2;
		string batchId;
		try
		{
			array2 = DetailedMapEvidenceContract.SerializeCanonical(DetailedMapEvidenceContract.CreateCanonicalBatch(floors));
			batchId = DetailedMapEvidenceContract.ComputeBatchId(array2);
		}
		catch (InvalidDataException exception)
		{
			string[] array3 = selectedFiles;
			for (int num2 = 0; num2 < array3.Length; num2++)
			{
				File.Delete(array3[num2]);
			}
			_log.Error(exception, "Detailed-map evidence batch was invalid and its entries were deleted.");
			return UploadAttemptResult.LocalEntryRejected;
		}
		try
		{
			using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Post, _endpoint);
			request.Headers.Add("x-installation-token", _installationToken);
			request.Headers.Add("x-evidence-sha256", batchId);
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
				_log.Debug("Uploaded detailed-map evidence batch {BatchId} ({FloorCount} floors).", batchId, floors.Count);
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
				_log.Error("Detailed-map evidence batch {BatchId} was permanently rejected with HTTP {StatusCode}; entries were deleted.", batchId, (int)httpResponseMessage.StatusCode);
				return UploadAttemptResult.ServerRejected;
			}
			_log.Warning("Detailed-map evidence upload returned HTTP {StatusCode}; pending evidence will be retried.", (int)httpResponseMessage.StatusCode);
			return UploadAttemptResult.TransientFailure;
		}
		catch (Exception ex2) when (ex2 is HttpRequestException || ex2 is TaskCanceledException || ex2 is IOException)
		{
			_log.Warning(ex2, "Detailed-map evidence upload failed; pending evidence will be retried.");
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

	public void Dispose()
	{
		lock (_runStateLock)
		{
			if (_stopping)
			{
				return;
			}
			_stopping = true;
			_captureCurrentRun = false;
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
}
