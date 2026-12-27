using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Runtime;
using Xunit;

namespace FsdInteractionChecks;

public class HarvestAndStockTests
{
	[Fact]
	public void ResettingVisibleStatisticsDoesNotEraseHistory()
	{
		var stats = new SessionStatsTracker();
		var start = DateTime.UtcNow;
		stats.RecordHoardAcquired();
		stats.BeginRun();
		stats.Observe(start, true);
		stats.RecordHoardAcquired();
		stats.RecordHoardAbandoned();
		stats.Observe(start.AddMinutes(1), true);
		stats.Reset();
		stats.RecordIncident();
		stats.Observe(start.AddMinutes(2), false);
		stats.Observe(start.AddMinutes(3), false);
		var run = stats.CurrentRun;
		Assert.Equal(TimeSpan.FromMinutes(2), run.EffectiveTime);
		Assert.Equal(1, run.HoardsAcquired);
		Assert.Equal(1, run.HoardsSkipped);
		Assert.Equal(1, run.Incidents);
		Assert.Equal("30.0", run.HoardsPerHourText);
		Assert.Equal(0, stats.HoardsAcquired);
		stats.BeginRun();
		Assert.Equal(0, stats.CurrentRun.HoardsAcquired);
		Assert.Equal("--", stats.CurrentRun.HoardsPerHourText);
	}

	[Theory]
	[InlineData(5, 0, "fsd-final-loop-complete", 6)]
	[InlineData(5, 3, "fsd-final-loop-complete", 3)]
	[InlineData(1, 0, "terminal-reward-confirmed", 1)]
	[InlineData(4, 1, "requested", 3)]
	public void CountsOnlyThisRun(int count, int resumed, string reason, int expected) =>
		Assert.Equal(expected, HarvestRecord.FinishedLoops(count, resumed, reason));

	[Fact]
	public void PotionPresetsKeepGeneralChoiceAndCustomOnlyRestoresThresholds()
	{
		var s = new FsdSettings { RecoveryPotionHpThresholdPercent = 37, GenericRecoveryPotionHpThresholdPercent = 86 };
		var item = s.GenericRecoveryPotionItemId;
		Assert.False(s.HasPotionPreset);
		s.SavePotionPreset();
		s.ApplyPotionPreset(true);
		Assert.True(s.AutoUseRecoveryPotion);
		Assert.Equal((45, 75), (s.RecoveryPotionHpThresholdPercent, s.GenericRecoveryPotionHpThresholdPercent));
		s.ApplyPotionPreset(false);
		Assert.Equal((75, 50), (s.RecoveryPotionHpThresholdPercent, s.GenericRecoveryPotionHpThresholdPercent));
		Assert.False(s.AutoUseGenericRecoveryPotion);
		Assert.Equal(item, s.GenericRecoveryPotionItemId);
		s.AutoUseRecoveryPotion = false;
		s.ApplyCustomPotionPreset();
		Assert.False(s.AutoUseRecoveryPotion);
		Assert.Equal((37, 86), (s.RecoveryPotionHpThresholdPercent, s.GenericRecoveryPotionHpThresholdPercent));
	}

	[Fact]
	public void LocalHistoryRoundTripsExportsAndClears()
	{
		string dir = Directory.CreateTempSubdirectory("ddh-history").FullName;
		try
		{
			var first = new HarvestRecord(DateTime.UtcNow, "1.0.2.9", 4, "挖宝藏", 21, 30, 6,
				TimeSpan.FromMinutes(30).Ticks, 9, 2, 0, "已完成");
			var a = new HarvestHistory(dir);
			var b = new HarvestHistory(dir);
			Assert.True(a.Save(first));
			Assert.True(b.Save(first with { Found = 2, Ticks = TimeSpan.FromMinutes(90).Ticks }));
			a.Load();
			Assert.Equal(first, a.Rows[1]);
			Assert.Equal("18.0", first.Rate);
			Assert.Equal("5.5", SessionStatsTracker.Rate(a.TotalFound, a.TotalDuration));
			Assert.True(b.Save(first with { Mode = "死灵术士", Found = 0, Ticks = TimeSpan.FromHours(3).Ticks }));
			Assert.True(b.Save(first with { Found = 0 }));
			a.Load();
			Assert.Equal(TimeSpan.FromMinutes(330), a.TotalDuration);
			Assert.Equal(TimeSpan.FromHours(2), a.HoardDuration);
			Assert.Equal("5.5", SessionStatsTracker.Rate(a.TotalFound, a.HoardDuration));
			string csv = a.Export();
			Assert.Equal(5, File.ReadAllLines(csv).Length);
			Assert.Contains("朝圣交错路", File.ReadAllText(csv));
			Assert.True(a.Save(null));
			b.Load();
			Assert.Empty(b.Rows);
			Assert.Equal(TimeSpan.Zero, b.HoardDuration);
			Assert.Equal(TimeSpan.Zero, b.TotalDuration);
			Assert.Equal(0, b.TotalFound);
			Assert.True(File.Exists(csv));
			var file = Directory.GetFiles(dir, "*.json").Single();
			File.WriteAllText(file, "[");
			Assert.False(a.Save(first));
			Assert.Equal("[", File.ReadAllText(file));
		}
		finally { Directory.Delete(dir, true); }
	}

	[Fact]
	public void PotionWarningsFollowEnabledTypeAndRearmAfterRestock()
	{
		var s = new FsdSettings { WarnDedicatedPotion = true, WarnGenericPotion = true, StopWhenPotionsEmpty = true };
		var watch = new PotionWatch();
		for (int i = 0; i < 5; i++) Assert.Equal((false, false, false), watch.Read(s, 20309, 0, 0));
		s.AutoUseRecoveryPotion = true;
		Assert.Equal((false, false, false), watch.Read(s, 20309, 10, 1));
		Assert.Equal((true, false, false), watch.Read(s, 20309, 9, 1));
		Assert.Equal((false, false, false), watch.Read(s, 20309, 7, 1));
		s.AutoUseGenericRecoveryPotion = true;
		Assert.True(watch.Read(s, 20309, 10, 24).Generic);
		Assert.Equal((true, false, false), watch.Read(s, 20309, 8, 20));
		Assert.False(watch.Read(s, 20309, 0, 0).Stop);
		Assert.False(watch.Read(s, 20309, 0, 0).Stop);
		watch.Unavailable();
		Assert.False(watch.Read(s, 20309, 0, 0).Stop);
		Assert.False(watch.Read(s, 20309, 0, 0).Stop);
		Assert.True(watch.Read(s, 20309, 0, 0).Stop);
	}
}
