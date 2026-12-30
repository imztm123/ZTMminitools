using System;

namespace DeepDungeon.Fsd.Core;

public enum AutoSprintStatusTransition
{
	None,
	Gained,
	Lost
}

public enum AutoSprintSkillReadiness
{
	Unknown,
	Ready,
	NotReady
}

public sealed class AutoSprintDispatchLedger
{
	public const double RecentAttemptSeconds = 0.25;

	public const int MaxConsecutiveStatusTimeouts = 3;

	private readonly AutoSprintAttemptGate _attempts;

	private readonly AutoSprintConfirmationWindow _confirmation;

	private double _lastAttemptAtSeconds = double.NegativeInfinity;

	private bool _sprintStatusActive;

	private bool _actionEnvironmentAvailable = true;

	private bool _legacyActionReady = true;

	private AutoSprintSkillReadiness _skillReadiness = AutoSprintSkillReadiness.Unknown;

	private bool _actionQueued;

	private bool _animationLocked;

	private bool _priorityBlocked;
	private bool _combatTimeout, _recoveryUsed, _probing, _probePending;
	private double _safeSince = double.NegativeInfinity;
	private double _lastSafeSample = double.NegativeInfinity;

	public string RecoveryResult { get; private set; } = string.Empty;
	public double LastRecoveryAtSeconds { get; private set; } = double.NegativeInfinity;
	public const double RecoveryQuietSeconds = 2;
	public const double RecoveryMinimumSeconds = 60;
	public bool RecoveryEligible => _combatTimeout && !_recoveryUsed && !SubmissionUncertain &&
		AutoStoppedReason == "status-timeout-streak" && ConfirmedSubmissionCount > 0;

	public void InterruptRecovery()
	{
		_safeSince = _lastSafeSample = double.NegativeInfinity;
	}

	// A single attempt per floor, only after leaving the fight in which the
	// circuit opened. Neither Ready alone nor a timer alone can clear the stop.
	public bool TryBeginTimeoutRecovery(double now, bool inCombat, bool safe)
	{
		if (!RecoveryEligible || !safe || inCombat || _confirmation.IsAwaiting || _sprintStatusActive ||
			_priorityBlocked || _actionQueued || _animationLocked || !_actionEnvironmentAvailable ||
			_skillReadiness != AutoSprintSkillReadiness.Ready || LastSkillReadinessSampledAtSeconds != now ||
			!double.IsFinite(now) || now - LastStatusTimeoutAtSeconds < RecoveryMinimumSeconds ||
			now - LastSubmissionAtSeconds < RecoveryMinimumSeconds || IsRecentAttempt(now))
		{
			InterruptRecovery();
			return false;
		}
		if (now < _lastSafeSample || now - _lastSafeSample > AutoSprintTiming.SafetyBufferSeconds)
			_safeSince = now;
		_lastSafeSample = now;
		if (now - _safeSince < RecoveryQuietSeconds || !_attempts.TryBeginAttempt(now)) return false;
		_recoveryUsed = _probing = true;
		LastRecoveryAtSeconds = now;
		RecoveryResult = "probe-started";
		return true;
	}

	public bool ConfirmationPending => _confirmation.IsAwaiting;

	public double LastSubmissionAtSeconds { get; private set; } = double.NegativeInfinity;

	public double LastGainedAtSeconds { get; private set; } = double.NegativeInfinity;

	public double LastLostAtSeconds { get; private set; } = double.NegativeInfinity;

	public double LastReadyAtSeconds { get; private set; } = double.NegativeInfinity;

	public double LastActionEnvironmentAvailableAtSeconds { get; private set; } = double.NegativeInfinity;

	public double LastSkillReadinessKnownAtSeconds { get; private set; } = double.NegativeInfinity;

	public double LastSkillReadinessSampledAtSeconds { get; private set; } = double.NegativeInfinity;

	public double LastSkillReadinessUnknownAtSeconds { get; private set; } = double.NegativeInfinity;

	public double LastBuffObservationAtSeconds { get; private set; } = double.NegativeInfinity;

	public double LastIndependentBuffGainAtSeconds { get; private set; } = double.NegativeInfinity;

	public double LastActionQueueClearedAtSeconds { get; private set; } = double.NegativeInfinity;

	public double LastAnimationLockClearedAtSeconds { get; private set; } = double.NegativeInfinity;

	public double LastStatusConfirmationAtSeconds { get; private set; } = double.NegativeInfinity;

	public double LastStatusTimeoutAtSeconds { get; private set; } = double.NegativeInfinity;

	public double LastPriorityBlockedAtSeconds { get; private set; } = double.NegativeInfinity;

	public double LastBlockedAtSeconds { get; private set; } = double.NegativeInfinity;

	public int ConsecutiveNativeFailures { get; private set; }

	public int ConsecutiveStatusTimeouts { get; private set; }

	public int ConfirmedSubmissionCount { get; private set; }

	public int IndependentBuffGainCount { get; private set; }

	public bool SubmissionUncertain { get; private set; }

	public string AutoStoppedReason { get; private set; } = string.Empty;

	public int BlockedReasonChangeCount { get; private set; }

	public bool SprintStatusActive => _sprintStatusActive;

	public bool ActionEnvironmentAvailable => _actionEnvironmentAvailable;

	public AutoSprintSkillReadiness SkillReadiness => _skillReadiness;

	public bool ActionReady => _actionEnvironmentAvailable;

	public string LastOutcome { get; private set; } = string.Empty;

	public string LastBlockedReason { get; private set; } = string.Empty;

	public AutoSprintDispatchLedger(AutoSprintAttemptGate attempts, AutoSprintConfirmationWindow confirmation)
	{
		_attempts = attempts;
		_confirmation = confirmation;
	}

	public AutoSprintStatusTransition ObserveSprintStatus(double nowSeconds, bool active)
	{
		AutoSprintStatusTransition transition = AutoSprintStatusTransition.None;
		if (active && !_sprintStatusActive)
		{
			bool pendingSubmission = _confirmation.IsAwaiting;
			LastGainedAtSeconds = nowSeconds;
			LastBuffObservationAtSeconds = nowSeconds;
			if (pendingSubmission)
			{
				if (AutoStoppedReason.Length != 0)
				{
					RecoveryResult = _probePending ? "probe-confirmed" : "manual-confirmed";
					LastRecoveryAtSeconds = nowSeconds;
				}
				_probePending = _combatTimeout = false;
				ConfirmedSubmissionCount++;
				LastStatusConfirmationAtSeconds = nowSeconds;
				LastOutcome = "gained";
				ConsecutiveStatusTimeouts = 0;
				SubmissionUncertain = false;
				AutoStoppedReason = string.Empty;
			}
			else
			{
				IndependentBuffGainCount++;
				LastIndependentBuffGainAtSeconds = nowSeconds;
				LastOutcome = "buff-observed";
			}
			transition = AutoSprintStatusTransition.Gained;
		}
		else if (!active && _sprintStatusActive)
		{
			LastLostAtSeconds = nowSeconds;
			LastOutcome = "lost";
			transition = AutoSprintStatusTransition.Lost;
		}
		_sprintStatusActive = active;
		return transition;
	}

	public bool ObserveActionEnvironment(double nowSeconds, bool available)
	{
		bool changed = available && !_actionEnvironmentAvailable;
		if (changed)
		{
			LastActionEnvironmentAvailableAtSeconds = nowSeconds;
		}
		_actionEnvironmentAvailable = available;
		return changed;
	}

	public bool ObserveActionReady(double nowSeconds, bool ready)
	{
		bool changed = ready && !_legacyActionReady;
		_legacyActionReady = ready;
		ObserveSkillReadiness(nowSeconds, ready);
		return changed;
	}

	public bool ObserveSkillReadiness(double nowSeconds, bool? ready)
	{
		AutoSprintSkillReadiness next = ready.HasValue
			? (ready.Value ? AutoSprintSkillReadiness.Ready : AutoSprintSkillReadiness.NotReady)
			: AutoSprintSkillReadiness.Unknown;
		bool changed = next != _skillReadiness;
		LastSkillReadinessSampledAtSeconds = nowSeconds;
		_skillReadiness = next;
		if (next == AutoSprintSkillReadiness.Unknown)
		{
			LastSkillReadinessUnknownAtSeconds = nowSeconds;
		}
		else
		{
			LastSkillReadinessKnownAtSeconds = nowSeconds;
			if (next == AutoSprintSkillReadiness.Ready && changed)
			{
				// This is the first observation of Ready, not proof of the real cooldown end.
				LastReadyAtSeconds = nowSeconds;
			}
		}
		return changed;
	}

	public bool ObserveActionQueue(double nowSeconds, bool queued)
	{
		bool cleared = !queued && _actionQueued;
		if (cleared)
		{
			LastActionQueueClearedAtSeconds = nowSeconds;
		}
		_actionQueued = queued;
		return cleared;
	}

	public bool ObserveAnimationLock(double nowSeconds, bool locked)
	{
		bool cleared = !locked && _animationLocked;
		if (cleared)
		{
			LastAnimationLockClearedAtSeconds = nowSeconds;
		}
		_animationLocked = locked;
		return cleared;
	}

	public bool ObservePriority(double nowSeconds, bool blocked)
	{
		bool newlyBlocked = blocked && !_priorityBlocked;
		if (newlyBlocked)
		{
			LastPriorityBlockedAtSeconds = nowSeconds;
		}
		_priorityBlocked = blocked;
		return newlyBlocked;
	}

	public bool RecordBlockedWithAutoStop(double nowSeconds, string normalReason)
	{
		string reason = (AutoStoppedReason.Length != 0) ? AutoStoppedReason : normalReason;
		return RecordBlocked(nowSeconds, reason);
	}

	public bool RecordBlocked(double nowSeconds, string reason)
	{
		if (string.Equals(LastBlockedReason, reason, StringComparison.Ordinal))
		{
			return false;
		}
		BlockedReasonChangeCount++;
		LastBlockedReason = reason;
		LastBlockedAtSeconds = nowSeconds;
		if (reason.Length != 0)
		{
			LastOutcome = "blocked:" + reason;
		}
		return true;
	}

	public bool IsRecentAttempt(double nowSeconds)
	{
		return nowSeconds - _lastAttemptAtSeconds < RecentAttemptSeconds;
	}

	public bool TryBeginAutoAttempt(double nowSeconds)
	{
		return TryBeginAutoAttempt(nowSeconds, actionReady: true);
	}

	public bool TryBeginAutoAttempt(double nowSeconds, bool actionReady)
	{
		if (AutoStoppedReason.Length != 0 || SubmissionUncertain || !actionReady || IsRecentAttempt(nowSeconds) || _confirmation.IsAwaiting)
		{
			return false;
		}
		return _attempts.TryBeginAttempt(nowSeconds);
	}

	public bool RefreshConfirmation(double nowSeconds, bool sprintStatusActive, out bool timedOut, bool paused = false)
	{
		return _confirmation.Refresh(nowSeconds, sprintStatusActive, out timedOut, paused);
	}

	public void RecordNativeUnavailable(double nowSeconds)
	{
		int failures = ConsecutiveNativeFailures + 1;
		CompleteAttempt(nowSeconds, false);
		ConsecutiveNativeFailures = failures;
		LastOutcome = "native-unavailable";
		if (failures >= 3 && AutoStoppedReason.Length == 0)
			AutoStoppedReason = "native-unavailable";
	}

	public void CompleteAttempt(double nowSeconds, bool success)
	{
		ConsecutiveNativeFailures = 0;
		_lastAttemptAtSeconds = nowSeconds;
		if (_probing)
		{
			_probePending = success;
			_probing = false;
			RecoveryResult = success ? "probe-pending" : "probe-rejected";
			LastRecoveryAtSeconds = nowSeconds;
		}
		if (success)
		{
			LastSubmissionAtSeconds = nowSeconds;
			LastOutcome = "submitted";
			_confirmation.ObserveSubmission(nowSeconds);
			_attempts.ObserveAcceptedSprint(nowSeconds);
		}
		else
		{
			LastOutcome = "rejected";
			_attempts.RecordFailure(nowSeconds);
		}
	}

	public void RecordStatusTimeout(double nowSeconds) => RecordStatusTimeout(nowSeconds, false);

	public void RecordStatusTimeout(double nowSeconds, bool inCombat)
	{
		if (_probePending)
		{
			_probePending = false;
			LastRecoveryAtSeconds = nowSeconds;
			RecoveryResult = "probe-timeout";
		}
		LastOutcome = "status-timeout";
		LastStatusTimeoutAtSeconds = nowSeconds;
		ConsecutiveStatusTimeouts++;
		_attempts.RecordFailure(nowSeconds);
		if (ConsecutiveStatusTimeouts >= MaxConsecutiveStatusTimeouts && !SubmissionUncertain)
		{
			if (ConsecutiveStatusTimeouts == MaxConsecutiveStatusTimeouts) _combatTimeout = inCombat;
			InterruptRecovery();
			AutoStoppedReason = "status-timeout-streak";
			LastOutcome = "auto-stopped:status-timeout-streak";
		}
	}

	public void MarkSubmissionUncertain(double nowSeconds, string reason)
	{
		if (_probing || _probePending)
		{
			RecoveryResult = "probe-uncertain";
			LastRecoveryAtSeconds = nowSeconds;
		}
		_probing = _probePending = _combatTimeout = false;
		InterruptRecovery();
		SubmissionUncertain = true;
		AutoStoppedReason = "submission-uncertain";
		LastOutcome = "submission-uncertain:" + reason;
		_attempts.RecordFailure(nowSeconds);
		_confirmation.Reset();
	}

	public void ResetSession()
	{
		ConsecutiveNativeFailures = 0;
		_combatTimeout = _recoveryUsed = _probing = _probePending = false;
		RecoveryResult = string.Empty;
		LastRecoveryAtSeconds = double.NegativeInfinity;
		InterruptRecovery();
		_lastAttemptAtSeconds = double.NegativeInfinity;
		LastSubmissionAtSeconds = double.NegativeInfinity;
		LastGainedAtSeconds = double.NegativeInfinity;
		LastLostAtSeconds = double.NegativeInfinity;
		LastReadyAtSeconds = double.NegativeInfinity;
		LastActionQueueClearedAtSeconds = double.NegativeInfinity;
		LastAnimationLockClearedAtSeconds = double.NegativeInfinity;
		LastActionEnvironmentAvailableAtSeconds = double.NegativeInfinity;
		LastSkillReadinessKnownAtSeconds = double.NegativeInfinity;
		LastSkillReadinessSampledAtSeconds = double.NegativeInfinity;
		LastSkillReadinessUnknownAtSeconds = double.NegativeInfinity;
		LastBuffObservationAtSeconds = double.NegativeInfinity;
		LastIndependentBuffGainAtSeconds = double.NegativeInfinity;
		LastStatusConfirmationAtSeconds = double.NegativeInfinity;
		LastStatusTimeoutAtSeconds = double.NegativeInfinity;
		LastPriorityBlockedAtSeconds = double.NegativeInfinity;
		LastBlockedAtSeconds = double.NegativeInfinity;
		LastBlockedReason = string.Empty;
		LastOutcome = string.Empty;
		ConsecutiveStatusTimeouts = 0;
		ConfirmedSubmissionCount = 0;
		IndependentBuffGainCount = 0;
		BlockedReasonChangeCount = 0;
		SubmissionUncertain = false;
		AutoStoppedReason = string.Empty;
		_sprintStatusActive = false;
		_actionEnvironmentAvailable = true;
		_legacyActionReady = true;
		_skillReadiness = AutoSprintSkillReadiness.Unknown;
		_actionQueued = false;
		_animationLocked = false;
		_priorityBlocked = false;
		_confirmation.Reset();
	}
}
