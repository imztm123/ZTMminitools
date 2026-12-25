#nullable enable
// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-23.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;
using System.IO;
using System.IO.Compression;
using System.Linq;

namespace DeepDungeon.Fsd.Dalamud.Runtime;

internal static class DeepDungeonRunLogExporter
{
	private static readonly TimeSpan RecentWindow = TimeSpan.FromHours(24);

	public static string ExportRecentToSnapshotDirectory(string hostIdentity)
	{
		string logDirectory = DeepDungeonRunRecorder.GetLogDirectory();
		return ExportRecent(logDirectory, ResolveSnapshotDirectory(logDirectory), hostIdentity, DateTime.UtcNow);
	}

	internal static string ResolveSnapshotDirectory(string logDirectory)
	{
		return DeepDungeonRunRecorder.GetIncidentDirectory(logDirectory);
	}

	internal static string ExportRecent(string logDirectory, string destinationDirectory, string hostIdentity, DateTime nowUtc)
	{
		ArgumentException.ThrowIfNullOrWhiteSpace(logDirectory, "logDirectory");
		ArgumentException.ThrowIfNullOrWhiteSpace(destinationDirectory, "destinationDirectory");
		ArgumentException.ThrowIfNullOrWhiteSpace(hostIdentity, "hostIdentity");
		if (!Directory.Exists(logDirectory))
		{
			throw new InvalidOperationException("Deep Dungeon run-log directory does not exist.");
		}
		Directory.CreateDirectory(destinationDirectory);
		DateTime cutoffUtc = nowUtc.ToUniversalTime() - RecentWindow;
		string[] array = Directory.EnumerateFiles(logDirectory, "*.jsonl", SearchOption.TopDirectoryOnly)
			.Where(path3 => File.GetLastWriteTimeUtc(path3) >= cutoffUtc)
			.OrderByDescending(File.GetLastWriteTimeUtc)
			.ThenByDescending(path3 => Path.GetFileName(path3), StringComparer.Ordinal)
			.Take(2)
			.ToArray();
		string incidentDirectory = Path.Combine(logDirectory, "Incidents");
		string[] incidentFiles = (Directory.Exists(incidentDirectory)
			? Directory.EnumerateFiles(incidentDirectory, "*.jsonl", SearchOption.TopDirectoryOnly)
				.Where(path3 => File.GetLastWriteTimeUtc(path3) >= cutoffUtc)
				.OrderByDescending(File.GetLastWriteTimeUtc)
				.Take(5)
				.ToArray()
			: Array.Empty<string>());
		if (array.Length == 0 && incidentFiles.Length == 0)
		{
			throw new InvalidOperationException("No Deep Dungeon run logs from the last three days were found.");
		}
		string value = hostIdentity.Split('.', 2)[0];
		string path = $"{SanitizeFileSegment(value)}-运行日志-{DateTime.Now:yyyyMMdd-HHmmssfff}.zip";
		string text = Path.Combine(destinationDirectory, path);
		try
		{
			using FileStream stream = new FileStream(text, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
			using ZipArchive zipArchive = new ZipArchive(stream, ZipArchiveMode.Create);
			string[] array2 = array;
			foreach (string path2 in array2)
			{
				using Stream destination = zipArchive.CreateEntry(Path.GetFileName(path2), CompressionLevel.Optimal).Open();
				using FileStream fileStream = new FileStream(path2, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
				fileStream.CopyTo(destination);
			}
			string[] array3 = incidentFiles;
			foreach (string path4 in array3)
			{
				using Stream destination2 = zipArchive.CreateEntry("Incidents/" + Path.GetFileName(path4), CompressionLevel.Optimal).Open();
				using FileStream fileStream2 = new FileStream(path4, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
				fileStream2.CopyTo(destination2);
			}
			DeepDungeonRunRecorder.RetainIncidentExportPackages(destinationDirectory, 3);
			return text;
		}
		catch
		{
			if (File.Exists(text))
			{
				File.Delete(text);
			}
			throw;
		}
	}

	private static string SanitizeFileSegment(string value)
	{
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
