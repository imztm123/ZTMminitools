using System;
using System.IO;
using System.IO.Compression;
using System.Linq;

namespace DeepDungeon.Fsd.Dalamud.Runtime;

internal static class DeepDungeonRunLogExporter
{
	private static readonly TimeSpan RecentWindow = TimeSpan.FromDays(3);

	public static string ExportRecentToDesktop(string hostIdentity)
	{
		string folderPath = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
		return ExportRecent(DeepDungeonRunRecorder.GetLogDirectory(), folderPath, hostIdentity, DateTime.UtcNow);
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
		if (!Directory.Exists(destinationDirectory))
		{
			throw new InvalidOperationException("Desktop directory does not exist.");
		}
		DateTime cutoffUtc = nowUtc.ToUniversalTime() - RecentWindow;
		string[] array = (from path3 in Directory.EnumerateFiles(logDirectory, "*.jsonl", SearchOption.TopDirectoryOnly)
			where File.GetLastWriteTimeUtc(path3) >= cutoffUtc
			select path3).OrderBy((string path3) => Path.GetFileName(path3), StringComparer.Ordinal).ToArray();
		if (array.Length == 0)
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
