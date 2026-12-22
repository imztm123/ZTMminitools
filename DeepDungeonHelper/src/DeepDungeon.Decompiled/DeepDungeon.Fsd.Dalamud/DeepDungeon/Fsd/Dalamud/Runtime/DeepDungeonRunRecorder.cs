using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.Json;

namespace DeepDungeon.Fsd.Dalamud.Runtime;

internal sealed class DeepDungeonRunRecorder : IDisposable
{
	internal const int MaxRetainedRunLogFiles = 10;

	private readonly string _filePath;

	private readonly StreamWriter _writer;

	private readonly JsonSerializerOptions _jsonOptions = new JsonSerializerOptions
	{
		WriteIndented = false
	};

	private bool _disposed;

	public string FilePath => _filePath;

	public DateTime StartedAtUtc { get; }

	public DeepDungeonRunRecorder(string sessionName)
	{
		string logDirectory = GetLogDirectory();
		Directory.CreateDirectory(logDirectory);
		StartedAtUtc = DateTime.UtcNow;
		string text = StartedAtUtc.ToString("yyyyMMdd-HHmmss");
		string text2 = SanitizeFileSegment(sessionName);
		_filePath = Path.Combine(logDirectory, text + "-" + text2 + ".jsonl");
		_writer = new StreamWriter(_filePath, append: false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false))
		{
			AutoFlush = true
		};
		RetainApplicableRunLogFiles(logDirectory, _filePath);
	}

	public static string GetLogDirectory()
	{
		return Path.Combine(Service.PluginInterface.GetPluginConfigDirectory(), "DeepDungeonRuns");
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
		if (!_disposed)
		{
			string value = JsonSerializer.Serialize(new
			{
				timestampUtc = DateTime.UtcNow,
				eventType = eventType,
				data = data
			}, _jsonOptions);
			_writer.WriteLine(value);
		}
	}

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
