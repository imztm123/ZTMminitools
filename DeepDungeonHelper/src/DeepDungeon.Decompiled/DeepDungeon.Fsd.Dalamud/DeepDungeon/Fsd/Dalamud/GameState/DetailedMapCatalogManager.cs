using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using DeepDungeon.Fsd.Core;

namespace DeepDungeon.Fsd.Dalamud.GameState;

internal sealed class DetailedMapCatalogManager : IDisposable
{
	private sealed class LocalCheckState
	{
		public DateTime? LastSuccessfulCheckUtc { get; init; }

		public string? LatestEtag { get; init; }
	}

	private enum CatalogCheckResultKind
	{
		NotModified,
		Updated
	}

	private sealed record CatalogCheckResult(CatalogCheckResultKind Kind, DetailedMapCatalogLatest? Latest, byte[]? CatalogBytes, byte[]? SignatureBytes, byte[]? HoardYieldBytes, string? Etag)
	{
		internal static CatalogCheckResult NotModified(string? etag)
		{
			return new CatalogCheckResult(CatalogCheckResultKind.NotModified, null, null, null, null, etag);
		}

		internal static CatalogCheckResult Updated(DetailedMapCatalogLatest latest, byte[] catalogBytes, byte[] signatureBytes, byte[]? hoardYieldBytes, string? etag)
		{
			return new CatalogCheckResult(CatalogCheckResultKind.Updated, latest, catalogBytes, signatureBytes, hoardYieldBytes, etag);
		}
	}

	private const string CatalogDirectoryName = "DetailedMapCatalogs";

	private const string InstalledPointerFileName = "installed.json";

	private const string CheckStateFileName = "check-state.json";

	private const int MaximumLatestBytes = 16384;

	private const int MaximumCatalogBytes = 2097152;

	private const int MaximumSignatureBytes = 16384;

	private const int MaximumHoardYieldBytes = 4194304;

	private static readonly TimeSpan SuccessfulCheckCooldown = TimeSpan.FromHours(24);

	private static readonly JsonSerializerOptions LocalJsonOptions = new JsonSerializerOptions
	{
		PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
		PropertyNameCaseInsensitive = false,
		WriteIndented = true
	};

	private readonly string _catalogConfigRoot;

	private string _catalogRoot;

	private string _loadedScenarioKey;

	private readonly Uri? _catalogBaseUri;

	private readonly bool _deleteCatalogsWhenDisabled;

	private readonly HttpClient? _httpClient;

	private readonly Dictionary<(int LayoutIndex, int RoomIndex), DetailedMapRoomGraphPresentation> _presentations = new Dictionary<(int, int), DetailedMapRoomGraphPresentation>();

	private DetailedMapCatalog? _currentCatalog;

	private HoardYieldCatalog? _currentHoardYield;

	private DetailedMapCatalogLatest? _installedPointer;

	private DetailedMapRunSnapshot? _activeRun;

	private Task<CatalogCheckResult>? _checkTask;

	private string? _checkScenarioKey;

	private DateTime? _lastSuccessfulCheckUtc;

	private bool _manualRetryRequested;

	private string? _latestEtag;

	private string _localLoadError = string.Empty;

	private string _hoardYieldLoadError = string.Empty;

	private string _lastCheckError = string.Empty;

	private bool _lastEnabled;

	private bool _disposed;

	internal bool HasOnlineCatalogService => _catalogBaseUri != null;

	internal DetailedMapCatalog? CurrentCatalog => _currentCatalog;

	internal DetailedMapCatalog? PresentationCatalog => SelectPresentationCatalog(_activeRun, _currentCatalog);

	internal string? ActiveRunReleaseId => _activeRun?.ReleaseId;

	internal DetailedMapRunSnapshot? ActiveRunSnapshot => _activeRun;

	internal static DetailedMapCatalogManager? Active { get; private set; }

	internal DetailedMapCatalogManager(string pluginConfigDirectory, DetailedMapHostOptions hostOptions, HttpMessageHandler? httpMessageHandler = null)
	{
		Active = this;
		ArgumentException.ThrowIfNullOrWhiteSpace(pluginConfigDirectory, "pluginConfigDirectory");
		ArgumentNullException.ThrowIfNull(hostOptions, "hostOptions");
		string text = (_catalogConfigRoot = Path.GetFullPath(pluginConfigDirectory));
		_loadedScenarioKey = "pt-21-30";
		_catalogRoot = GetScenarioRoot(_loadedScenarioKey);
		string value = text.TrimEnd(new char[2]
		{
			Path.DirectorySeparatorChar,
			Path.AltDirectorySeparatorChar
		}) + Path.DirectorySeparatorChar;
		if (!_catalogRoot.StartsWith(value, StringComparison.OrdinalIgnoreCase))
		{
			throw new InvalidOperationException("Detailed-map catalog directory resolved outside the plugin configuration directory.");
		}
		_catalogBaseUri = hostOptions.CatalogBaseUri;
		_deleteCatalogsWhenDisabled = hostOptions.DeleteCatalogsWhenDisabled;
		if (_catalogBaseUri != null)
		{
			_httpClient = ((httpMessageHandler == null) ? new HttpClient(new HttpClientHandler
			{
				AutomaticDecompression = (DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli)
			}, disposeHandler: true) : new HttpClient(httpMessageHandler, disposeHandler: true));
			_httpClient.Timeout = TimeSpan.FromSeconds(20L);
			_httpClient.DefaultRequestHeaders.UserAgent.ParseAdd("DeepDungeonFsd/2.0");
		}
		else
		{
			if (httpMessageHandler != null)
			{
				httpMessageHandler.Dispose();
				throw new ArgumentException("An HTTP message handler cannot be supplied when no online catalog service is configured.", "httpMessageHandler");
			}
			_httpClient = null;
		}
		LoadCheckState();
		ReloadInstalledCatalog();
	}

	internal static string? GetScenarioKey(int scenarioIndex)
	{
		if (!PilgrimsTraverseAvailability.IsAvailable)
			return null;
		switch (scenarioIndex)
		{
		case 0:
			return DetailedMapScenarioCatalog.PilgrimsTraverse21To30.Key;
		case 1:
			return DetailedMapScenarioCatalog.PilgrimsTraverse31To40.Key;
		default:
			return null;
		}
	}

	internal static DetailedMapCatalog? SelectPresentationCatalog(DetailedMapRunSnapshot? activeRun, DetailedMapCatalog? currentCatalog)
	{
		if (activeRun == null)
		{
			return currentCatalog;
		}
		return activeRun.Catalog;
	}

	internal bool TryGetPresentation(int layoutIndex, int roomIndex, out DetailedMapRoomGraphPresentation presentation)
	{
		if (_activeRun == null)
		{
			return _presentations.TryGetValue((layoutIndex, roomIndex), out presentation);
		}
		return _activeRun.TryGetPresentation(layoutIndex, roomIndex, out presentation);
	}

	internal void Update(bool enabled, string? selectedScenarioKey, bool runActive)
	{
		ThrowIfDisposed();
		EnsureScenarioLoaded(selectedScenarioKey);
		if (_activeRun != null && !runActive)
		{
			ReleaseRunSnapshot();
		}
		CompleteCatalogCheck(enabled, selectedScenarioKey);
		if (!enabled)
		{
			_manualRetryRequested = false;
			_lastEnabled = false;
			if (_deleteCatalogsWhenDisabled && _activeRun == null)
			{
				DeleteDownloadedCatalogs();
			}
			return;
		}
		_lastEnabled = true;
		bool flag = string.IsNullOrWhiteSpace(_lastCheckError) && ShouldCheckForUpdate();
		if (!(_catalogBaseUri == null) && _httpClient != null && IsSupportedScenario(selectedScenarioKey) && _checkTask == null && (_manualRetryRequested || flag))
		{
			_manualRetryRequested = false;
			bool flag2 = IsInstalledReleaseComplete(_currentCatalog, _currentHoardYield);
			_checkScenarioKey = selectedScenarioKey;
			_checkTask = CheckForUpdateAsync(selectedScenarioKey, flag2 ? _installedPointer : null, flag2 ? _latestEtag : null, CancellationToken.None);
		}
	}

	internal void RetryUpdate(bool enabled, string? selectedScenarioKey, bool runActive)
	{
		ThrowIfDisposed();
		if (_checkTask == null)
		{
			_manualRetryRequested = true;
		}
		Update(enabled, selectedScenarioKey, runActive);
	}

	internal bool TryAcquireRunSnapshot(bool useDetailedMap, string? scenarioKey, out DetailedMapRunSnapshot snapshot, out string error)
	{
		ThrowIfDisposed();
		EnsureScenarioLoaded(scenarioKey);
		CompleteCatalogCheck(useDetailedMap, scenarioKey);
		if (_activeRun != null)
		{
			snapshot = null;
			error = "A detailed-map run snapshot is already active.";
			return false;
		}
		if (!useDetailedMap || !IsSupportedScenario(scenarioKey))
		{
			snapshot = new DetailedMapRunSnapshot(DetailedMapRuntimePolicy.PalantirOnly, scenarioKey, null);
			_activeRun = snapshot;
			error = string.Empty;
			return true;
		}
		if (_catalogBaseUri == null)
		{
			snapshot = null;
			error = "此构建未配置详细地图服务。";
			return false;
		}
		if (_currentCatalog == null)
		{
			snapshot = null;
			object obj;
			if (_checkTask != null)
			{
				obj = "The detailed-map data version is still downloading. Please retry when its status is ready.";
			}
			else if (string.IsNullOrWhiteSpace(_lastCheckError))
			{
				obj = ((!string.IsNullOrWhiteSpace(_localLoadError)) ? ("The detailed-map data version is unavailable: " + _localLoadError) : "The detailed-map data version has not been downloaded yet.");
			}
			else
			{
				obj = "The detailed-map data version is unavailable: " + _lastCheckError;
			}
			error = (string)obj;
			return false;
		}
		snapshot = new DetailedMapRunSnapshot(DetailedMapRuntimePolicy.DetailedMap, scenarioKey, _currentCatalog, _presentations, _currentHoardYield);
		_activeRun = snapshot;
		error = string.Empty;
		return true;
	}

	internal void ReleaseRunSnapshot()
	{
		_activeRun = null;
		if (_deleteCatalogsWhenDisabled && !_lastEnabled)
		{
			DeleteDownloadedCatalogs();
		}
	}

	internal DetailedMapCatalogStatusSnapshot GetStatus(bool enabled, string? selectedScenarioKey)
	{
		EnsureScenarioLoaded(selectedScenarioKey);
		bool flag = IsSupportedScenario(selectedScenarioKey);
		string message;
		if (_catalogBaseUri == null)
		{
			message = "此构建未配置详细地图服务。";
		}
		else if (flag)
		{
			if (_checkTask != null)
			{
				message = ((_currentCatalog == null) ? "Downloading and verifying the detailed-map data version..." : ("Checking for updates; data version " + _currentCatalog.ReleaseId + " remains available."));
			}
			else if (_currentCatalog != null)
			{
				message = (string.IsNullOrWhiteSpace(_lastCheckError) ? ("Data version " + _currentCatalog.ReleaseId + " is ready.") : ("Data version " + _currentCatalog.ReleaseId + " is ready; the latest update check failed: " + _lastCheckError));
			}
			else if (string.IsNullOrWhiteSpace(_lastCheckError))
			{
				if (string.IsNullOrWhiteSpace(_localLoadError))
				{
					message = (enabled ? "No detailed-map data version is installed yet." : "Detailed map is disabled.");
				}
				else
				{
					message = "Local detailed-map data version is invalid: " + _localLoadError;
				}
			}
			else
			{
				message = "Detailed-map update failed: " + _lastCheckError;
			}
		}
		else
		{
			message = "Detailed map is not available for this scenario.";
		}
		CountCoverage(_currentCatalog, out var knownSuccessors, out var candidates);
		return new DetailedMapCatalogStatusSnapshot(flag, enabled, _checkTask != null, _currentCatalog != null, _currentCatalog?.ReleaseId, knownSuccessors, candidates, _lastSuccessfulCheckUtc, _checkTask == null && !string.IsNullOrWhiteSpace(_lastCheckError), message);
	}

	private bool ShouldCheckForUpdate()
	{
		if (!IsInstalledReleaseComplete(_currentCatalog, _currentHoardYield))
		{
			return true;
		}
		if (_lastSuccessfulCheckUtc.HasValue)
		{
			return DateTime.UtcNow - _lastSuccessfulCheckUtc.Value >= SuccessfulCheckCooldown;
		}
		return true;
	}

	internal static bool IsInstalledReleaseComplete(DetailedMapCatalog? catalog, HoardYieldCatalog? hoardYield)
	{
		if (catalog != null)
		{
			if (catalog.HoardYieldSha256 != null)
			{
				return hoardYield != null;
			}
			return true;
		}
		return false;
	}

	private void CompleteCatalogCheck(bool enabled, string? selectedScenarioKey)
	{
		Task<CatalogCheckResult> checkTask = _checkTask;
		if (checkTask == null || !checkTask.IsCompleted)
		{
			return;
		}
		string checkScenarioKey = _checkScenarioKey;
		_checkTask = null;
		_checkScenarioKey = null;
		CatalogCheckResult result;
		try
		{
			result = checkTask.GetAwaiter().GetResult();
		}
		catch (Exception ex)
		{
			_lastCheckError = ex.Message;
			Service.Log.Error($"[DetailedMapCatalog] Update check failed: {ex}");
			return;
		}
		if (!enabled || !string.Equals(checkScenarioKey, selectedScenarioKey, StringComparison.Ordinal))
		{
			return;
		}
		try
		{
			if (result.Kind == CatalogCheckResultKind.Updated)
			{
				InstallCatalog(result.Latest, result.CatalogBytes, result.SignatureBytes, result.HoardYieldBytes);
				ReloadInstalledCatalog();
				if (_currentCatalog == null)
				{
					throw new InvalidDataException("The installed detailed-map catalog could not be reloaded.");
				}
			}
			_latestEtag = result.Etag ?? _latestEtag;
			_lastSuccessfulCheckUtc = DateTime.UtcNow;
			_lastCheckError = string.Empty;
			SaveCheckState();
			Service.Log.Info((result.Kind == CatalogCheckResultKind.Updated) ? ("[DetailedMapCatalog] Installed release " + _currentCatalog.ReleaseId + ".") : ("[DetailedMapCatalog] Catalog " + _currentCatalog.ReleaseId + " is current."));
		}
		catch (Exception ex2) when (ex2 is IOException || ex2 is UnauthorizedAccessException || ex2 is InvalidDataException)
		{
			_lastCheckError = ex2.Message;
			Service.Log.Error($"[DetailedMapCatalog] Failed to install verified catalog: {ex2}");
		}
	}

	private async Task<CatalogCheckResult> CheckForUpdateAsync(string scenarioKey, DetailedMapCatalogLatest? installedPointer, string? etag, CancellationToken cancellationToken)
	{
		if (_catalogBaseUri == null || _httpClient == null)
		{
			throw new InvalidOperationException("此构建未配置详细地图服务。");
		}
		Uri requestUri = new Uri(_catalogBaseUri, scenarioKey + "/latest.json");
		using HttpRequestMessage request = new HttpRequestMessage(HttpMethod.Get, requestUri);
		if (installedPointer != null && !string.IsNullOrWhiteSpace(etag) && EntityTagHeaderValue.TryParse(etag, out EntityTagHeaderValue parsedValue))
		{
			request.Headers.IfNoneMatch.Add(parsedValue);
		}
		using HttpResponseMessage response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
		if (response.StatusCode == HttpStatusCode.NotModified)
		{
			if (installedPointer == null)
			{
				throw new InvalidDataException("The catalog endpoint returned 304 without a valid local catalog.");
			}
			return CatalogCheckResult.NotModified(response.Headers.ETag?.ToString());
		}
		if (response.StatusCode != HttpStatusCode.OK)
		{
			throw new HttpRequestException($"Catalog latest request returned HTTP {(int)response.StatusCode}.", null, response.StatusCode);
		}
		DetailedMapCatalogLatest latest = DetailedMapCatalogContract.ParseLatest(await ReadBoundedAsync(response, 16384, cancellationToken).ConfigureAwait(continueOnCapturedContext: false));
		ValidateLatestPaths(latest, scenarioKey);
		if (installedPointer != null && string.Equals(installedPointer.ReleaseId, latest.ReleaseId, StringComparison.Ordinal) && string.Equals(installedPointer.CatalogSha256, latest.CatalogSha256, StringComparison.Ordinal))
		{
			return CatalogCheckResult.NotModified(response.Headers.ETag?.ToString());
		}
		byte[] catalogBytes = await GetBoundedAsync(new Uri(_catalogBaseUri, latest.CatalogPath), 2097152, cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
		byte[] signatureBytes = await GetBoundedAsync(new Uri(_catalogBaseUri, latest.SignaturePath), 16384, cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
		DetailedMapCatalog downloadedCatalog = ValidateDownloadedCatalog(latest, catalogBytes, signatureBytes, scenarioKey);
		byte[] array = null;
		if (downloadedCatalog.HoardYieldSha256 != null)
		{
			string relativeUri = $"{latest.ScenarioKey}/{latest.ReleaseId}/{"hoard-yield-catalog.json"}";
			array = await GetBoundedAsync(new Uri(_catalogBaseUri, relativeUri), 4194304, cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
			ValidateHoardYield(downloadedCatalog, array);
		}
		return CatalogCheckResult.Updated(latest, catalogBytes, signatureBytes, array, response.Headers.ETag?.ToString());
	}

	private async Task<byte[]> GetBoundedAsync(Uri uri, int maximumBytes, CancellationToken cancellationToken)
	{
		if (_httpClient == null)
		{
			throw new InvalidOperationException("此构建未配置详细地图服务。");
		}
		using HttpResponseMessage response = await _httpClient.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
		if (response.StatusCode != HttpStatusCode.OK)
		{
			throw new HttpRequestException($"Catalog object request returned HTTP {(int)response.StatusCode}.", null, response.StatusCode);
		}
		return await ReadBoundedAsync(response, maximumBytes, cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
	}

	private static async Task<byte[]> ReadBoundedAsync(HttpResponseMessage response, int maximumBytes, CancellationToken cancellationToken)
	{
		long? declaredContentLength = response.Content.Headers.ContentLength;
		if (declaredContentLength > maximumBytes)
		{
			throw new InvalidDataException($"Catalog response exceeds the {maximumBytes}-byte limit.");
		}
		byte[] result;
		await using (Stream stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(continueOnCapturedContext: false))
		{
			using MemoryStream output = new MemoryStream((int)((declaredContentLength.HasValue && declaredContentLength.Value > 0 && declaredContentLength.Value <= maximumBytes) ? declaredContentLength.Value : Math.Min(maximumBytes, 65536)));
			byte[] buffer = new byte[16384];
			while (true)
			{
				int num = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(continueOnCapturedContext: false);
				if (num == 0)
				{
					break;
				}
				if (output.Length + num > maximumBytes)
				{
					throw new InvalidDataException($"Catalog response exceeds the {maximumBytes}-byte limit.");
				}
				output.Write(buffer, 0, num);
			}
			result = output.ToArray();
		}
		return result;
	}

	private void InstallCatalog(DetailedMapCatalogLatest latest, byte[] catalogBytes, byte[] signatureBytes, byte[]? hoardYieldBytes)
	{
		DetailedMapCatalog detailedMapCatalog = ValidateDownloadedCatalog(latest, catalogBytes, signatureBytes, latest.ScenarioKey);
		if (detailedMapCatalog.HoardYieldSha256 != null)
		{
			if (hoardYieldBytes == null)
			{
				throw new InvalidDataException("Signed catalog requires a hoard-yield artifact.");
			}
			ValidateHoardYield(detailedMapCatalog, hoardYieldBytes);
		}
		string text = Path.Combine(_catalogRoot, "releases");
		Directory.CreateDirectory(text);
		string releaseDirectory = GetReleaseDirectory(latest);
		bool flag = false;
		if (Directory.Exists(releaseDirectory))
		{
			try
			{
				ValidateDownloadedCatalog(latest, File.ReadAllBytes(Path.Combine(releaseDirectory, "catalog.json")), File.ReadAllBytes(Path.Combine(releaseDirectory, "catalog.sig.json")), latest.ScenarioKey);
				if (detailedMapCatalog.HoardYieldSha256 != null)
				{
					ValidateHoardYield(detailedMapCatalog, File.ReadAllBytes(Path.Combine(releaseDirectory, "hoard-yield-catalog.json")));
				}
				flag = true;
			}
			catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidDataException)
			{
				Directory.Delete(releaseDirectory, recursive: true);
			}
		}
		if (!flag)
		{
			string text2 = Path.Combine(text, $".{latest.ReleaseId}.{Guid.NewGuid():N}.tmp");
			Directory.CreateDirectory(text2);
			try
			{
				File.WriteAllBytes(Path.Combine(text2, "catalog.json"), catalogBytes);
				File.WriteAllBytes(Path.Combine(text2, "catalog.sig.json"), signatureBytes);
				if (hoardYieldBytes != null)
				{
					File.WriteAllBytes(Path.Combine(text2, "hoard-yield-catalog.json"), hoardYieldBytes);
				}
				Directory.Move(text2, releaseDirectory);
			}
			catch
			{
				try
				{
					if (Directory.Exists(text2))
					{
						Directory.Delete(text2, recursive: true);
					}
				}
				catch
				{
				}
				throw;
			}
		}
		WriteAtomic(Path.Combine(_catalogRoot, "installed.json"), DetailedMapCatalogContract.SerializeLatest(latest));
		RetainInstalledRelease(releaseDirectory);
	}

	private void ReloadInstalledCatalog()
	{
		_currentCatalog = null;
		_currentHoardYield = null;
		_installedPointer = null;
		_presentations.Clear();
		_localLoadError = string.Empty;
		_hoardYieldLoadError = string.Empty;
		string path = Path.Combine(_catalogRoot, "installed.json");
		if (!File.Exists(path))
		{
			return;
		}
		try
		{
			DetailedMapCatalogLatest detailedMapCatalogLatest = DetailedMapCatalogContract.ParseLatest(File.ReadAllBytes(path));
			ValidateLatestPaths(detailedMapCatalogLatest, detailedMapCatalogLatest.ScenarioKey);
			string releaseDirectory = GetReleaseDirectory(detailedMapCatalogLatest);
			byte[] array = File.ReadAllBytes(Path.Combine(releaseDirectory, "catalog.json"));
			byte[] array2 = File.ReadAllBytes(Path.Combine(releaseDirectory, "catalog.sig.json"));
			DetailedMapCatalog detailedMapCatalog = ValidateDownloadedCatalog(detailedMapCatalogLatest, array, array2, detailedMapCatalogLatest.ScenarioKey);
			if (detailedMapCatalog.HoardYieldSha256 != null)
			{
				try
				{
					byte[] array3 = File.ReadAllBytes(Path.Combine(releaseDirectory, "hoard-yield-catalog.json"));
					_currentHoardYield = ValidateHoardYield(detailedMapCatalog, array3);
				}
				catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException || ex is InvalidDataException || ex is JsonException) ? true : false)
				{
					_hoardYieldLoadError = ex.Message;
					Service.Log.Warning("[DetailedMapCatalog] Hoard-yield artifact unavailable: " + ex.Message);
				}
			}
			detailedMapCatalog.WarmRoomLookup();
			DetailedMapCatalogRoom[] rooms = detailedMapCatalog.Rooms;
			foreach (DetailedMapCatalogRoom detailedMapCatalogRoom in rooms)
			{
				_presentations.Add((detailedMapCatalogRoom.LayoutIndex, detailedMapCatalogRoom.RoomIndex), DetailedMapRoomGraphAnalyzer.Analyze(detailedMapCatalogRoom));
			}
			_currentCatalog = detailedMapCatalog;
			_installedPointer = detailedMapCatalogLatest;
			RetainInstalledRelease(releaseDirectory);
			Service.Log.Info($"[DetailedMapCatalog] Loaded release {detailedMapCatalog.ReleaseId}; rooms={detailedMapCatalog.Rooms.Length}.");
		}
		catch (Exception ex2) when ((ex2 is IOException || ex2 is UnauthorizedAccessException || ex2 is InvalidDataException || ex2 is JsonException) ? true : false)
		{
			_localLoadError = ex2.Message;
			Service.Log.Error($"[DetailedMapCatalog] Local catalog is invalid: {ex2}");
		}
	}

	private static DetailedMapCatalog ValidateDownloadedCatalog(DetailedMapCatalogLatest latest, ReadOnlySpan<byte> catalogBytes, ReadOnlySpan<byte> signatureBytes, string expectedScenarioKey)
	{
		ValidateLatestPaths(latest, expectedScenarioKey);
		DetailedMapCatalog detailedMapCatalog = DetailedMapCatalogContract.Parse(catalogBytes);
		DetailedMapCatalogSignature detailedMapCatalogSignature = DetailedMapCatalogContract.ParseSignature(signatureBytes);
		string b = DetailedMapCatalogContract.ComputeSha256(catalogBytes);
		if (!string.Equals(latest.CatalogSha256, b, StringComparison.Ordinal) || !string.Equals(detailedMapCatalogSignature.CatalogSha256, b, StringComparison.Ordinal) || !string.Equals(detailedMapCatalog.ScenarioKey, latest.ScenarioKey, StringComparison.Ordinal) || !string.Equals(detailedMapCatalog.ReleaseId, latest.ReleaseId, StringComparison.Ordinal) || !string.Equals(detailedMapCatalog.ModelSha256, latest.ModelSha256, StringComparison.Ordinal) || !DetailedMapCatalogTrust.Verify(catalogBytes, detailedMapCatalogSignature))
		{
			throw new InvalidDataException("Detailed-map catalog hash, scope, release, or signature validation failed.");
		}
		return detailedMapCatalog;
	}

	private static HoardYieldCatalog ValidateHoardYield(DetailedMapCatalog catalog, ReadOnlySpan<byte> bytes)
	{
		if (catalog.HoardYieldSha256 == null || !string.Equals(catalog.HoardYieldSha256, HoardYieldCatalogContract.ComputeSha256(bytes), StringComparison.Ordinal))
		{
			throw new InvalidDataException("Hoard-yield artifact hash validation failed.");
		}
		HoardYieldCatalog hoardYieldCatalog = HoardYieldCatalogContract.Parse(bytes);
		HoardYieldCatalogContract.ValidateCompatibility(catalog, hoardYieldCatalog);
		return hoardYieldCatalog;
	}

	private static void ValidateLatestPaths(DetailedMapCatalogLatest latest, string expectedScenarioKey)
	{
		if (!string.Equals(latest.ScenarioKey, expectedScenarioKey, StringComparison.Ordinal))
		{
			throw new InvalidDataException("Detailed-map latest pointer has the wrong scenario.");
		}
		string b = $"{latest.ScenarioKey}/{latest.ReleaseId}/{"catalog.json"}";
		string b2 = $"{latest.ScenarioKey}/{latest.ReleaseId}/{"catalog.sig.json"}";
		if (!string.Equals(latest.CatalogPath, b, StringComparison.Ordinal) || !string.Equals(latest.SignaturePath, b2, StringComparison.Ordinal))
		{
			throw new InvalidDataException("Detailed-map latest pointer contains unexpected object paths.");
		}
	}

	private string GetReleaseDirectory(DetailedMapCatalogLatest latest)
	{
		return Path.Combine(_catalogRoot, "releases", latest.ReleaseId + "-" + latest.CatalogSha256.Substring(0, 12));
	}

	private void RetainInstalledRelease(string installedDirectory)
	{
		string fullPath = Path.GetFullPath(Path.Combine(_catalogRoot, "releases"));
		string fullPath2 = Path.GetFullPath(installedDirectory);
		string value = GetValidatedCatalogParent() + Path.DirectorySeparatorChar;
		if (!fullPath.StartsWith(value, StringComparison.OrdinalIgnoreCase) || !string.Equals(Path.GetDirectoryName(fullPath2), fullPath, StringComparison.OrdinalIgnoreCase))
		{
			throw new InvalidOperationException("Catalog retention resolved outside its release directory.");
		}
		if (!Directory.Exists(fullPath2))
		{
			return;
		}
		try
		{
			foreach (string item in Directory.EnumerateDirectories(fullPath))
			{
				if (!string.Equals(Path.GetFullPath(item), fullPath2, StringComparison.OrdinalIgnoreCase) && (File.GetAttributes(item) & FileAttributes.ReparsePoint) == 0)
				{
					try
					{
						Directory.Delete(item, recursive: true);
					}
					catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
					{
						Service.Log.Warning("[DetailedMapCatalog] Retired release could not be removed: " + ex.Message);
					}
				}
			}
		}
		catch (Exception ex2) when (ex2 is IOException || ex2 is UnauthorizedAccessException)
		{
			Service.Log.Warning("[DetailedMapCatalog] Release retention could not be completed: " + ex2.Message);
		}
	}

	private void DeleteDownloadedCatalogs()
	{
		string value = GetValidatedCatalogParent().TrimEnd(new char[2]
		{
			Path.DirectorySeparatorChar,
			Path.AltDirectorySeparatorChar
		}) + Path.DirectorySeparatorChar;
		bool flag = false;
		try
		{
			foreach (DetailedMapScenarioDefinition definition in DetailedMapScenarioCatalog.Definitions)
			{
				string scenarioRoot = GetScenarioRoot(definition.Key);
				if (!scenarioRoot.StartsWith(value, StringComparison.OrdinalIgnoreCase))
				{
					throw new InvalidOperationException("Detailed-map scenario catalog resolved outside its validated parent.");
				}
				if (Directory.Exists(scenarioRoot))
				{
					Directory.Delete(scenarioRoot, recursive: true);
					flag = true;
				}
			}
			ClearLocalCatalogState();
			if (flag)
			{
				Service.Log.Info("[DetailedMapCatalog] Downloaded catalogs were removed because detailed map was disabled.");
			}
		}
		catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
		{
			_lastCheckError = "Downloaded detailed-map catalogs could not be removed: " + ex.Message;
			Service.Log.Error("[DetailedMapCatalog] " + _lastCheckError);
		}
	}

	private void ClearLocalCatalogState()
	{
		_currentCatalog = null;
		_currentHoardYield = null;
		_installedPointer = null;
		_presentations.Clear();
		_lastSuccessfulCheckUtc = null;
		_latestEtag = null;
		_localLoadError = string.Empty;
		_hoardYieldLoadError = string.Empty;
	}

	private void LoadCheckState()
	{
		string path = Path.Combine(_catalogRoot, "check-state.json");
		if (!File.Exists(path))
		{
			return;
		}
		try
		{
			LocalCheckState localCheckState = JsonSerializer.Deserialize<LocalCheckState>(File.ReadAllBytes(path), LocalJsonOptions);
			if (localCheckState == null)
			{
				throw new InvalidDataException("Catalog check state is empty.");
			}
			_lastSuccessfulCheckUtc = localCheckState.LastSuccessfulCheckUtc?.ToUniversalTime();
			_latestEtag = localCheckState.LatestEtag;
		}
		catch (Exception ex) when ((ex is IOException || ex is UnauthorizedAccessException || ex is JsonException || ex is InvalidDataException) ? true : false)
		{
			Service.Log.Warning("[DetailedMapCatalog] Ignoring invalid local check state: " + ex.Message);
		}
	}

	private void SaveCheckState()
	{
		LocalCheckState value = new LocalCheckState
		{
			LastSuccessfulCheckUtc = _lastSuccessfulCheckUtc,
			LatestEtag = _latestEtag
		};
		WriteAtomic(Path.Combine(_catalogRoot, "check-state.json"), JsonSerializer.SerializeToUtf8Bytes(value, LocalJsonOptions));
	}

	private static void WriteAtomic(string path, byte[] bytes)
	{
		string? directoryName = Path.GetDirectoryName(path);
		if (string.IsNullOrWhiteSpace(directoryName))
		{
			throw new InvalidDataException("Atomic-write path has no directory.");
		}
		Directory.CreateDirectory(directoryName);
		string text = Path.Combine(directoryName, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
		try
		{
			File.WriteAllBytes(text, bytes);
			File.Move(text, path, overwrite: true);
		}
		catch
		{
			try
			{
				if (File.Exists(text))
				{
					File.Delete(text);
				}
			}
			catch
			{
			}
			throw;
		}
	}

	private static bool IsSupportedScenario(string? scenarioKey)
	{
		DetailedMapScenarioDefinition scenario;
		return DetailedMapScenarioCatalog.TryGetByKey(scenarioKey, out scenario);
	}

	private string GetValidatedCatalogParent()
	{
		string fullPath = Path.GetFullPath(Path.Combine(_catalogConfigRoot, "DetailedMapCatalogs"));
		string value = _catalogConfigRoot.TrimEnd(new char[2]
		{
			Path.DirectorySeparatorChar,
			Path.AltDirectorySeparatorChar
		}) + Path.DirectorySeparatorChar;
		if (!fullPath.StartsWith(value, StringComparison.OrdinalIgnoreCase))
		{
			throw new InvalidOperationException("Detailed-map catalog parent resolved outside the plugin configuration directory.");
		}
		return fullPath;
	}

	private string GetScenarioRoot(string scenarioKey)
	{
		return Path.GetFullPath(Path.Combine(_catalogConfigRoot, "DetailedMapCatalogs", scenarioKey));
	}

	private void EnsureScenarioLoaded(string? scenarioKey)
	{
		if (IsSupportedScenario(scenarioKey) && !string.Equals(_loadedScenarioKey, scenarioKey, StringComparison.Ordinal))
		{
			if (_activeRun != null)
			{
				throw new InvalidOperationException("The detailed-map scenario cannot change while a run snapshot is active.");
			}
			_loadedScenarioKey = scenarioKey;
			_catalogRoot = GetScenarioRoot(_loadedScenarioKey);
			ClearLocalCatalogState();
			_lastCheckError = string.Empty;
			_manualRetryRequested = false;
			LoadCheckState();
			ReloadInstalledCatalog();
		}
	}

	private static void CountCoverage(DetailedMapCatalog? catalog, out int knownSuccessors, out int candidates)
	{
		knownSuccessors = 0;
		candidates = 0;
		if (catalog == null)
		{
			return;
		}
		DetailedMapCatalogRoom[] rooms = catalog.Rooms;
		foreach (DetailedMapCatalogRoom detailedMapCatalogRoom in rooms)
		{
			candidates += detailedMapCatalogRoom.Candidates.Length;
			DetailedMapCatalogCandidate[] candidates2 = detailedMapCatalogRoom.Candidates;
			for (int j = 0; j < candidates2.Length; j++)
			{
				if (candidates2[j].Successor.State == DetailedMapSuccessorState.ObservedUnique)
				{
					knownSuccessors++;
				}
			}
		}
	}

	private void ThrowIfDisposed()
	{
		ObjectDisposedException.ThrowIf(_disposed, this);
	}

	public void Dispose()
	{
		if (!_disposed)
		{
			if (Active == this)
			{
				Active = null;
			}
			_activeRun = null;
			_httpClient?.Dispose();
			_disposed = true;
		}
	}
}
