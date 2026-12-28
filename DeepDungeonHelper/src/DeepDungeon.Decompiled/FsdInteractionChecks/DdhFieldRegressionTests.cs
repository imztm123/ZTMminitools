using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using DeepDungeon.Fsd.Runtime;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
using Xunit;

namespace FsdInteractionChecks;

public sealed class DdhFieldRegressionTests
{
	[Theory]
	[InlineData(1u, 51, 200)]
	[InlineData(2u, 21, 100)]
	[InlineData(3u, 21, 100)]
	[InlineData(4u, 71, 100)]
	public void RushStartsHighAndCountsOnlySummit(uint dungeon, int start, int end)
	{
		var cfg = new FsdSettings { Farming = new() { Mode = FarmingMode.DeepProgression, DungeonId = dungeon, SummitRush = true } };
		var prefs = cfg.Farming.GetPreferences(cfg);
		Assert.Equal(start, FarmingPlan.SummitEntry(dungeon));
		Assert.True(FarmingPlan.TryCreateForRun(FarmingMode.DeepProgression, SaveUse.Create, start, 2, false,
			false, prefs.OpenGold, prefs.OpenSilver, prefs.OpenBronze, out var plan, out var error, dungeon, true), error);
		Assert.False(FarmingPlan.TryCreateForRun(FarmingMode.DeepProgression, SaveUse.Create, 1, 2, false,
			false, true, true, false, out _, out _, dungeon, true));
		Assert.False(FarmingPlan.TryCreateForRun(FarmingMode.Hoard, SaveUse.Create, start, 2, false,
			false, true, true, false, out _, out _, dungeon, true));
		var failure = FarmingSessionPolicy.Decide(plan, new FarmingAttemptResult(start + 10, false, true, false, false));
		Assert.Equal(start, failure.NextFloor);
		Assert.True(failure.RecoverFailure);
		Assert.Equal("登顶速刷", plan.DisplayName);
		Assert.True(ProgressionPauseResumePolicy.Validate(plan, cfg).IsCompatible);
		cfg.Farming.SummitRush = false;
		Assert.False(ProgressionPauseResumePolicy.Validate(plan, cfg).IsCompatible);
		Assert.False(FarmingPlan.TryCreate(FarmingMode.DeepProgression, SaveUse.Create, start, 2, false,
			false, true, true, false, out _, out _, dungeon));
		var session = new FarmingSession(plan);
		for (int next = start; next < end; next += 10)
		{
			Assert.Equal(next, session.NextFloor);
			var result = new FarmingAttemptResult(next, true, false, false, false);
			var decision = FarmingSessionPolicy.Decide(plan, result);
			Assert.Equal(next == end - 9, decision.CountCycle);
			Assert.Equal(decision.CountCycle, decision.DeleteOwnedSave);
			session.CompleteAttempt(result, decision, 0);
		}
		Assert.Equal(start, session.NextFloor);
	}

	[Theory]
	[InlineData(1u)]
	[InlineData(2u)]
	[InlineData(3u)]
	[InlineData(4u)]
	public void HarvestReusesPreparedSave(uint dungeon)
	{
		Assert.True(FarmingPlan.TryCreate(FarmingMode.Aetherpool, SaveUse.Prepared, 0, 1, false, false, false,
			false, true, out var plan, out var error, dungeon), error);
		Assert.True(plan.ReusesSave);
		Assert.False(FarmingPlan.TryCreate(FarmingMode.Aetherpool, SaveUse.Create, 1, 1, false, false, false,
			false, true, out _, out _, dungeon));
	}

	[Fact]
	public void PalaceSilverIsOptionalAndSeparate()
	{
		var cfg = new FsdSettings { Farming = new() { Mode = FarmingMode.DeepProgression, DungeonId = 1 } };
		var f = cfg.Farming;
		f.Preferences["DeepProgression:Create"] = new() { OpenSilver = true, Cycles = 3 };
		var prefs = f.GetPreferences(cfg);
		Assert.Equal(3, prefs.Cycles);
		Assert.True(prefs.OpenGold);
		Assert.False(prefs.OpenSilver);
		Assert.False(prefs.OpenBronze);
		Assert.True(FarmingPlan.TryCreate(f.Mode, SaveUse.Create, 1, 1, false, false, true, false, false, out var plan, out _, 1));
		plan = plan with { PalaceSilverConfigured = true };
		Assert.True(ProgressionPauseResumePolicy.Validate(plan, cfg).IsCompatible);
		prefs.OpenSilver = true;
		Assert.False(ProgressionPauseResumePolicy.Validate(plan, cfg).IsCompatible);
		f.TeamEnabled = true;
		Assert.True(f.GetPreferences(cfg).OpenSilver);
		f.TeamEnabled = false;
		f.DungeonId = 2;
		Assert.True(f.GetPreferences(cfg).OpenSilver);
		f.DungeonId = 1;
		Assert.True(f.GetPreferences(cfg).OpenSilver);
	}

	[Fact]
	public unsafe void OpenPassageBlocksSafetySightAndSerenityAcrossModes()
	{
		InstanceContentDeepDungeon dd = default;
		dd.Floor = 4;
		foreach (var mode in Enum.GetValues<FarmingMode>())
		for (byte dungeon = 1; dungeon <= 4; ++dungeon)
		{
			dd.DeepDungeonId = dungeon;
			dd.PassageProgress = 11;
			Assert.False(FloorItemExecutor.CanUsePomanderOnFloor(0, &dd, mode));
			Assert.False(FloorItemExecutor.CanUsePomanderOnFloor(1, &dd, mode));
			Assert.False(FloorItemExecutor.CanUsePomanderOnFloor(10, &dd, mode));
		}
		dd.PassageProgress = 10;
		Assert.True(FloorItemExecutor.CanUsePomanderOnFloor(1, &dd, FarmingMode.Hoard));
		Assert.False(FloorItemExecutor.PassageBlocks(10, false));
		Assert.False(FloorItemExecutor.PassageBlocks(13, true));
	}

	[Fact]
	public void TemporaryLocksExcludeFloorEffects()
	{
		foreach (uint id in new uint[] { 5, 4210, 6, 620, 5188, 7, 1347, 4470, 439, 1546, 3502, 4586 })
		{
			Assert.True(CombatPositionRecoveryController.IsTemporaryActionLock(id, 10));
			Assert.False(CombatPositionRecoveryController.IsTemporaryActionLock(id, 0));
			Assert.False(CombatPositionRecoveryController.IsTemporaryActionLock(id, 1800));
		}
		foreach (uint id in new uint[] { 1060, 1092, 48 })
			Assert.False(CombatPositionRecoveryController.IsTemporaryActionLock(id, 10));
	}

	[Fact]
	public void LobbyWaitsOnlyForIncompleteData()
	{
		Assert.True(TeamLobby.WaitForRoster(TeamRoster.LoadingJob, TimeSpan.FromSeconds(35)));
		Assert.False(TeamLobby.WaitForRoster(TeamRoster.LoadingJob, TimeSpan.FromSeconds(90)));
		Assert.True(TeamLobby.WaitForRoster(TeamRoster.WrongJob, TimeSpan.FromSeconds(1)));
		Assert.False(TeamLobby.WaitForRoster(TeamRoster.WrongJob, TimeSpan.FromSeconds(3)));
		Assert.False(TeamLobby.WaitForRoster("队伍已变化", TimeSpan.Zero));
		Assert.False(TeamPolicy.AllowsJob(FarmingMode.DeepProgression, 19));
	}

	[Fact]
	public void GripBaselineAndReceiptIgnoreTransientCounts()
	{
		var samples = new GripCountSample();
		Assert.False(samples.Stable(0, 0));
		Assert.False(samples.Stable(7, 100));
		Assert.True(samples.Stable(7, 600));
		var batch = new GripBatch(new(60, 61), 50, 7);
		Assert.True(batch.BeginConfirmation(50, 7));
		samples.Reset();
		Assert.False(samples.Stable(0, 790));
		Assert.False(samples.Stable(8, 850));
		Assert.True(samples.Stable(8, 1350));
		Assert.Equal(GripReceipt.Received, batch.ObserveCount(8));
		Assert.Equal(1, batch.Received);
		Assert.Equal(0, batch.Remaining(50));
	}
}
