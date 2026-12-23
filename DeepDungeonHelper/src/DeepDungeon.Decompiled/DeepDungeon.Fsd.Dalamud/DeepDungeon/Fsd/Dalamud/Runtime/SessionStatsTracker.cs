// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-23.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;
using System.Collections.Generic;
using System.Globalization;

namespace DeepDungeon.Fsd.Dalamud.Runtime;

internal sealed class SessionStatsTracker
{
	private const double EfficiencyMinimumSeconds = 120.0;

	private readonly HashSet<int> _clearedFloors = new HashSet<int>();

	private DateTime _lastObservedAtUtc;

	private bool _lastActive;

	private int _lastFloor;

	public TimeSpan EffectiveTime { get; private set; }

	public int FloorsCleared => _clearedFloors.Count;

	public int HoardsAcquired { get; private set; }

	public int HoardsSkipped { get; private set; }

	public int Incidents { get; private set; }

	public string EffectiveTimeText => FormatDuration(EffectiveTime);

	public string AverageFloorTimeText
	{
		get
		{
			if (!HasEfficiencySample())
			{
				return "--";
			}
			return FormatDuration(TimeSpan.FromSeconds(EffectiveTime.TotalSeconds / FloorsCleared));
		}
	}

	public string HoardsPerHourText
	{
		get
		{
			if (!HasEfficiencySample())
			{
				return "--";
			}
			double totalHours = EffectiveTime.TotalHours;
			if (totalHours <= 0.0)
			{
				return "--";
			}
			return (HoardsAcquired / totalHours).ToString("0.0", CultureInfo.InvariantCulture);
		}
	}

	public void Advance(TimeSpan elapsed, bool active)
	{
		if (active && elapsed > TimeSpan.Zero)
		{
			EffectiveTime += elapsed;
		}
	}

	public void Observe(DateTime nowUtc, bool active)
	{
		if (_lastObservedAtUtc != default(DateTime) && nowUtc > _lastObservedAtUtc && _lastActive)
		{
			Advance(nowUtc - _lastObservedAtUtc, active: true);
		}
		_lastObservedAtUtc = nowUtc;
		_lastActive = active;
	}

	public void ObserveFloor(int floor)
	{
		if (floor <= 0)
		{
			return;
		}
		if (_lastFloor == 0)
		{
			_lastFloor = floor;
			return;
		}
		if (floor > _lastFloor)
		{
			RecordFloorCleared(_lastFloor);
		}
		_lastFloor = floor;
	}

	public void RecordFloorCleared(int floor)
	{
		if (floor > 0)
		{
			_clearedFloors.Add(floor);
		}
	}

	public void RecordHoardAcquired()
	{
		HoardsAcquired++;
	}

	public void RecordHoardAbandoned()
	{
		HoardsSkipped++;
	}

	public void RecordIncident()
	{
		Incidents++;
	}

	public void Reset()
	{
		EffectiveTime = TimeSpan.Zero;
		_clearedFloors.Clear();
		HoardsAcquired = 0;
		HoardsSkipped = 0;
		Incidents = 0;
		_lastObservedAtUtc = default(DateTime);
		_lastActive = false;
	}

	public string FormatSummaryText()
	{
		return string.Format(
			CultureInfo.InvariantCulture,
			"[深宫引路人] 收获统计：有效时长 {0} | 通过层数 {1} | 已挖宝藏 {2} | 跳过宝藏 {3} | 异常记录 {4} | 均层耗时 {5} | 每小时宝藏 {6}",
			EffectiveTimeText,
			FloorsCleared,
			HoardsAcquired,
			HoardsSkipped,
			Incidents,
			AverageFloorTimeText,
			HoardsPerHourText);
	}

	private bool HasEfficiencySample()
	{
		return EffectiveTime.TotalSeconds >= EfficiencyMinimumSeconds && FloorsCleared > 0;
	}

	private static string FormatDuration(TimeSpan duration)
	{
		if (duration < TimeSpan.Zero)
		{
			duration = TimeSpan.Zero;
		}
		int totalHours = (int)Math.Floor(duration.TotalHours);
		if (totalHours >= 1)
		{
			return totalHours.ToString(CultureInfo.InvariantCulture) + "h " + duration.Minutes.ToString(CultureInfo.InvariantCulture) + "m";
		}
		return duration.Hours.ToString("00", CultureInfo.InvariantCulture) + ":" + duration.Minutes.ToString("00", CultureInfo.InvariantCulture) + ":" + duration.Seconds.ToString("00", CultureInfo.InvariantCulture);
	}
}
