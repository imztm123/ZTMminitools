// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-23.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.Json;
using System.Threading;
using DeepDungeon.Fsd.Dalamud.Runtime;
using Xunit;

namespace FsdInteractionChecks;

public sealed class Batch10IncidentSnapshotTests
{
	[Fact]
	public void Ring_buffer_keeps_latest_entries_and_snapshot_has_header_and_context()
	{
		string root = CreateTempDirectory();
		try
		{
			using (DeepDungeonRunRecorder recorder = new DeepDungeonRunRecorder("ring-test", "1.2.3", root))
			{
				for (int i = 0; i < DeepDungeonRunRecorder.IncidentSnapshotCapacity + 20; i++)
				{
					recorder.Record("test-event", new { index = i });
				}
				Assert.True(recorder.TryCaptureIncidentSnapshot("unit-kind", 23, "summary-text", new { detail = "meta" }));
				string[] files = WaitForIncidentFiles(root, 1);
				string[] lines = WaitForLines(files[0], DeepDungeonRunRecorder.IncidentSnapshotCapacity + 1);
				Assert.Equal(DeepDungeonRunRecorder.IncidentSnapshotCapacity + 1, lines.Length);
				using JsonDocument document = JsonDocument.Parse(lines[0]);
				JsonElement header = document.RootElement;
				Assert.Equal("incident-snapshot", header.GetProperty("eventType").GetString());
				Assert.Equal("1.2.3", header.GetProperty("hostVersion").GetString());
				Assert.Equal("unit-kind", header.GetProperty("incidentKind").GetString());
				Assert.Equal(23, header.GetProperty("floor").GetInt32());
				Assert.Equal("summary-text", header.GetProperty("summary").GetString());
				Assert.Equal("meta", header.GetProperty("metadata").GetProperty("detail").GetString());
				Assert.True(header.TryGetProperty("timestampUtc", out _));
				Assert.DoesNotContain(lines, line => line.Contains("\"index\":0", StringComparison.Ordinal));
				Assert.Contains(lines, line => line.Contains("\"index\":19", StringComparison.Ordinal));
				Assert.Contains(lines, line => line.Contains("\"index\":20", StringComparison.Ordinal));
				Assert.Contains(lines, line => line.Contains("\"index\":299", StringComparison.Ordinal));
			}
		}
		finally
		{
			TryDeleteDirectory(root);
		}
	}

	[Fact]
	public void Same_floor_and_kind_only_records_once_and_session_is_capped_at_five()
	{
		string root = CreateTempDirectory();
		try
		{
			using (DeepDungeonRunRecorder recorder = new DeepDungeonRunRecorder("limit-test", "1.2.3", root))
			{
				Assert.True(recorder.TryCaptureIncidentSnapshot("same-kind", 1, "first", null));
				Assert.False(recorder.TryCaptureIncidentSnapshot("same-kind", 1, "duplicate", null));
				for (int floor = 2; floor <= 5; floor++)
				{
					Assert.True(recorder.TryCaptureIncidentSnapshot("same-kind", floor, "accepted", null));
				}
				Assert.False(recorder.TryCaptureIncidentSnapshot("another-kind", 6, "over-cap", null));
				string[] files = WaitForIncidentFiles(root, 5);
				Assert.Equal(5, files.Length);
			}
		}
		finally
		{
			TryDeleteDirectory(root);
		}
	}

	[Fact]
	public void Incident_retention_keeps_only_latest_twenty_files()
	{
		string root = CreateTempDirectory();
		try
		{
			DateTime now = DateTime.UtcNow;
			for (int i = 0; i < 25; i++)
			{
				string path = Path.Combine(root, $"snapshot-{i:00}.jsonl");
				File.WriteAllText(path, "{}");
				File.SetLastWriteTimeUtc(path, now.AddMinutes(-i));
			}
			DeepDungeonRunRecorder.RetainIncidentSnapshots(root, DeepDungeonRunRecorder.MaxRetainedIncidentSnapshots);
			string[] remaining = Directory.GetFiles(root, "*.jsonl");
			Assert.Equal(20, remaining.Length);
			Assert.True(File.Exists(Path.Combine(root, "snapshot-00.jsonl")));
			Assert.True(File.Exists(Path.Combine(root, "snapshot-19.jsonl")));
			Assert.False(File.Exists(Path.Combine(root, "snapshot-20.jsonl")));
			Assert.False(File.Exists(Path.Combine(root, "snapshot-24.jsonl")));
		}
		finally
		{
			TryDeleteDirectory(root);
		}
	}

	[Fact]
	public void Exporter_packages_recent_incidents_under_incidents_subdirectory()
	{
		string root = CreateTempDirectory();
		try
		{
			string logDirectory = Path.Combine(root, "logs");
			string destinationDirectory = Path.Combine(root, "desktop");
			string incidentDirectory = Path.Combine(logDirectory, "Incidents");
			Directory.CreateDirectory(logDirectory);
			Directory.CreateDirectory(destinationDirectory);
			Directory.CreateDirectory(incidentDirectory);
			DateTime now = DateTime.UtcNow;
			string runLog = Path.Combine(logDirectory, "run-recent.jsonl");
			File.WriteAllText(runLog, "{}");
			File.SetLastWriteTimeUtc(runLog, now);
			string recentIncident = Path.Combine(incidentDirectory, "recent-incident.jsonl");
			File.WriteAllText(recentIncident, "{}");
			File.SetLastWriteTimeUtc(recentIncident, now);
			string oldIncident = Path.Combine(incidentDirectory, "old-incident.jsonl");
			File.WriteAllText(oldIncident, "{}");
			File.SetLastWriteTimeUtc(oldIncident, now.AddDays(-4));

			string zipPath = DeepDungeonRunLogExporter.ExportRecent(logDirectory, destinationDirectory, "Test.Host", now);
			using ZipArchive archive = ZipFile.OpenRead(zipPath);
			string[] entries = archive.Entries.Select(entry => entry.FullName).ToArray();
			Assert.Contains("run-recent.jsonl", entries);
			Assert.Contains("Incidents/recent-incident.jsonl", entries);
			Assert.DoesNotContain("Incidents/old-incident.jsonl", entries);
		}
		finally
		{
			TryDeleteDirectory(root);
		}
	}

	private static string CreateTempDirectory()
	{
		string path = Path.Combine(Path.GetTempPath(), "ddh-incident-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(path);
		return path;
	}

	private static string[] WaitForIncidentFiles(string root, int minCount)
	{
		string incidentDirectory = Path.Combine(root, "Incidents");
		SpinWait.SpinUntil(() => Directory.Exists(incidentDirectory) && Directory.GetFiles(incidentDirectory, "*.jsonl").Length >= minCount, 5000);
		return Directory.Exists(incidentDirectory)
			? Directory.GetFiles(incidentDirectory, "*.jsonl").OrderBy(path => path, StringComparer.Ordinal).ToArray()
			: Array.Empty<string>();
	}

	private static string[] WaitForLines(string path, int minCount)
	{
		SpinWait.SpinUntil(() =>
		{
			try
			{
				return File.Exists(path) && File.ReadAllLines(path).Length >= minCount;
			}
			catch
			{
				return false;
			}
		}, 5000);
		return File.ReadAllLines(path);
	}

	private static void TryDeleteDirectory(string path)
	{
		try
		{
			if (Directory.Exists(path))
			{
				Directory.Delete(path, recursive: true);
			}
		}
		catch
		{
		}
	}
}
