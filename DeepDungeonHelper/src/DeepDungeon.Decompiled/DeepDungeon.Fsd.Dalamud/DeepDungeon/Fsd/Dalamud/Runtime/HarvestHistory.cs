#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;

namespace DeepDungeon.Fsd.Dalamud.Runtime;

internal sealed record HarvestRecord(DateTime StartedUtc, string Version, uint Dungeon, string Mode,
	int First, int Last, int Loops, long Ticks, int Found, int Skipped, int Incidents, string Result)
{
	public ClimbRecord? Climb { get; init; }
	[JsonIgnore] public TimeSpan Duration => TimeSpan.FromTicks(Ticks);
	[JsonIgnore] public string Rate => SessionStatsTracker.Rate(Found, Duration);
	[JsonIgnore] public string Area => Dungeon switch
	{
		1 => L10n.Text("死者宫殿", "Palace of the Dead"), 2 => L10n.Text("天之御柱", "Heaven-on-High"), 3 => L10n.Text("正统优雷卡", "Eureka Orthos"), 4 => L10n.Text("朝圣交错路", "Pilgrim's Traverse"), _ => L10n.Text("深层迷宫", "Deep dungeon")
	};
	[JsonIgnore] public string Segment => (First == Last ? $"{First}" : $"{First}–{Last}") + L10n.Text(" 层", "");
	[JsonIgnore] public string ModeLabel => Display(Mode);
	[JsonIgnore] public string Outcome => Display(Result);

	internal static string Display(string value) => !L10n.English ? L10n.Chinese(value) : value switch
	{
		"组队快速登顶" => "Party Summit Rush", "登顶速刷" => "Summit Rush", "组队挖宝" => "Party Hoards", "组队登顶" => "Party Climb",
		"挖宝藏" => "Hoard hunt", "强化／陶片" => "Potsherds", "宝藏发现成就" => "Hoard achievement",
		"速刷练级" => "Leveling", "死灵术士" => "Necromancer",
		"已完成" => "Complete", "异常停止" => "Unexpected stop", "已停止" => "Stopped", "探索中" => "Running",
		_ => value
	};

	[JsonIgnore] public string Clock => $"{(int)Duration.TotalHours:00}:{Duration.Minutes:00}:{Duration.Seconds:00}";

	internal static int FinishedLoops(int completed, int resumed, string reason) =>
		Math.Max(0, completed - resumed + (reason == "fsd-final-loop-complete" ? 1 : 0));
}

internal sealed class HarvestHistory(string directory)
{
	private readonly string _file = Path.Combine(directory, "DDH-Exploration.json");
	internal List<HarvestRecord> Rows { get; private set; } = new();
	internal long TotalFound { get; private set; }
	internal TimeSpan HoardDuration { get; private set; }
	internal TimeSpan TotalDuration { get; private set; }

	private void SetRows(List<HarvestRecord> rows)
	{
		HoardDuration = TimeSpan.FromTicks(rows.Where(r => r.Found > 0).Sum(r => r.Ticks));
		TotalDuration = TimeSpan.FromTicks(rows.Sum(r => r.Ticks));
		TotalFound = rows.Sum(r => (long)r.Found);
		Rows = rows;
	}

	internal string? Error { get; private set; }

	private List<HarvestRecord> Read()
	{
		if (!File.Exists(_file)) return new();
		var rows = JsonSerializer.Deserialize<List<HarvestRecord>>(File.ReadAllBytes(_file));
		if (rows == null || rows.Any(x => x == null || x.Version == null || x.Mode == null || x.Result == null || x.Ticks < 0 || x.Found < 0 || x.Skipped < 0 ||
            (x.Climb is { } climb && (climb.Attempts == null || climb.Attempts.Any(a =>
                a == null || a.Segments == null || a.FatalSegments == null || a.Ticks < 0)))))
			throw new InvalidDataException(L10n.Text("记录文件格式错误", "Invalid history format"));
		return rows;
	}

	internal void Load()
	{
		try { SetRows(Read()); Error = null; }
		catch (Exception ex) { Error = L10n.Text("读取探索记录失败，已保留原文件。", "History read failed. Original retained. ") + ex.Message; }
	}

	internal bool Save(HarvestRecord? entry)
	{
		try
		{
			Directory.CreateDirectory(directory);
			// Multiple game clients may finish at the same time.
			using var mutex = new Mutex(false, @"Local\DDH.HarvestHistory");
			try { if (!mutex.WaitOne(250)) throw new IOException("其他客户端正在保存记录"); }
			catch (AbandonedMutexException) { }
			try
			{
				var rows = entry == null ? new List<HarvestRecord>() : Read();
				if (entry != null) rows.Insert(0, entry);
				File.WriteAllBytes(_file + ".tmp", JsonSerializer.SerializeToUtf8Bytes(rows));
				File.Move(_file + ".tmp", _file, true);
				SetRows(rows);
				Error = null;
				return true;
			}
			finally { mutex.ReleaseMutex(); }
		}
		catch (Exception ex) { Error = L10n.Text("保存探索记录失败。", "Could not save history. ") + ex.Message; return false; }
	}

	private static string Cell(string value)
	{
		if (value.Length > 0 && "=+-@\t\r\n".Contains(value[0])) value = "'" + value;
		return "\"" + value.Replace("\"", "\"\"") + "\"";
	}

	internal string? Export()
	{
		try
		{
			string prefix = L10n.Text("DDH-探索记录", "DDH-Runs");
			var path = Path.Combine(directory, $"{prefix}-{DateTime.Now:yyyyMMdd-HHmmss-fff}.csv");
			using var writer = new StreamWriter(path, false, new UTF8Encoding(true));
			writer.WriteLine(L10n.Text("开始时间,版本,地宫,模式,层段,完成循环,有效秒数,获得,跳过,每小时宝藏,异常,结果", "Started,Version,Dungeon,Mode,Floors,Loops,Active seconds,Found,Skipped,Rate,Errors,Result"));
			foreach (var r in Rows)
				writer.WriteLine(FormattableString.Invariant($"{r.StartedUtc.ToLocalTime():yyyy-MM-dd HH:mm:ss},{Cell(r.Version)},{r.Area},{Cell(r.ModeLabel)},{r.Segment},{r.Loops},{r.Duration.TotalSeconds:F3},{r.Found},{r.Skipped},{r.Rate},{r.Incidents},{Cell(r.Outcome)}"));
			return path;
		}
		catch (Exception ex) { Error = L10n.Text("导出失败。", "Export failed. ") + ex.Message; return null; }
	}
}
