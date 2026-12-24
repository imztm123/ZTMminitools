#nullable enable
// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-23.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;

namespace DeepDungeon.Fsd.Dalamud.Runtime;

internal sealed class DeepDungeonRunRecorder : IDisposable
{
	internal const int MaxRetainedRunLogFiles = 10;

	internal const int IncidentSnapshotCapacity = 280;

	internal const int MaxRetainedIncidentSnapshots = 20;

	internal const int MaxIncidentSnapshotsPerSession = 5;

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
		_writer = new StreamWriter(_filePath, append: false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
		{
			AutoFlush = true
		};
		RetainApplicableRunLogFiles(text, _filePath);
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
		string[] files = Directory.GetFiles(logDirectory, searchPattern);
		if (files.Length <= 10)
		{
			return;
		}
		string fullPath = Path.GetFullPath(activeFilePath);
		FileInfo[] array = new FileInfo[files.Length];
		for (int i = 0; i < files.Length; i++)
		{
			array[i] = new FileInfo(files[i]);
		}
		Array.Sort(array, CompareNewestFirst);
		HashSet<string> hashSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { fullPath };
		for (int j = 0; j < array.Length; j++)
		{
			if (hashSet.Count >= 10)
			{
				break;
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
		string value = JsonSerializer.Serialize(new
		{
			timestampUtc = DateTime.UtcNow,
			eventType = eventType,
			data = data
		}, _jsonOptions);
		_writer.WriteLine(value);
		lock (_incidentLock)
		{
			if (_incidentBuffer.Count >= IncidentSnapshotCapacity)
			{
				_incidentBuffer.Dequeue();
			}
			_incidentBuffer.Enqueue(value);
		}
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
		string fileName = timestampUtc.ToString("yyyyMMdd-HHmmss") + "-" + SanitizeFileSegment(incidentKind) + "-f" + floor + ".jsonl";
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

	internal static void RetainIncidentSnapshots(string incidentDirectory, int maxFiles = MaxRetainedIncidentSnapshots)
	{
		if (string.IsNullOrWhiteSpace(incidentDirectory) || maxFiles < 1 || !Directory.Exists(incidentDirectory))
		{
			return;
		}
		string[] files = Directory.GetFiles(incidentDirectory, "*.jsonl", SearchOption.TopDirectoryOnly);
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
