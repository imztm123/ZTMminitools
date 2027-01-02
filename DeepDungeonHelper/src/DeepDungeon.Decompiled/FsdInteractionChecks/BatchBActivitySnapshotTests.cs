// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-23.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
#nullable enable
using System;
using System.Numerics;
using System.Reflection;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Dalamud.Coord;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using DeepDungeon.Fsd.Runtime;
using Xunit;

namespace FsdInteractionChecks;

public sealed class BatchBActivitySnapshotTests
{
	private static FsdActivityInputs Inputs(
		long generation = 1L,
		bool active = true,
		bool paused = false,
		bool error = false,
		string? errorReason = null,
		bool leaving = false,
		bool deleting = false,
		bool transitioning = false,
		bool observing = false,
		bool dead = false,
		bool completed = false,
		bool outsideApproaching = false,
		bool outsideReading = false,
		bool outsideCreating = false,
		bool outsideEntering = false,
		bool outsideDeleting = false,
		bool outsideLeaving = false,
		FloorActivityProjection? floor = null)
	{
		return new FsdActivityInputs(
			generation,
			active,
			active,
			paused,
			error,
			errorReason,
			leaving,
			deleting,
			transitioning,
			observing,
			dead,
			"朝圣交错路",
			23,
			active,
			completed,
			outsideApproaching,
			outsideReading,
			outsideCreating,
			outsideEntering,
			outsideDeleting,
			outsideLeaving,
			floor);
	}

	private static FloorActivityProjection Floor(
		FloorPhase phase = FloorPhase.FloorActive,
		bool inCombat = false,
		bool bossFloor = false,
		bool passageOpen = false,
		bool hasObjective = false,
		FloorObjectiveKind current = FloorObjectiveKind.None,
		FloorObjectiveKind selected = FloorObjectiveKind.None,
		ObjectiveSiteKind? plannedKind = null,
		bool plannedHoard = false,
		string? blocked = null,
		bool waiting = false,
		OpenChestActivityProjection? chest = null,
		bool bossEncounter = false,
		bool replanning = false,
		double? idle = null)
	{
		return new FloorActivityProjection(
			true,
			phase,
			inCombat,
			bossFloor,
			passageOpen,
			hasObjective,
			current,
			selected,
			plannedKind,
			null,
			plannedHoard,
			blocked,
			false,
			HoardEvidenceState.Disabled,
			waiting,
			chest,
			bossEncounter,
			replanning,
			idle);
	}

	[Fact]
	public void Snapshot_sequence_covers_intuition_chest_recovery_and_passage()
	{
		FsdActivitySnapshot waiting = FsdActivityProjector.Project(Inputs(floor: Floor(current: FloorObjectiveKind.DiscoverHoard, hasObjective: true, waiting: true)));
		Assert.Equal(FsdActivityKind.WaitingIntuition, waiting.Kind);
		Assert.Equal(FsdActivityTone.Waiting, FsdActivityPresenter.Tone(in waiting));

		FsdActivitySnapshot confirm = FsdActivityProjector.Project(Inputs(floor: Floor(chest: new OpenChestActivityProjection(OpenChestActivityPhase.ConfirmingConditions, true, null, null))));
		Assert.Equal(FsdActivityKind.ConfirmingChestConditions, confirm.Kind);
		Assert.Equal("隐藏宝藏", confirm.TargetKind);

		FsdActivitySnapshot adjust = FsdActivityProjector.Project(Inputs(floor: Floor(chest: new OpenChestActivityProjection(OpenChestActivityPhase.AdjustingPosition, true, 2, 1.5f))));
		Assert.Equal(FsdActivityKind.AdjustingChestPosition, adjust.Kind);
		Assert.Equal("隐藏宝藏", adjust.TargetKind);

		FsdActivitySnapshot waitResult = FsdActivityProjector.Project(Inputs(floor: Floor(chest: new OpenChestActivityProjection(OpenChestActivityPhase.WaitingResult, false, 2, 1.5f))));
		Assert.Equal(FsdActivityKind.WaitingChestResult, waitResult.Kind);
		Assert.Equal("普通宝箱", waitResult.TargetKind);

		FsdActivitySnapshot passage = FsdActivityProjector.Project(Inputs(floor: Floor(current: FloorObjectiveKind.ActivatePassage, hasObjective: true)));
		Assert.Equal(FsdActivityKind.MovingToPassage, passage.Kind);
		var partyWait = Floor(current: FloorObjectiveKind.EnterPassage, hasObjective: true) with { WaitingForParty = true };
		Assert.Equal(FsdActivityKind.WaitingForParty, FsdActivityProjector.Project(Inputs(floor: partyWait)).Kind);
		Assert.Equal(FsdActivityKind.WaitingForUnlock, FsdActivityProjector.Project(Inputs(floor: Floor() with { WaitingForUnlock = true })).Kind);
		Assert.Equal("传送门", passage.TargetKind);
	}

	[Fact]
	public void Ordinary_banded_chest_is_not_reported_as_hidden_hoard()
	{
		OpenChestOp ordinary = new OpenChestOp(new ChestInteractionTarget(Vector3.Zero, FloorChestKind.Banded), hoardMode: () => true);
		OpenChestActivityProjection ordinaryProjection = ordinary.GetActivityProjection();
		Assert.False(ordinaryProjection.IsHoardTarget);
		FsdActivitySnapshot ordinarySnapshot = FsdActivityProjector.Project(Inputs(floor: Floor(chest: ordinaryProjection)));
		Assert.Equal(FsdActivityKind.OpeningNormalChest, ordinarySnapshot.Kind);
		Assert.Equal("普通宝箱", ordinarySnapshot.TargetKind);

		OpenChestOp hidden = new OpenChestOp(new ChestInteractionTarget(Vector3.Zero, FloorChestKind.Banded), hoardMode: () => true, hoardTarget: () => true);
		FsdActivitySnapshot hiddenSnapshot = FsdActivityProjector.Project(Inputs(floor: Floor(chest: hidden.GetActivityProjection())));
		Assert.Equal(FsdActivityKind.MovingToHoard, hiddenSnapshot.Kind);
		Assert.Equal("隐藏宝藏", hiddenSnapshot.TargetKind);
	}

	[Fact]
	public void Combat_preempts_waiting_chest_and_boss_combat_is_distinct()
	{
		FsdActivitySnapshot combat = FsdActivityProjector.Project(Inputs(floor: Floor(inCombat: true, chest: new OpenChestActivityProjection(OpenChestActivityPhase.Opening, false, null, null))));
		Assert.Equal(FsdActivityKind.InCombat, combat.Kind);
		FsdActivitySnapshot boss = FsdActivityProjector.Project(Inputs(floor: Floor(inCombat: true, bossFloor: true)));
		Assert.Equal(FsdActivityKind.BossCombat, boss.Kind);
	}

	[Fact]
	public void Current_execution_beats_planned_head_and_no_target_wait_is_not_error()
	{
		FsdActivitySnapshot executing = FsdActivityProjector.Project(Inputs(floor: Floor(hasObjective: true, current: FloorObjectiveKind.ActivatePassage, plannedKind: ObjectiveSiteKind.ConfirmedChest)));
		Assert.Equal(FsdActivityKind.MovingToPassage, executing.Kind);

		FsdActivitySnapshot planned = FsdActivityProjector.Project(Inputs(floor: Floor(plannedKind: ObjectiveSiteKind.Passage)));
		Assert.Equal(FsdActivityKind.MovingToPassage, planned.Kind);

		FsdActivitySnapshot passageSearch = FsdActivityProjector.Project(Inputs(floor: Floor(plannedKind: ObjectiveSiteKind.PassageSearch)));
		Assert.Equal(FsdActivityKind.MovingToPassage, passageSearch.Kind);
		Assert.Equal("传送门", passageSearch.TargetKind);

		FsdActivitySnapshot noTarget = FsdActivityProjector.Project(Inputs(floor: Floor(idle: 16.0)));
		Assert.Equal(FsdActivityKind.Replanning, noTarget.Kind);
		Assert.Equal(16.0, noTarget.WaitSeconds);
		Assert.NotEqual(FsdActivityKind.ErrorStopped, noTarget.Kind);

		FsdActivitySnapshot fifteen = FsdActivityProjector.Project(Inputs(floor: Floor(replanning: true, idle: 15.0)));
		Assert.Equal(FsdActivityKind.Replanning, fifteen.Kind);
		Assert.Equal(15.0, fifteen.WaitSeconds);
	}

	[Fact]
	public void Priority_covers_death_pause_leave_delete_error_and_transition_floor_cleanup()
	{
		FsdActivitySnapshot dead = FsdActivityProjector.Project(Inputs(dead: true));
		Assert.Equal(FsdActivityKind.ErrorStopped, dead.Kind);
		Assert.Equal("角色死亡", dead.Reason);

		FsdActivitySnapshot paused = FsdActivityProjector.Project(Inputs(paused: true));
		Assert.Equal(FsdActivityKind.Paused, paused.Kind);

		FsdActivitySnapshot leaving = FsdActivityProjector.Project(Inputs(leaving: true, floor: Floor()));
		Assert.Equal(FsdActivityKind.LeavingDuty, leaving.Kind);

		FsdActivitySnapshot deleting = FsdActivityProjector.Project(Inputs(deleting: true));
		Assert.Equal(FsdActivityKind.DeletingSave, deleting.Kind);

		FsdActivitySnapshot error = FsdActivityProjector.Project(Inputs(error: true, errorReason: "测试失败", paused: true, deleting: true));
		Assert.Equal(FsdActivityKind.ErrorStopped, error.Kind);
		Assert.Equal("测试失败", error.Reason);

		FsdActivityInputs transitionInputs = Inputs(transitioning: true) with { HasValidFloor = false, Floor = null };
		FsdActivitySnapshot transition = FsdActivityProjector.Project(transitionInputs);
		Assert.Equal(FsdActivityKind.Transitioning, transition.Kind);
		Assert.False(transition.HasValidFloor);
		Assert.Null(transition.Floor);
	}

	[Fact]
	public void New_session_clears_old_error_target_distance_and_attempts()
	{
		FsdActivitySnapshot old = FsdActivityProjector.Project(Inputs(generation: 1L, error: true, errorReason: "旧错误", floor: Floor(chest: new OpenChestActivityProjection(OpenChestActivityPhase.AdjustingPosition, true, 3, 2.5f))));
		Assert.Equal(FsdActivityKind.ErrorStopped, old.Kind);
		Assert.Equal(1L, old.SessionGeneration);
		FsdActivitySnapshot fresh = FsdActivityProjector.Project(Inputs(generation: 2L, floor: Floor(current: FloorObjectiveKind.ActivatePassage, hasObjective: true)));
		Assert.Equal(2L, fresh.SessionGeneration);
		Assert.Equal("传送门", fresh.TargetKind);
		Assert.Null(fresh.Distance);
		Assert.Null(fresh.Attempts);
		Assert.Null(fresh.Reason);
		Assert.Equal(FsdActivityKind.MovingToPassage, fresh.Kind);
	}

	[Fact]
	public void Presenter_status_and_tooltip_use_snapshot_and_omit_missing_fields()
	{
		FsdActivitySnapshot snapshot = FsdActivityProjector.Project(Inputs(floor: Floor(chest: new OpenChestActivityProjection(OpenChestActivityPhase.WaitingResult, false, 2, 1.25f))));
		string status = FsdCommandStatusFormatter.Format(in snapshot);
		Assert.Contains("朝圣交错路", status);
		Assert.Contains("第 23 层", status);
		Assert.Contains("等待开箱结果", status);
		string tooltip = FsdActivityPresenter.Tooltip(in snapshot);
		Assert.Contains("目标：普通宝箱", tooltip);
		Assert.Contains("距离：1.3 米", tooltip);
		Assert.Contains("尝试：2 次", tooltip);
		Assert.DoesNotContain("原因：", tooltip);

		FsdActivitySnapshot idle = FsdActivityProjector.Project(Inputs(active: false, floor: null) with { HasValidFloor = false, Floor = null });
		Assert.Equal("[深宫引路人] 待命中 · 当前不在深宫内", FsdActivityPresenter.StatusLine(in idle));
	}

	[Fact]
	public void OpenChestOp_projection_reaches_presenter_through_production_chain()
	{
		OpenChestOp op = new OpenChestOp(new ChestInteractionTarget(Vector3.Zero, FloorChestKind.Banded), hoardTarget: () => true);
		SetField(op, "_recoveryPhase", "FallbackMoving");
		OpenChestActivityProjection adjust = op.GetActivityProjection();
		FsdActivitySnapshot adjustSnapshot = FsdActivityProjector.Project(Inputs(floor: Floor(chest: adjust)));
		Assert.Equal(FsdActivityKind.AdjustingChestPosition, adjustSnapshot.Kind);
		Assert.Equal("调整开箱位置", FsdActivityPresenter.Label(in adjustSnapshot));

		SetField(op, "_recoveryPhase", "PostFallbackVerify");
		FsdActivitySnapshot verifySnapshot = FsdActivityProjector.Project(Inputs(floor: Floor(chest: op.GetActivityProjection())));
		Assert.Equal(FsdActivityKind.ConfirmingChestConditions, verifySnapshot.Kind);

		SetField(op, "_recoveryPhase", "DirectInteract");
		SetField(op, "_openWaitSince", DateTime.UtcNow);
		FsdActivitySnapshot waitSnapshot = FsdActivityProjector.Project(Inputs(floor: Floor(chest: op.GetActivityProjection())));
		Assert.Equal(FsdActivityKind.WaitingChestResult, waitSnapshot.Kind);
		Assert.Contains("等待开箱结果", FsdCommandStatusFormatter.Format(in waitSnapshot));
	}

	[Fact]
	public void Running_reserved_pause_does_not_mask_live_action()
	{
		Assert.False(FsdActivityProjector.PausedForSnapshot(active: true, progressionPauseLocked: true));
		Assert.True(FsdActivityProjector.PausedForSnapshot(active: false, progressionPauseLocked: true));
		FsdActivitySnapshot snapshot = FsdActivityProjector.Project(Inputs(active: true, paused: false, floor: Floor(current: FloorObjectiveKind.ActivatePassage, hasObjective: true)));
		Assert.Equal(FsdActivityKind.MovingToPassage, snapshot.Kind);
		Assert.NotEqual(FsdActivityKind.Paused, snapshot.Kind);
	}

	[Fact]
	public void Old_error_text_does_not_turn_a_running_new_session_into_error_stop()
	{
		FsdActivitySnapshot snapshot = FsdActivityProjector.Project(Inputs(generation: 7L, active: true, error: false, errorReason: "旧错误", floor: Floor(hasObjective: true, current: FloorObjectiveKind.OpenPlannedChest)));
		Assert.Equal(FsdActivityKind.OpeningNormalChest, snapshot.Kind);
		Assert.Null(snapshot.Reason);
	}

	[Fact]
	public void Normal_run_host_stop_is_completed_and_projects_completed()
	{
		Assert.True(RunHost.IsCompletedStop("terminal-reward-confirmed", new MultiLoopDriver(1, false)));
		Assert.True(RunHost.IsCompletedStop("fsd-final-loop-complete", new MultiLoopDriver(2, false)));
		Assert.False(RunHost.IsCompletedStop("requested", new MultiLoopDriver(1, false)));
		Assert.False(RunHost.IsCompletedStop("start-exception", new MultiLoopDriver(1, false)));
		FsdActivitySnapshot completed = FsdActivityProjector.Project(Inputs(active: false, completed: true));
		Assert.Equal(FsdActivityKind.Completed, completed.Kind);
	}

	[Fact]
	public void Dungeon_id_fallback_ignores_zero_outside_values()
	{
		Assert.Equal(4u, FsdEngine.ResolveActivityDungeonId(farmingId: 0u, checkpointId: 0u, dutyId: 0u, configId: 4u));
		Assert.Equal(2u, FsdEngine.ResolveActivityDungeonId(farmingId: 0u, checkpointId: 0u, dutyId: 2u, configId: 4u));
		Assert.Equal(4u, FsdEngine.ResolveActivityDungeonId(farmingId: 0u, checkpointId: 4u, dutyId: 2u, configId: 3u));
		Assert.Equal(1u, FsdEngine.ResolveActivityDungeonId(farmingId: 1u, checkpointId: 4u, dutyId: 2u, configId: 3u));
	}

	[Fact]
	public void In_duty_leaving_and_non_bmr_boss_combat_are_preserved()
	{
		FsdActivitySnapshot leaving = FsdActivityProjector.Project(Inputs(leaving: true, floor: Floor()));
		Assert.Equal(FsdActivityKind.LeavingDuty, leaving.Kind);
		FsdActivitySnapshot boss = FsdActivityProjector.Project(Inputs(floor: Floor(inCombat: true, bossFloor: true)));
		Assert.Equal(FsdActivityKind.BossCombat, boss.Kind);
	}

	private static void SetField(OpenChestOp op, string name, object value)
	{
		FieldInfo field = typeof(OpenChestOp).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic) ?? throw new InvalidOperationException("missing field " + name);
		field.SetValue(op, value is string enumName ? Enum.Parse(field.FieldType, enumName) : value);
	}

    [Fact]
    public void Weakness_wait_outranks_stale_pre_death_activity_and_is_not_an_error()
    {
        var waiting=Floor() with { WaitingForRecovery=true, InCombat=true, WaitingForLamp=true,
            WaitingForUnlock=true, WaitingForIntuition=true, BossFloor=false, BossEncounterActive=false };
        var shown=FsdActivityProjector.Project(Inputs(floor:waiting));
        Assert.Equal(FsdActivityKind.WaitingForRecovery,shown.Kind);
        Assert.Equal(FsdActivityTone.Waiting,FsdActivityPresenter.Tone(in shown));
        Assert.Equal(FsdActivityKind.InCombat,FsdActivityProjector.Project(
            Inputs(floor:waiting with { WaitingForRecovery=false })).Kind);
    }


    [Fact]
    public void A_reset_boss_can_show_weakness_wait_but_real_combat_always_wins()
    {
        var f=Floor(phase:FloorPhase.BossFloor,bossFloor:true) with {WaitingForRecovery=true};
        Assert.Equal(FsdActivityKind.WaitingForRecovery,FsdActivityProjector.Project(Inputs(floor:f)).Kind);
        Assert.Equal(FsdActivityKind.BossCombat,FsdActivityProjector.Project(Inputs(floor:f with {InCombat=true})).Kind);
    }

}
