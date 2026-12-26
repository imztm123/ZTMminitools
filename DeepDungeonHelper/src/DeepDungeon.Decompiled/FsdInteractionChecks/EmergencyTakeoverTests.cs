#nullable enable
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Runtime;
using Xunit;

namespace FsdInteractionChecks;

public sealed class EmergencyTakeoverTests
{
	[Theory]
	[InlineData(1u, 1, 1, 10)]
	[InlineData(1u, 54, 51, 60)]
	[InlineData(1u, 60, 51, 60)]
	[InlineData(1u, 195, 191, 200)]
	[InlineData(2u, 30, 21, 30)]
	[InlineData(2u, 99, 91, 100)]
	[InlineData(3u, 25, 21, 30)]
	[InlineData(3u, 30, 21, 30)]
	[InlineData(4u, 70, 61, 70)]
	[InlineData(4u, 100, 91, 100)]
	public void Emergency_takeover_creates_single_segment_deep_progression_plan_for_normal_and_boss_floors(
		uint dungeonId,
		int currentFloor,
		int expectedStart,
		int expectedStop)
	{
		Assert.True(
			EmergencyTakeoverPolicy.TryCreatePlan(
				dungeonId,
				currentFloor,
				isInDuty: true,
				isTransitioning: false,
				stateReadFailed: false,
				out FarmingPlan? plan,
				out string error),
			error);
		FarmingPlan created = Assert.IsType<FarmingPlan>(plan);
		Assert.Equal(FarmingMode.DeepProgression, created.Mode);
		Assert.Equal(dungeonId, created.DungeonId);
		Assert.Equal(expectedStart, created.StartFloor);
		Assert.Equal(expectedStop, created.StopAfterFloor);
		Assert.Equal(1, created.TargetCycles);
		Assert.False(created.Infinite);
		Assert.True(created.EmergencyTakeover);
		Assert.True(created.HoldOnFailure);
		Assert.False(created.BandedEnabled);
		Assert.True(created.OpenGold);
		Assert.True(created.OpenSilver);
		Assert.False(created.OpenBronze);
	}

	[Fact]
	public void Emergency_takeover_rejects_outside_duty_transitioning_and_invalid_dungeon_or_floor()
	{
		Assert.False(EmergencyTakeoverPolicy.TryCreatePlan(4u, 30, isInDuty: false, isTransitioning: false, stateReadFailed: false, out FarmingPlan? p1, out string e1));
		Assert.Null(p1);
		Assert.NotEmpty(e1);

		Assert.False(EmergencyTakeoverPolicy.TryCreatePlan(4u, 30, isInDuty: true, isTransitioning: true, stateReadFailed: false, out _, out _));
		Assert.False(EmergencyTakeoverPolicy.TryCreatePlan(4u, 30, isInDuty: true, isTransitioning: false, stateReadFailed: true, out _, out _));
		Assert.False(EmergencyTakeoverPolicy.TryCreatePlan(99u, 30, isInDuty: true, isTransitioning: false, stateReadFailed: false, out _, out _));
		Assert.False(EmergencyTakeoverPolicy.TryCreatePlan(4u, 101, isInDuty: true, isTransitioning: false, stateReadFailed: false, out _, out _));
		Assert.False(EmergencyTakeoverPolicy.TryCreatePlan(1u, 201, isInDuty: true, isTransitioning: false, stateReadFailed: false, out _, out _));
	}

	[Fact]
	public void Emergency_takeover_session_policy_never_deletes_saves_or_reenters_next_segment()
	{
		Assert.True(EmergencyTakeoverPolicy.TryCreatePlan(3u, 30, true, false, false, out FarmingPlan? plan, out _));
		FarmingPlan takeover = Assert.IsType<FarmingPlan>(plan);

		FarmingAttemptResult cleared = new FarmingAttemptResult(21, DutyCompleted: true, DutyFailed: false, HarvestCompleted: false, Aborted: false);
		FarmingSessionDecision clearDecision = FarmingSessionPolicy.Decide(takeover, in cleared, 0);
		Assert.False(clearDecision.DeleteOwnedSave);
		Assert.False(clearDecision.RecoverFailure);
		Assert.False(clearDecision.CountCycle);

		FarmingAttemptResult failed = new FarmingAttemptResult(21, DutyCompleted: false, DutyFailed: true, HarvestCompleted: false, Aborted: false);
		FarmingSessionDecision failDecision = FarmingSessionPolicy.Decide(takeover, in failed, 0);
		Assert.False(failDecision.DeleteOwnedSave);
		Assert.False(failDecision.RecoverFailure);
		Assert.False(failDecision.CountCycle);
	}

	[Fact]
	public void Emergency_takeover_boss_spin_allows_ranged_phys_and_falls_back_to_normal_avoidance_for_other_jobs()
	{
		// PotD/HoH ranged phys (MCH=31, BRD=23, DNC=38) keeps spin.
		Assert.True(EmergencyTakeoverPolicy.AllowsBossSpin(1u, 60, emergencyTakeover: true, classJobId: 31u, baseUsesSpin: true));
		Assert.True(EmergencyTakeoverPolicy.AllowsBossSpin(2u, 30, emergencyTakeover: true, classJobId: 23u, baseUsesSpin: true));
		Assert.True(EmergencyTakeoverPolicy.AllowsBossSpin(2u, 30, emergencyTakeover: true, classJobId: 38u, baseUsesSpin: true));

		// Non-ranged-phys (WHM=24, GNB=37) in PotD/HoH emergency takeover falls back to safe normal avoidance.
		Assert.False(EmergencyTakeoverPolicy.AllowsBossSpin(1u, 60, emergencyTakeover: true, classJobId: 24u, baseUsesSpin: true));
		Assert.False(EmergencyTakeoverPolicy.AllowsBossSpin(2u, 30, emergencyTakeover: true, classJobId: 37u, baseUsesSpin: true));

		// Normal DeepProgression (non-emergency) unchanged.
		Assert.True(EmergencyTakeoverPolicy.AllowsBossSpin(1u, 60, emergencyTakeover: false, classJobId: 24u, baseUsesSpin: true));
		Assert.False(EmergencyTakeoverPolicy.AllowsBossSpin(4u, 30, emergencyTakeover: true, classJobId: 31u, baseUsesSpin: false));
	}

	[Fact]
	public void Emergency_takeover_setting_defaults_off_and_never_breaks_pause_compatibility()
	{
		FsdSettings settings = new FsdSettings
		{
			Farming = new FarmingSettings
			{
				DungeonId = 3u,
				Mode = FarmingMode.DeepProgression,
				DeepProgressionEmergencyTakeoverEnabled = true
			}
		};
		Assert.False(new FarmingSettings().DeepProgressionEmergencyTakeoverEnabled);

		FarmingPlan pausedPlan = new FarmingPlan(FarmingMode.DeepProgression, SaveUse.Create, 1, 1, false, false, true, true, false) { DungeonId = 3u };
		ProgressionPauseValidationResult result = ProgressionPauseResumePolicy.Validate(pausedPlan, settings);
		Assert.True(result.IsCompatible, result.ErrorMessage);
	}
}
