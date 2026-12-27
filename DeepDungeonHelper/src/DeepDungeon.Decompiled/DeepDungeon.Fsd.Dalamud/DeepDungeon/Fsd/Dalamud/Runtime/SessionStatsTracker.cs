// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-23.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;
using System.Globalization;

namespace DeepDungeon.Fsd.Dalamud.Runtime;

internal sealed class SessionStatsTracker
{
	private const double EfficiencyMinimumSeconds = 120.0;

	private DateTime _lastObservedAtUtc;

	private bool _lastActive;

	public TimeSpan EffectiveTime { get; private set; }

	public int HoardsAcquired { get; private set; }

	public int HoardsSkipped { get; private set; }

	public int Incidents { get; private set; }

	public string EffectiveTimeText => FormatDuration(EffectiveTime);

	internal SessionStatsTracker CurrentRun { get; private set; }

	internal void BeginRun() => CurrentRun = new SessionStatsTracker();

	public string HoardsPerHourText => Rate(HoardsAcquired, EffectiveTime);

	internal static string Rate(long found, TimeSpan duration) =>
		duration.TotalSeconds < EfficiencyMinimumSeconds ? "--" :
			(found / duration.TotalHours).ToString("0.0", CultureInfo.InvariantCulture);

	public void Advance(TimeSpan elapsed, bool active)
	{
		if (active && elapsed > TimeSpan.Zero)
		{
			EffectiveTime += elapsed;
		}
	}

	public void Observe(DateTime nowUtc, bool active)
	{
		CurrentRun?.Observe(nowUtc, active);
		if (_lastObservedAtUtc != default(DateTime) && nowUtc > _lastObservedAtUtc && _lastActive)
		{
			Advance(nowUtc - _lastObservedAtUtc, active: true);
		}
		_lastObservedAtUtc = nowUtc;
		_lastActive = active;
	}

	public void RecordHoardAcquired()
	{
		CurrentRun?.RecordHoardAcquired();
		HoardsAcquired++;
	}

	public void RecordHoardAbandoned()
	{
		CurrentRun?.RecordHoardAbandoned();
		HoardsSkipped++;
	}

	public void RecordIncident()
	{
		CurrentRun?.RecordIncident();
		Incidents++;
	}

	public void Reset()
	{
		EffectiveTime = TimeSpan.Zero;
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
			L10n.Text("[深宫引路人] 收获统计：有效时长 {0} | 已挖宝藏 {1} | 跳过宝藏 {2} | 每小时宝藏 {3} | 异常记录 {4}", "[DDH] Active {0} / Found {1} / Skipped {2} / Rate {3} / Errors {4}"),
			EffectiveTimeText,
			HoardsAcquired,
			HoardsSkipped,
			HoardsPerHourText,
			Incidents);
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
