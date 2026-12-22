using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using Dalamud.Plugin.Services;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Dalamud.Encounter;
using DeepDungeon.Fsd.Dalamud.Runtime.Helpers;
using DeepDungeon.Fsd.Runtime;
using FFXIVClientStructs.FFXIV.Client.Game;
using Xunit;

namespace FsdInteractionChecks;

[Collection("Batch5StatefulControllers")]
public sealed class Batch5SprintTests
{
	[Fact]
	public void Only_one_controller_owns_dispatch_at_a_time()
	{
		AutoSprintController first = new AutoSprintController(new FsdSettings(), null);
		AutoSprintController second = new AutoSprintController(new FsdSettings(), null);
		try
		{
			Assert.True(first.IsOperationalOwner);
			Assert.False(second.IsOperationalOwner);
		}
		finally
		{
			second.Dispose();
			first.Dispose();
		}
	}

	[Fact]
	public void Scheduler_distinguishes_submission_from_sprint_status_gain_and_loss()
	{
		AutoSprintDispatchLedger ledger = new AutoSprintDispatchLedger(new AutoSprintAttemptGate(), new AutoSprintConfirmationWindow());
		Assert.True(ledger.TryBeginAutoAttempt(1.0, actionReady: true));
		ledger.CompleteAttempt(1.0, success: true);
		Assert.Equal("submitted", ledger.LastOutcome);
		Assert.True(ledger.ConfirmationPending);
		Assert.True(double.IsNegativeInfinity(ledger.LastGainedAtSeconds));
		Assert.False(ledger.TryBeginAutoAttempt(1.1, actionReady: true));

		Assert.Equal(AutoSprintStatusTransition.Gained, ledger.ObserveSprintStatus(1.2, active: true));
		Assert.Equal(1.2, ledger.LastGainedAtSeconds);
		Assert.Equal(1.2, ledger.LastStatusConfirmationAtSeconds);
		Assert.False(ledger.RefreshConfirmation(1.2, sprintStatusActive: true, out bool timedOut));
		Assert.False(timedOut);
		Assert.Equal(AutoSprintStatusTransition.Lost, ledger.ObserveSprintStatus(20.0, active: false));
		Assert.Equal(20.0, ledger.LastLostAtSeconds);
		Assert.Equal("lost", ledger.LastOutcome);
	}

	[Fact]
	public void Scheduler_separates_status_timeout_action_lock_priority_and_rejection()
	{
		AutoSprintDispatchLedger ledger = new AutoSprintDispatchLedger(new AutoSprintAttemptGate(), new AutoSprintConfirmationWindow());
		Assert.True(ledger.TryBeginAutoAttempt(1.0, actionReady: false) == false);
		Assert.True(ledger.ObserveActionReady(2.0, ready: false) == false);
		Assert.False(ledger.TryBeginAutoAttempt(2.1, actionReady: false));
		Assert.True(ledger.ObserveActionReady(3.0, ready: true));
		Assert.Equal(3.0, ledger.LastReadyAtSeconds);
		Assert.True(ledger.TryBeginAutoAttempt(3.0, actionReady: true));
		Assert.True(ledger.RecordBlocked(3.0, "priority"));
		Assert.False(ledger.RecordBlocked(3.1, "priority"));
		Assert.True(ledger.RecordBlocked(3.2, "action-lock"));
		Assert.Equal("blocked:action-lock", ledger.LastOutcome);
		ledger.CompleteAttempt(3.0, success: false);
		Assert.Equal("rejected", ledger.LastOutcome);
		Assert.False(ledger.TryBeginAutoAttempt(4.9, actionReady: true));
		Assert.True(ledger.TryBeginAutoAttempt(5.0, actionReady: true));
		ledger.CompleteAttempt(5.0, success: true);
		Assert.True(ledger.RefreshConfirmation(5.1, sprintStatusActive: false, out bool timedOut));
		Assert.False(timedOut);
		Assert.False(ledger.RefreshConfirmation(8.0, sprintStatusActive: false, out timedOut));
		Assert.True(timedOut);
		ledger.RecordStatusTimeout(8.0);
		Assert.Equal("status-timeout", ledger.LastOutcome);
		Assert.Equal(8.0, ledger.LastStatusTimeoutAtSeconds);
	}

	[Fact]
	public void Skill_ready_timestamp_advances_only_on_transition_into_ready()
	{
		AutoSprintDispatchLedger ledger = new AutoSprintDispatchLedger(new AutoSprintAttemptGate(), new AutoSprintConfirmationWindow());
		Assert.True(ledger.ObserveSkillReadiness(1.0, ready: false));
		Assert.True(double.IsNegativeInfinity(ledger.LastReadyAtSeconds));
		Assert.True(ledger.ObserveSkillReadiness(2.0, ready: true));
		Assert.Equal(2.0, ledger.LastReadyAtSeconds);
		Assert.Equal(2.0, ledger.LastSkillReadinessSampledAtSeconds);
		for (int frame = 0; frame < 600; frame++)
		{
			Assert.False(ledger.ObserveSkillReadiness(2.0 + (frame + 1) / 60.0, ready: true));
		}
		Assert.Equal(2.0, ledger.LastReadyAtSeconds);
		Assert.Equal(12.0, ledger.LastSkillReadinessSampledAtSeconds, 3);
		Assert.True(ledger.ObserveSkillReadiness(20.0, ready: false));
		Assert.True(ledger.ObserveSkillReadiness(21.0, ready: true));
		Assert.Equal(21.0, ledger.LastReadyAtSeconds);

		AutoSprintDispatchLedger unknown = new AutoSprintDispatchLedger(new AutoSprintAttemptGate(), new AutoSprintConfirmationWindow());
		Assert.False(unknown.ObserveSkillReadiness(1.0, ready: null));
		Assert.Equal(AutoSprintSkillReadiness.Unknown, unknown.SkillReadiness);
		Assert.True(unknown.ObserveSkillReadiness(2.0, ready: true));
		Assert.Equal(2.0, unknown.LastReadyAtSeconds);

		AutoSprintDispatchLedger cycle = new AutoSprintDispatchLedger(new AutoSprintAttemptGate(), new AutoSprintConfirmationWindow());
		Assert.True(cycle.ObserveSkillReadiness(1.0, ready: true));
		Assert.Equal(1.0, cycle.LastReadyAtSeconds);
		Assert.True(cycle.ObserveSkillReadiness(2.0, ready: null));
		Assert.Equal(AutoSprintSkillReadiness.Unknown, cycle.SkillReadiness);
		Assert.Equal(1.0, cycle.LastReadyAtSeconds);
		Assert.True(cycle.ObserveSkillReadiness(3.0, ready: true));
		Assert.Equal(3.0, cycle.LastReadyAtSeconds);
	}

	[Fact]
	public void Initial_and_reentry_buff_gains_without_pending_are_independent()
	{
		AutoSprintDispatchLedger ledger = new AutoSprintDispatchLedger(new AutoSprintAttemptGate(), new AutoSprintConfirmationWindow());
		Assert.Equal(AutoSprintStatusTransition.Gained, ledger.ObserveSprintStatus(1.0, active: true));
		Assert.Equal(0, ledger.ConfirmedSubmissionCount);
		Assert.Equal(1, ledger.IndependentBuffGainCount);
		ledger.ResetSession();
		Assert.Equal(AutoSprintStatusTransition.Gained, ledger.ObserveSprintStatus(2.0, active: true));
		Assert.Equal(0, ledger.ConfirmedSubmissionCount);
		Assert.Equal(1, ledger.IndependentBuffGainCount);
		Assert.Equal("buff-observed", ledger.LastOutcome);
	}

	[Fact]
	public void Manual_submission_buff_confirms_and_can_clear_auto_stop()
	{
		AutoSprintDispatchLedger ledger = new AutoSprintDispatchLedger(new AutoSprintAttemptGate(), new AutoSprintConfirmationWindow());
		ledger.MarkSubmissionUncertain(1.0, "post-send:StartCooldown");
		Assert.True(ledger.SubmissionUncertain);
		ledger.CompleteAttempt(2.0, success: true);
		Assert.Equal(AutoSprintStatusTransition.Gained, ledger.ObserveSprintStatus(3.0, active: true));
		Assert.Equal(1, ledger.ConfirmedSubmissionCount);
		Assert.Equal(0, ledger.IndependentBuffGainCount);
		Assert.False(ledger.SubmissionUncertain);
		Assert.Equal(string.Empty, ledger.AutoStoppedReason);
	}

	[Fact]
	public void Host_completion_requires_a_prepared_call_token()
	{
		EncounterMechanicHost host = (EncounterMechanicHost)RuntimeHelpers.GetUninitializedObject(typeof(EncounterMechanicHost));
		List<(long CallId, bool Result, bool Exceptional, string? Error)> completed = new List<(long, bool, bool, string?)>();
		object owner = new object();
		host.SetSprintUseHooks(owner, (type, id, target, callId) => false, (type, id, callId, result, exceptional, error) => completed.Add((callId, result, exceptional, error)));
		Assert.Equal(0L, host.PrepareSprintUse(ActionType.Action, 3u, 0uL));
		host.NotifySprintUseCompleted(0L, ActionType.Action, 3u, result: false, exceptional: false, null);
		Assert.Empty(completed);

		host.SetSprintUseHooks(owner, (type, id, target, callId) => true, (type, id, callId, result, exceptional, error) => completed.Add((callId, result, exceptional, error)));
		long callId = host.PrepareSprintUse(ActionType.Action, 3u, 0uL);
		Assert.NotEqual(0L, callId);
		host.NotifySprintUseCompleted(callId, ActionType.Action, 3u, result: false, exceptional: true, "boom");
		Assert.Single(completed);
		Assert.Equal(callId, completed[0].CallId);
		Assert.True(completed[0].Exceptional);
		Assert.Equal("boom", completed[0].Error);
	}

	[Fact]
	public void Scheduler_records_queue_animation_skill_ready_and_priority_timestamps()
	{
		AutoSprintDispatchLedger ledger = new AutoSprintDispatchLedger(new AutoSprintAttemptGate(), new AutoSprintConfirmationWindow());
		Assert.False(ledger.ObserveActionQueue(1.0, queued: true));
		Assert.True(ledger.ObserveActionQueue(2.0, queued: false));
		Assert.Equal(2.0, ledger.LastActionQueueClearedAtSeconds);
		Assert.False(ledger.ObserveAnimationLock(3.0, locked: true));
		Assert.True(ledger.ObserveAnimationLock(4.0, locked: false));
		Assert.Equal(4.0, ledger.LastAnimationLockClearedAtSeconds);
		Assert.False(ledger.ObserveActionReady(5.0, ready: false));
		Assert.True(ledger.ObserveActionReady(6.0, ready: true));
		Assert.Equal(6.0, ledger.LastReadyAtSeconds);
		Assert.True(ledger.ObservePriority(7.0, blocked: true));
		Assert.Equal(7.0, ledger.LastPriorityBlockedAtSeconds);
		Assert.False(ledger.ObservePriority(8.0, blocked: false));
	}

	[Fact]
	public void Scheduler_stops_auto_after_three_consecutive_status_timeouts()
	{
		AutoSprintDispatchLedger ledger = new AutoSprintDispatchLedger(new AutoSprintAttemptGate(), new AutoSprintConfirmationWindow());
		for (int i = 0; i < AutoSprintDispatchLedger.MaxConsecutiveStatusTimeouts; i++)
		{
			double submittedAt = 1.0 + i * 10.0;
			Assert.True(ledger.TryBeginAutoAttempt(submittedAt, actionReady: true));
			ledger.CompleteAttempt(submittedAt, success: true);
			Assert.False(ledger.RefreshConfirmation(submittedAt + 3.1, sprintStatusActive: false, out bool timedOut));
			Assert.True(timedOut);
			ledger.RecordStatusTimeout(submittedAt + 3.1);
		}
		Assert.Equal(3, ledger.ConsecutiveStatusTimeouts);
		Assert.Equal("status-timeout-streak", ledger.AutoStoppedReason);
		Assert.Equal("auto-stopped:status-timeout-streak", ledger.LastOutcome);
		Assert.False(ledger.TryBeginAutoAttempt(100.0, actionReady: true));
		Assert.Equal(AutoSprintStatusTransition.Gained, ledger.ObserveSprintStatus(101.0, active: true));
		Assert.Equal(3, ledger.ConsecutiveStatusTimeouts);
		Assert.Equal("status-timeout-streak", ledger.AutoStoppedReason);
	}

	[Fact]
	public void Scheduler_blocks_auto_after_an_uncertain_submission_until_status_gain()
	{
		AutoSprintDispatchLedger ledger = new AutoSprintDispatchLedger(new AutoSprintAttemptGate(), new AutoSprintConfirmationWindow());
		Assert.True(ledger.TryBeginAutoAttempt(1.0, actionReady: true));
		ledger.CompleteAttempt(1.0, success: true);
		ledger.MarkSubmissionUncertain(1.1, "post-send:StartCooldown");
		Assert.True(ledger.SubmissionUncertain);
		Assert.Equal("submission-uncertain", ledger.AutoStoppedReason);
		Assert.False(ledger.TryBeginAutoAttempt(10.0, actionReady: true));
		Assert.Equal(AutoSprintStatusTransition.Gained, ledger.ObserveSprintStatus(11.0, active: true));
		Assert.True(ledger.SubmissionUncertain);
		Assert.Equal("submission-uncertain", ledger.AutoStoppedReason);
		Assert.Equal(0, ledger.ConfirmedSubmissionCount);
		Assert.Equal(1, ledger.IndependentBuffGainCount);
		ledger.ResetSession();
		Assert.False(ledger.SubmissionUncertain);
		Assert.Equal(string.Empty, ledger.AutoStoppedReason);
	}

	[Fact]
	public void Scheduler_stopped_state_has_one_blocked_reason_for_six_hundred_frames()
	{
		AutoSprintDispatchLedger ledger = new AutoSprintDispatchLedger(new AutoSprintAttemptGate(), new AutoSprintConfirmationWindow());
		ledger.MarkSubmissionUncertain(1.0, "post-send:StartCooldown");
		int logs = 0;
		for (int frame = 0; frame < 600; frame++)
		{
			string normalReason = ((frame & 1) == 0) ? "priority" : "zone";
			if (ledger.RecordBlockedWithAutoStop(1.0 + frame / 60.0, normalReason))
			{
				logs++;
			}
		}
		Assert.Equal(1, logs);
		Assert.Equal(1, ledger.BlockedReasonChangeCount);
		Assert.Equal("submission-uncertain", ledger.LastBlockedReason);
		Assert.Equal(1.0, ledger.LastBlockedAtSeconds);
	}

	[Fact]
	public void Scheduler_records_environment_and_skill_readiness_separately()
	{
		AutoSprintDispatchLedger ledger = new AutoSprintDispatchLedger(new AutoSprintAttemptGate(), new AutoSprintConfirmationWindow());
		Assert.False(ledger.ObserveActionEnvironment(1.0, available: false));
		Assert.True(ledger.ObserveActionEnvironment(2.0, available: true));
		Assert.Equal(2.0, ledger.LastActionEnvironmentAvailableAtSeconds);
		Assert.Equal(AutoSprintSkillReadiness.Unknown, ledger.SkillReadiness);
		Assert.True(ledger.ObserveSkillReadiness(3.0, ready: false));
		Assert.Equal(AutoSprintSkillReadiness.NotReady, ledger.SkillReadiness);
		Assert.Equal(3.0, ledger.LastSkillReadinessKnownAtSeconds);
		Assert.True(ledger.ObserveSkillReadiness(4.0, ready: null));
		Assert.Equal(AutoSprintSkillReadiness.Unknown, ledger.SkillReadiness);
		Assert.Equal(4.0, ledger.LastSkillReadinessUnknownAtSeconds);
		Assert.True(ledger.ObserveSkillReadiness(5.0, ready: true));
		Assert.Equal(AutoSprintSkillReadiness.Ready, ledger.SkillReadiness);
		Assert.Equal(5.0, ledger.LastReadyAtSeconds);
	}

	[Fact]
	public void Scheduler_buff_without_a_pending_submission_is_not_counted_as_confirmed()
	{
		AutoSprintDispatchLedger ledger = new AutoSprintDispatchLedger(new AutoSprintAttemptGate(), new AutoSprintConfirmationWindow());
		Assert.Equal(AutoSprintStatusTransition.Gained, ledger.ObserveSprintStatus(1.0, active: true));
		Assert.Equal(0, ledger.ConfirmedSubmissionCount);
		Assert.Equal(1, ledger.IndependentBuffGainCount);
		Assert.Equal("buff-observed", ledger.LastOutcome);
		Assert.Equal(1.0, ledger.LastIndependentBuffGainAtSeconds);
		Assert.True(double.IsNegativeInfinity(ledger.LastStatusConfirmationAtSeconds));
		Assert.Equal(AutoSprintStatusTransition.Lost, ledger.ObserveSprintStatus(2.0, active: false));
		ledger.CompleteAttempt(3.0, success: true);
		Assert.Equal(AutoSprintStatusTransition.Gained, ledger.ObserveSprintStatus(4.0, active: true));
		Assert.Equal(1, ledger.ConfirmedSubmissionCount);
		Assert.Equal(1, ledger.IndependentBuffGainCount);
		Assert.Equal("gained", ledger.LastOutcome);
		Assert.Equal(4.0, ledger.LastStatusConfirmationAtSeconds);
	}

	[Fact]
	public void Confirmation_window_pauses_while_skip_status_is_active()
	{
		AutoSprintConfirmationWindow window = new AutoSprintConfirmationWindow();
		window.ObserveSubmission(1.0);
		Assert.True(window.Refresh(2.0, sprintStatusActive: false, out bool timedOut, paused: true));
		Assert.False(timedOut);
		Assert.True(window.Refresh(6.0, sprintStatusActive: false, out timedOut, paused: true));
		Assert.False(timedOut);
		Assert.True(window.Refresh(6.5, sprintStatusActive: false, out timedOut));
		Assert.False(timedOut);
		Assert.True(window.Refresh(8.4, sprintStatusActive: false, out timedOut));
		Assert.False(timedOut);
		Assert.False(window.Refresh(8.5, sprintStatusActive: false, out timedOut));
		Assert.True(timedOut);
	}

	[Fact]
	public void Controller_clears_old_confirmation_on_scope_session_generation_change()
	{
		DeepDungeonScopeService service = new DeepDungeonScopeService(bindEvents: false);
		AutoSprintController controller = new AutoSprintController(new FsdSettings(), null, service);
		controller.SeedPendingConfirmationForTests(1.0);
		Assert.True(controller.HasPendingConfirmationForTests);
		long oldGeneration = service.SessionGeneration;
		service.Invalidate("logout");
		Assert.True(service.SessionGeneration > oldGeneration);
		controller.ObserveSessionGenerationForTests(2L);
		Assert.False(controller.HasPendingConfirmationForTests);
		Assert.Equal(0, controller.ConfirmedSubmissionCountForTests);
		controller.ObserveSprintStatusForTests(3.0, active: true);
		Assert.Equal(0, controller.ConfirmedSubmissionCountForTests);
		Assert.Equal(1, controller.IndependentBuffGainCountForTests);
		controller.Dispose();
		service.Dispose();
	}

	[Fact]
	public void Controller_update_clears_old_confirmation_before_first_auto_schedule()
	{
		DeepDungeonScopeService service = new DeepDungeonScopeService(bindEvents: false);
		AutoSprintController controller = new AutoSprintController(new FsdSettings(), null, service);
		controller.SeedPendingConfirmationForTests(1.0);
		Assert.True(controller.HasPendingConfirmationForTests);
		service.Invalidate("logout");
		PropertyInfo frameworkProperty = typeof(Service).GetProperty("Framework", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic) ?? throw new InvalidOperationException("Service.Framework not found");
		object? previous = frameworkProperty.GetValue(null);
		IFramework fakeFramework = DispatchProxy.Create<IFramework, FakeFrameworkProxy>();
		try
		{
			frameworkProperty.SetValue(null, fakeFramework);
			controller.Update(default(DeepDungeonStateSnapshot), priorityOperationActive: false);
		}
		finally
		{
			frameworkProperty.SetValue(null, previous);
		}
		Assert.False(controller.HasPendingConfirmationForTests);
		controller.ObserveSprintStatusForTests(2.0, active: true);
		Assert.Equal(0, controller.ConfirmedSubmissionCountForTests);
		Assert.Equal(1, controller.IndependentBuffGainCountForTests);
		controller.Dispose();
		service.Dispose();
	}

	private class FakeFrameworkProxy : DispatchProxy
	{
		protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
		{
			if (targetMethod?.Name == "get_IsInFrameworkUpdateThread")
			{
				return true;
			}
			Type returnType = targetMethod?.ReturnType ?? typeof(void);
			return returnType == typeof(void) ? null : (returnType.IsValueType ? Activator.CreateInstance(returnType) : null);
		}
	}

	[Fact]
	public void Host_can_mark_a_prepared_call_as_direct_packet_handled()
	{
		EncounterMechanicHost host = (EncounterMechanicHost)RuntimeHelpers.GetUninitializedObject(typeof(EncounterMechanicHost));
		object owner = new object();
		host.SetSprintUseHooks(owner, (type, id, target, callId) => true, (type, id, callId, result, exceptional, error) => { }, callId => callId != 0L);
		long callId = host.PrepareSprintUse(ActionType.Action, 3u, 0uL);
		Assert.NotEqual(0L, callId);
		Assert.True(host.IsSprintUseDirect(callId));
		Assert.False(host.IsSprintUseDirect(0L));
	}

	[Fact]
	public void Sprint_policy_requires_all_basic_gates()
	{
		Assert.True(AutoSprintPolicy.ShouldSprint(ReadySnapshot()));
		Assert.False(AutoSprintPolicy.ShouldSprint(ReadySnapshot() with { Enabled = false }));
		Assert.False(AutoSprintPolicy.ShouldSprint(ReadySnapshot() with { InDeepDungeon = false }));
		Assert.False(AutoSprintPolicy.ShouldSprint(ReadySnapshot() with { PlayerAvailable = false }));
		Assert.False(AutoSprintPolicy.ShouldSprint(ReadySnapshot() with { PlayerDead = true }));
		Assert.False(AutoSprintPolicy.ShouldSprint(ReadySnapshot() with { ZoneBlocked = true }));
		Assert.False(AutoSprintPolicy.ShouldSprint(ReadySnapshot() with { ActionBlocked = true }));
		Assert.False(AutoSprintPolicy.ShouldSprint(ReadySnapshot() with { HasSprintBlockingStatus = true }));
		Assert.False(AutoSprintPolicy.ShouldSprint(ReadySnapshot() with { PriorityOperationActive = true }));
	}

	[Fact]
	public void Sprint_policy_waits_for_unblocked_grace_window()
	{
		Assert.False(AutoSprintPolicy.ShouldSprint(ReadySnapshot() with { SecondsSinceZoneUnblocked = 0.4 }));
		Assert.False(AutoSprintPolicy.ShouldSprint(ReadySnapshot() with { SecondsSinceActionUnblocked = 0.4 }));
		Assert.True(AutoSprintPolicy.ShouldSprint(ReadySnapshot() with { SecondsSinceZoneUnblocked = 0.5, SecondsSinceActionUnblocked = 0.5 }));
	}

	[Fact]
	public void Sprint_attempt_gate_reserves_a_slot_before_dispatch()
	{
		AutoSprintAttemptGate gate = new AutoSprintAttemptGate();
		Assert.True(gate.TryBeginAttempt(10.0));
		Assert.False(gate.TryBeginAttempt(10.0));
		Assert.False(gate.TryBeginAttempt(11.1));
		Assert.True(gate.TryBeginAttempt(11.2));
	}

	[Fact]
	public void Failed_attempts_are_rate_limited_by_fixed_clock()
	{
		AutoSprintAttemptGate gate = new AutoSprintAttemptGate();
		int attempts = 0;
		for (int i = 0; i < 60; i++)
		{
			double nowSeconds = i / 60.0;
			if (gate.TryBeginAttempt(nowSeconds))
			{
				attempts++;
				gate.RecordFailure(nowSeconds);
			}
		}
		Assert.Equal(1, attempts);
	}

	[Fact]
	public void Attempt_gate_resets_after_context_change()
	{
		AutoSprintAttemptGate gate = new AutoSprintAttemptGate();
		Assert.True(gate.TryBeginAttempt(1.0));
		gate.Reset();
		Assert.True(gate.TryBeginAttempt(1.0));
	}

	[Fact]
	public void Manual_rejection_or_exception_sets_shared_failure_backoff_for_auto()
	{
		AutoSprintDispatchLedger ledger = new AutoSprintDispatchLedger(new AutoSprintAttemptGate(), new AutoSprintConfirmationWindow());
		ledger.CompleteAttempt(1.0, success: false);
		Assert.False(ledger.TryBeginAutoAttempt(1.0));
		Assert.False(ledger.TryBeginAutoAttempt(2.9));
		Assert.True(ledger.TryBeginAutoAttempt(3.0));
	}

	[Fact]
	public void Manual_and_auto_success_share_confirmation_without_a_host_callback()
	{
		AutoSprintDispatchLedger manual = new AutoSprintDispatchLedger(new AutoSprintAttemptGate(), new AutoSprintConfirmationWindow());
		manual.CompleteAttempt(1.0, success: true);
		Assert.True(manual.ConfirmationPending);
		Assert.False(manual.TryBeginAutoAttempt(1.0));
		Assert.False(manual.TryBeginAutoAttempt(2.0));
		Assert.False(manual.RefreshConfirmation(2.0, sprintStatusActive: true, out bool timedOut));
		Assert.False(timedOut);
		Assert.True(manual.TryBeginAutoAttempt(2.2));

		AutoSprintDispatchLedger auto = new AutoSprintDispatchLedger(new AutoSprintAttemptGate(), new AutoSprintConfirmationWindow());
		auto.CompleteAttempt(1.0, success: true);
		Assert.True(auto.ConfirmationPending);
		Assert.False(auto.TryBeginAutoAttempt(1.0));
	}

	[Fact]
	public void Observed_accepted_sprint_blocks_immediate_auto_attempt()
	{
		AutoSprintAttemptGate gate = new AutoSprintAttemptGate();
		gate.ObserveAcceptedSprint(20.0);
		Assert.False(gate.TryBeginAttempt(20.0));
		Assert.False(gate.TryBeginAttempt(21.1));
		Assert.True(gate.TryBeginAttempt(21.2));
	}

	[Fact]
	public void Delayed_sprint_status_blocks_until_observed_or_timed_out()
	{
		AutoSprintConfirmationWindow confirmation = new AutoSprintConfirmationWindow();
		confirmation.ObserveSubmission(1.0);
		Assert.True(confirmation.Refresh(1.5, sprintStatusActive: false, out bool timedOut));
		Assert.False(timedOut);
		Assert.False(confirmation.Refresh(2.0, sprintStatusActive: true, out timedOut));
		Assert.False(timedOut);
		Assert.False(confirmation.IsAwaiting);

		confirmation.ObserveSubmission(10.0);
		Assert.True(confirmation.Refresh(12.0, sprintStatusActive: false, out timedOut));
		Assert.False(timedOut);
		Assert.False(confirmation.Refresh(13.0, sprintStatusActive: false, out timedOut));
		Assert.True(timedOut);
		Assert.False(confirmation.IsAwaiting);
	}

	[Fact]
	public void Manual_first_and_auto_first_share_the_same_attempt_slot()
	{
		AutoSprintAttemptGate manualFirst = new AutoSprintAttemptGate();
		manualFirst.ObserveAcceptedSprint(1.0);
		Assert.False(manualFirst.TryBeginAttempt(1.0));
		Assert.False(manualFirst.TryBeginAttempt(2.0));
		Assert.True(manualFirst.TryBeginAttempt(2.2));

		AutoSprintAttemptGate autoFirst = new AutoSprintAttemptGate();
		Assert.True(autoFirst.TryBeginAttempt(1.0));
		autoFirst.ObserveAcceptedSprint(1.0);
		Assert.False(autoFirst.TryBeginAttempt(1.0));
		Assert.False(autoFirst.TryBeginAttempt(2.0));
		Assert.True(autoFirst.TryBeginAttempt(2.2));
	}

	private static AutoSprintSnapshot ReadySnapshot()
	{
		return new AutoSprintSnapshot(
			Enabled: true,
			InDeepDungeon: true,
			PlayerAvailable: true,
			PlayerDead: false,
			ZoneBlocked: false,
			ActionBlocked: false,
			HasSprintBlockingStatus: false,
			PriorityOperationActive: false,
			SecondsSinceZoneUnblocked: 1.0,
			SecondsSinceActionUnblocked: 1.0);
	}
}
