#nullable enable
// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-23.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace DeepDungeon.Fsd.Dalamud.Runtime;

internal sealed class DeepDungeonRunRecorder : IDisposable
{
	private StreamWriter? _itemSummary;
    private RunFloorLabel _floors;
    private bool _summaryFailed;

	internal const int IncidentSnapshotCapacity = 280;

	internal const int MaxRetainedIncidentSnapshots = 60;

	internal const int MaxIncidentSnapshotsPerSession = 10;

	private readonly string _filePath;

	private readonly string _incidentDirectory;

	private readonly string _hostVersion;

	private readonly StreamWriter _writer;

	private readonly JsonSerializerOptions _jsonOptions = new JsonSerializerOptions
	{
		WriteIndented = false
	};

	private readonly object _incidentLock = new object();

	private readonly Queue<string> _incidentBuffer = new Queue<string>(IncidentSnapshotCapacity);

	private readonly HashSet<string> _incidentKeys = new HashSet<string>(StringComparer.Ordinal);

	private int _incidentSnapshotCount;

	private bool _disposed;

	private readonly Dictionary<string, (string Key, DateTime AtUtc, string Json)> _writeState = new();
	private readonly Dictionary<string, int> _collapsedByReason = new();
	private readonly Dictionary<string, DateTime> _lastDropAtUtc = new();

	public string FilePath => _filePath;

	public DateTime StartedAtUtc { get; }

	public DeepDungeonRunRecorder(string sessionName, string? hostVersion = null, string? logDirectory = null)
	{
		string text = logDirectory ?? GetLogDirectory();
		Directory.CreateDirectory(text);
		_hostVersion = string.IsNullOrWhiteSpace(hostVersion) ? "unknown" : hostVersion;
		_incidentDirectory = Path.Combine(text, "Incidents");
		StartedAtUtc = DateTime.UtcNow;
		string text2 = StartedAtUtc.ToString("yyyyMMdd-HHmmss");
		string text3 = SanitizeFileSegment(sessionName);
		_filePath = Path.Combine(text, text2 + "-" + text3 + ".jsonl");
		FileStream file;
		try
		{
			file = new FileStream(_filePath, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
		}
		catch (IOException) when (File.Exists(_filePath))
		{
			// Rapid restart: keep the original log and the conventional session suffix.
			_filePath = Path.Combine(text, $"{text2}-{Guid.NewGuid():N}-{text3}.jsonl");
			file = new FileStream(_filePath, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
		}
		_writer = new StreamWriter(file, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
		{
			AutoFlush = true
		};
        RunLogArchive.Queue(text, _filePath);
	}

	public static string GetLogDirectory()
	{
		return Path.Combine(Service.PluginInterface.GetPluginConfigDirectory(), "DeepDungeonRuns");
	}

	public static string GetIncidentDirectory()
	{
		return GetIncidentDirectory(GetLogDirectory());
	}

	internal static string GetIncidentDirectory(string logDirectory)
	{
		return Path.Combine(logDirectory, "Incidents");
	}

	internal static void RetainApplicableRunLogFiles(string logDirectory, string activeFilePath, string searchPattern = "*.jsonl")
	{
        if (searchPattern == "*.jsonl")
        {
            RunLogArchive.Maintain(logDirectory,activeFilePath,DateTime.UtcNow);
            return;
        }
        // The raw map-evidence journal has its own separate retention budget.
		string[] files = Directory.GetFiles(logDirectory, searchPattern);
		string fullPath = Path.GetFullPath(activeFilePath);
		DateTime cutoff = DateTime.UtcNow.AddHours(-24);
		FileInfo[] array = new FileInfo[files.Length];
		for (int i = 0; i < files.Length; i++)
		{
			array[i] = new FileInfo(files[i]);
		}
		Array.Sort(array, CompareNewestFirst);
		HashSet<string> hashSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { fullPath };
		for (int j = 0; j < array.Length; j++)
		{
			if (hashSet.Count >= 5)
			{
				break;
			}
			if (array[j].LastWriteTimeUtc < cutoff)
			{
				continue;
			}
			hashSet.Add(array[j].FullName);
		}
		for (int k = 0; k < array.Length; k++)
		{
			if (!hashSet.Contains(array[k].FullName))
			{
				array[k].Delete();
			}
		}
	}

	private static int CompareNewestFirst(FileInfo left, FileInfo right)
	{
		int num = right.LastWriteTimeUtc.CompareTo(left.LastWriteTimeUtc);
		if (num != 0)
		{
			return num;
		}
		return string.CompareOrdinal(right.Name, left.Name);
	}

	public void Record(string eventType, object? data)
	{
		if (_disposed)
		{
			return;
		}
		DateTime nowUtc = DateTime.UtcNow;
		Dictionary<string, object?>? fields = ToDictionary(data);
        if(eventType=="controller-initialized")TwTrace.Annotate(fields);
        if (fields!=null && RunFloorLabel.Marker(eventType))
        {
            _floors=_floors.Track(eventType,fields);
            if (eventType=="run-recorder-closing" && _floors.First>0)
            {
                fields["firstFloor"]=_floors.First;
                fields["lastFloor"]=_floors.Last;
                if (_floors.Dungeon>0) fields["dungeonId"]=_floors.Dungeon;
            }
        }
		if (eventType == "floor-object-evidence-refreshed" && fields != null && fields.TryGetValue("materialChanged", out object? mc) && mc is false)
		{
			return;
		}
		// Only route events compare full payloads. Do not serialize ignored events.
		if (eventType is "site-route" or "hoard-abandon-decision")
		{
			string jsonData = fields == null ? "null" : JsonSerializer.Serialize(fields, _jsonOptions);
			if (_writeState.TryGetValue(eventType, out var routeState) && routeState.Json == jsonData) return;
			_writeState[eventType] = (string.Empty, nowUtc, jsonData);
		}
		else if (eventType is "coord-tick" or "coord-encounter")
		{
			string fingerprint = string.Join("|", new[] { "op", "opState", "head", "navFailure", "room", "inCombat", "objective", "status", "work", "failure", "attack", "targetId", "holding", "searching", "roomIndex" }
				.Select(key => fields != null && fields.TryGetValue(key, out object? v) ? key + "=" + JsonSerializer.Serialize(v) : key + "="));
			if (_writeState.TryGetValue(eventType, out var state) && state.Key == fingerprint && (nowUtc - state.AtUtc).TotalMilliseconds < 2000) return;
			_writeState[eventType] = (fingerprint, nowUtc, string.Empty);
		}
		if (eventType == "coord-continuation-dropped" && fields != null)
		{
			string reason = fields.TryGetValue("reason", out object? rv) ? rv?.ToString() ?? "" : "";
			if (_lastDropAtUtc.TryGetValue(reason, out DateTime last) && (nowUtc - last).TotalMilliseconds < 1000)
			{
				_collapsedByReason[reason] = (_collapsedByReason.TryGetValue(reason, out int c) ? c : 0) + 1;
				return;
			}
			_lastDropAtUtc[reason] = nowUtc;
			fields["collapsedCount"] = _collapsedByReason.TryGetValue(reason, out int collapsed) ? collapsed : 0;
			_collapsedByReason[reason] = 0;
		}
		if (eventType == "coord-encounter" && fields != null)
		{
			foreach (string redundant in new[] { "schema", "planner", "scoreKind", "movementModel", "snapshotPresent" }) fields.Remove(redundant);
		}
		string value = JsonSerializer.Serialize(new
		{
			timestampUtc = nowUtc,
			eventType = eventType,
			data = fields ?? data
		}, _jsonOptions);
		_writer.WriteLine(value);
        if (!_summaryFailed && (eventType is "item-decision" or "floor-item-use-confirmed") &&
            fields != null && fields.TryGetValue("explanation",out var line) && line is string human)
        {
            try
            {
                _itemSummary ??= new StreamWriter(new FileStream(RunLogArchive.SummaryPath(_filePath),
                    FileMode.CreateNew,FileAccess.Write,FileShare.Read),new UTF8Encoding(true)) { AutoFlush=true };
                _itemSummary.WriteLine($"[{nowUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss zzz}] {human}");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _summaryFailed=true;
                Service.Log?.Warning($"DDH item summary unavailable: {e.Message}");
            }
        }
		lock (_incidentLock)
		{
			if (_incidentBuffer.Count >= IncidentSnapshotCapacity)
			{
				_incidentBuffer.Dequeue();
			}
			_incidentBuffer.Enqueue(value);
		}
	}

	private static Dictionary<string, object?>? ToDictionary(object? data)
	{
		if (data == null) return null;
		Dictionary<string, object?> result = new();
		foreach (System.Reflection.PropertyInfo prop in data.GetType().GetProperties())
		{
			if (prop.GetIndexParameters().Length == 0) result[prop.Name] = prop.GetValue(data);
		}
		return result.Count == 0 ? null : result;
	}

	public bool TryCaptureIncidentSnapshot(string incidentKind, int floor, string summary, object? metadata)
	{
		if (_disposed || string.IsNullOrWhiteSpace(incidentKind))
		{
			return false;
		}
		string key = floor.ToString() + "|" + incidentKind;
		string[] snapshot;
		DateTime timestampUtc;
		lock (_incidentLock)
		{
			if (_incidentSnapshotCount >= MaxIncidentSnapshotsPerSession || !_incidentKeys.Add(key))
			{
				return false;
			}
			_incidentSnapshotCount++;
			snapshot = _incidentBuffer.ToArray();
			timestampUtc = DateTime.UtcNow;
		}
		string fileName = timestampUtc.ToString("yyyyMMdd-HHmmssfff") + "-" + SanitizeFileSegment(incidentKind) + "-f" + floor + ".jsonl";
		string filePath = Path.Combine(_incidentDirectory, fileName);
		IncidentSnapshotHeader header = new IncidentSnapshotHeader(timestampUtc, _hostVersion, incidentKind, floor, summary, metadata);
		try
		{
			ThreadPool.QueueUserWorkItem(_ => WriteIncidentSnapshot(_incidentDirectory, filePath, header, snapshot));
			return true;
		}
		catch
		{
			return false;
		}
	}

	private static void WriteIncidentSnapshot(string incidentDirectory, string filePath, IncidentSnapshotHeader header, string[] snapshot)
	{
		try
		{
			Directory.CreateDirectory(incidentDirectory);
			using StreamWriter writer = new StreamWriter(filePath, append: false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
			{
				AutoFlush = true
			};
			writer.WriteLine(JsonSerializer.Serialize(new
			{
				timestampUtc = header.TimestampUtc,
				eventType = "incident-snapshot",
				hostVersion = header.HostVersion,
				incidentKind = header.IncidentKind,
				floor = header.Floor,
				summary = header.Summary,
				metadata = header.Metadata,
				data = new
				{
					hostVersion = header.HostVersion,
					incidentKind = header.IncidentKind,
					floor = header.Floor,
					summary = header.Summary,
					metadata = header.Metadata
				}
			}, new JsonSerializerOptions { WriteIndented = false }));
			foreach (string line in snapshot)
			{
				writer.WriteLine(line);
			}
			writer.Flush();
		}
		catch
		{
		}
		try
		{
			RetainIncidentSnapshots(incidentDirectory, MaxRetainedIncidentSnapshots);
		}
		catch
		{
		}
	}

    internal static bool IsIncidentName(string name) =>
        System.Text.RegularExpressions.Regex.IsMatch(name,@"^[0-9]{8}-[0-9]{6,9}-.+-f[0-9]+\.jsonl$");

	internal static void RetainIncidentSnapshots(string incidentDirectory, int maxFiles = MaxRetainedIncidentSnapshots)
	{
		if (string.IsNullOrWhiteSpace(incidentDirectory) || maxFiles < 1 || !Directory.Exists(incidentDirectory))
		{
			return;
		}
		string[] files = Directory.GetFiles(incidentDirectory, "*.jsonl", SearchOption.TopDirectoryOnly)
            .Where(file=>IsIncidentName(Path.GetFileName(file))).ToArray();
		if (files.Length <= maxFiles)
		{
			return;
		}
		FileInfo[] array = new FileInfo[files.Length];
		for (int i = 0; i < files.Length; i++)
		{
			array[i] = new FileInfo(files[i]);
		}
		Array.Sort(array, CompareNewestFirst);
		for (int j = maxFiles; j < array.Length; j++)
		{
			try
			{
				array[j].Delete();
			}
			catch
			{
			}
		}
	}

	private sealed record IncidentSnapshotHeader(DateTime TimestampUtc, string HostVersion, string IncidentKind, int Floor, string Summary, object? Metadata);

	public void Dispose()
	{
		if (_disposed)
		{
			return;
		}
		_disposed = true;
        try { _itemSummary?.Dispose(); } catch (IOException) { }
		try
		{
			_writer.Dispose();
		}
		catch
		{
		}
	}

	private static string SanitizeFileSegment(string value)
	{
		if (string.IsNullOrWhiteSpace(value))
		{
			return "run";
		}
		char[] invalidFileNameChars = Path.GetInvalidFileNameChars();
		char[] array = value.ToCharArray();
		for (int i = 0; i < array.Length; i++)
		{
			if (Array.IndexOf(invalidFileNameChars, array[i]) >= 0)
			{
				array[i] = '_';
			}
		}
		return new string(array);
	}
}
