#nullable enable
// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-24.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Runtime;
using Xunit;

namespace FsdInteractionChecks;

public sealed class FarmingDeathAndLogExportTests
{
	private static FarmingPlan Plan(uint dungeonId, bool holdOnFailure = false)
	{
		Assert.True(FarmingPlan.TryCreate(FarmingMode.DeepProgression, SaveUse.Create, 1, 1, infinite: false, hoard: false, gold: true, silver: true, bronze: false, out FarmingPlan? plan, out string error, dungeonId: dungeonId), error);
		return Assert.IsType<FarmingPlan>(plan) with { HoldOnFailure = holdOnFailure };
	}

	[Theory]
	[InlineData(1u)]
	[InlineData(2u)]
	[InlineData(3u)]
	[InlineData(4u)]
	public void Deep_progression_marks_failure_only_with_result_window_for_all_dungeons(uint dungeonId)
	{
		FarmingPlan plan = Plan(dungeonId);
		Assert.True(FarmingDeathPolicy.ShouldMarkFailure(plan, resultWindowOpen: true));
		Assert.False(FarmingDeathPolicy.ShouldMarkFailure(plan, resultWindowOpen: false));
		Assert.False(FarmingDeathPolicy.ShouldMarkFailure(null, resultWindowOpen: true));
		Assert.False(FarmingDeathPolicy.ShouldMarkFailure(plan with { Mode = FarmingMode.Aetherpool }, resultWindowOpen: true));
		Assert.False(FarmingDeathPolicy.ShouldMarkFailure(plan with { Mode = FarmingMode.HoardDiscovery }, resultWindowOpen: true));
		Assert.True(FarmingDeathPolicy.ShouldMarkFailure(plan with { Mode = FarmingMode.Hoard }, resultWindowOpen: true));
		FarmingAttemptResult failed = new(1, false, true, false, false);
		FarmingSessionDecision recovery = FarmingSessionPolicy.Decide(plan, in failed, consecutiveFailures: 0);
		Assert.False(recovery.CountCycle);
		Assert.Equal(1, recovery.NextFloor);
		Assert.True(recovery.DeleteOwnedSave);
		Assert.True(recovery.RecoverFailure);
		Assert.Equal(string.Empty, recovery.Error);
	}

	[Theory]
	[InlineData(1u)]
	[InlineData(2u)]
	[InlineData(3u)]
	[InlineData(4u)]
	public void Hold_on_failure_keeps_duty_and_owned_save_after_death(uint dungeonId)
	{
		FarmingPlan plan = Plan(dungeonId, holdOnFailure: true);
		Assert.True(FarmingDeathPolicy.ShouldMarkFailure(plan, resultWindowOpen: true));
		Assert.False(FarmingDeathPolicy.ShouldMarkFailure(plan, resultWindowOpen: false));
		FarmingAttemptResult failed = new(1, false, true, false, false);
		FarmingSessionDecision held = FarmingSessionPolicy.Decide(plan, in failed, consecutiveFailures: 2);
		Assert.False(held.CountCycle);
		Assert.False(held.DeleteOwnedSave);
		Assert.False(held.RecoverFailure);
		Assert.NotEmpty(held.Error);
	}

	[Fact]
	public void Failure_outcome_selects_result_exit_and_first_recovery_reopens_from_first_floor()
	{
		FarmingPlan plan = Plan(3u);
		Assert.True(FarmingDeathPolicy.ShouldMarkFailure(plan, resultWindowOpen: true));
		ExitFacts deadResultScreen = new(Transitioning: false, InDuty: true, AtEntrance: false, RestExitPresent: false, InCombat: true, Ui: ExitUiKind.Result);
		Assert.Equal(ExitAction.LeaveResult, ExitUiPolicy.Decide(in deadResultScreen, returnToEntrance: false));
		FarmingAttemptResult failed = new(1, false, true, false, false);
		FarmingSessionDecision decision = FarmingSessionPolicy.Decide(plan, in failed, consecutiveFailures: 0);
		Assert.True(decision.RecoverFailure);
		Assert.True(decision.DeleteOwnedSave);
		Assert.Equal(plan.StartFloor, decision.NextFloor);
	}

	[Fact]
	public void Export_destination_uses_snapshot_directory_not_desktop()
	{
		string logDirectory = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ddh-log-root");
		string expected = System.IO.Path.Combine(logDirectory, "Incidents");
		Assert.Equal(expected, DeepDungeonRunRecorder.GetIncidentDirectory(logDirectory));
		Assert.Equal(expected, DeepDungeonRunLogExporter.ResolveSnapshotDirectory(logDirectory));
		Assert.NotEqual(System.Environment.GetFolderPath(System.Environment.SpecialFolder.DesktopDirectory), DeepDungeonRunLogExporter.ResolveSnapshotDirectory(logDirectory));
	}

	[Theory]
	[InlineData(1u)]
	[InlineData(2u)]
	[InlineData(3u)]
	[InlineData(4u)]
	public void First_two_consecutive_failures_recover_and_third_trips_breaker(uint dungeonId)
	{
		Assert.Equal(3, FarmingSessionPolicy.MaxConsecutiveFailures);
		FarmingPlan plan = Plan(dungeonId);
		FarmingAttemptResult failed = new(1, false, true, false, false);
		for (int priorFailures = 0; priorFailures < 2; priorFailures++)
		{
			FarmingSessionDecision recovery = FarmingSessionPolicy.Decide(plan, in failed, consecutiveFailures: priorFailures);
			Assert.False(recovery.CountCycle);
			Assert.Equal(plan.StartFloor, recovery.NextFloor);
			Assert.True(recovery.DeleteOwnedSave);
			Assert.True(recovery.RecoverFailure);
			Assert.Equal(string.Empty, recovery.Error);
		}
		FarmingSessionDecision breaker = FarmingSessionPolicy.Decide(plan, in failed, consecutiveFailures: 2);
		Assert.False(breaker.CountCycle);
		Assert.Equal(failed.EntryFloor, breaker.NextFloor);
		Assert.False(breaker.DeleteOwnedSave);
		Assert.False(breaker.RecoverFailure);
		Assert.NotEmpty(breaker.Error);
		Assert.Contains("连续失败已达 3 次", breaker.Error);
		Assert.Contains("熔断", breaker.Error);
	}

	[Fact]
	public void Legacy_decide_overload_still_allows_recovery_without_changing_existing_callers()
	{
		FarmingPlan plan = Plan(3u);
		FarmingAttemptResult failed = new(1, false, true, false, false);
		FarmingSessionDecision legacy = FarmingSessionPolicy.Decide(plan, in failed);
		Assert.True(legacy.DeleteOwnedSave);
		Assert.True(legacy.RecoverFailure);
		Assert.Equal(string.Empty, legacy.Error);
	}

	[Fact]
	public void Consecutive_failures_reset_to_zero_after_any_successful_floor_segment()
	{
		FarmingAttemptResult failed = new(1, false, true, false, false);
		FarmingAttemptResult successfulSegment = new(11, true, false, false, false);
		int streak = 0;
		streak = FarmingSessionPolicy.AdvanceConsecutiveFailures(streak, in failed);
		Assert.Equal(1, streak);
		streak = FarmingSessionPolicy.AdvanceConsecutiveFailures(streak, in failed);
		Assert.Equal(2, streak);
		streak = FarmingSessionPolicy.AdvanceConsecutiveFailures(streak, in successfulSegment);
		Assert.Equal(0, streak);
		streak = FarmingSessionPolicy.AdvanceConsecutiveFailures(streak, in failed);
		Assert.Equal(1, streak);
		streak = FarmingSessionPolicy.AdvanceConsecutiveFailures(streak, in failed);
		Assert.Equal(2, streak);
		streak = FarmingSessionPolicy.AdvanceConsecutiveFailures(streak, in successfulSegment);
		Assert.Equal(0, streak);
		FarmingPlan plan = Plan(3u);
		FarmingSessionDecision afterResetFirstFailure = FarmingSessionPolicy.Decide(plan, in failed, consecutiveFailures: streak);
		Assert.True(afterResetFirstFailure.RecoverFailure);
		Assert.True(afterResetFirstFailure.DeleteOwnedSave);
		FarmingAttemptResult aborted = new(11, true, false, false, true);
		Assert.Equal(2, FarmingSessionPolicy.AdvanceConsecutiveFailures(2, in aborted));
	}

	[Fact]
	public void Farming_session_tracks_consecutive_failures_separately_and_resets_on_success()
	{
		FarmingPlan plan = Plan(3u);
		FarmingSession session = new FarmingSession(plan);
		FarmingAttemptResult failed = new(1, false, true, false, false);
		FarmingSessionDecision first = FarmingSessionPolicy.Decide(plan, in failed, session.ConsecutiveFailures);
		Assert.True(first.RecoverFailure);
		session.CompleteAttempt(in failed, in first, 0);
		Assert.Equal(1, session.ConsecutiveFailures);
		Assert.Equal(1, session.Failures);
		FarmingSessionDecision second = FarmingSessionPolicy.Decide(plan, in failed, session.ConsecutiveFailures);
		Assert.True(second.RecoverFailure);
		session.CompleteAttempt(in failed, in second, 0);
		Assert.Equal(2, session.ConsecutiveFailures);
		Assert.Equal(2, session.Failures);
		Assert.Equal(3, FarmingSessionPolicy.MaxConsecutiveFailures);
		FarmingAttemptResult successfulSegment = new(11, true, false, false, false);
		FarmingSessionDecision progress = FarmingSessionPolicy.Decide(plan, in successfulSegment, session.ConsecutiveFailures);
		session.CompleteAttempt(in successfulSegment, in progress, 0);
		Assert.Equal(0, session.ConsecutiveFailures);
		Assert.Equal(2, session.Failures);
		Assert.Equal(21, session.NextFloor);
		FarmingSessionDecision afterReset = FarmingSessionPolicy.Decide(plan, in failed, session.ConsecutiveFailures);
		Assert.True(afterReset.RecoverFailure);
		Assert.True(afterReset.DeleteOwnedSave);
		session.CompleteAttempt(in failed, in afterReset, 0);
		Assert.Equal(1, session.ConsecutiveFailures);
		Assert.Equal(3, session.Failures);
		Assert.Equal(1, session.NextFloor);
		FarmingSessionDecision secondAfterReset = FarmingSessionPolicy.Decide(plan, in failed, session.ConsecutiveFailures);
		Assert.True(secondAfterReset.RecoverFailure);
		session.CompleteAttempt(in failed, in secondAfterReset, 0);
		Assert.Equal(2, session.ConsecutiveFailures);
		Assert.Equal(4, session.Failures);
		FarmingSessionDecision thirdAfterReset = FarmingSessionPolicy.Decide(plan, in failed, session.ConsecutiveFailures);
		Assert.False(thirdAfterReset.RecoverFailure);
		Assert.False(thirdAfterReset.DeleteOwnedSave);
		Assert.NotEmpty(thirdAfterReset.Error);
		session.CompleteAttempt(in failed, in thirdAfterReset, 0);
		Assert.Equal(3, session.ConsecutiveFailures);
		Assert.Equal(4, session.Failures);
		Assert.Equal(1, session.NextFloor);
	}
}
