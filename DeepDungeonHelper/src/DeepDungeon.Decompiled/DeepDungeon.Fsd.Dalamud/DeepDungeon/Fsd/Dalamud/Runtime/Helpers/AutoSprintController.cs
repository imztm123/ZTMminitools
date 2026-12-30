using System;
using System.Collections.Generic;
using System.Diagnostics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Actions;
using DeepDungeon.Fsd.Dalamud.Encounter;
using DeepDungeon.Fsd.Runtime;
using FFXIVClientStructs.FFXIV.Client.Game;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Helpers;

internal sealed partial class AutoSprintController : IDisposable
{
	private const uint SprintActionId = 3u;

	private const uint SprintStatusId = 50u;
    private long _nextOrbitCancel;

    internal static bool ShouldCancelSprint(bool orbit, bool alive, bool active, long now, long next) =>
        orbit && alive && active && now >= next;

	private static readonly object OwnershipLock = new object();

	private static AutoSprintController? _owner;

	private readonly FsdSettings _configuration;

	private readonly EncounterMechanicHost? _host;

	private bool _ownsGlobal;

	private bool _superseded;

	private readonly AutoSprintTiming _timing = new AutoSprintTiming();

	private readonly AutoSprintConfirmationWindow _confirmation = new AutoSprintConfirmationWindow();

	private readonly DeepDungeonScopeService _scopeService;

	private readonly DeepDungeonScopeConsumer _scopeConsumer;

	private readonly bool _ownsScopeService;

	private readonly AutoSprintDispatchLedger _dispatch;

	private long _observedSessionGeneration;

	private long _nextFailureLogTimestamp;

	private bool _disposed;

	private bool _permanentlyDisabled;

	private bool _permanentFailureLogged;

	private readonly SprintAttemptGuard _attemptGuard = new();
	private bool _autoAttemptInProgress => _attemptGuard.InProgress;

	private string _lastScopeLogKey = string.Empty;

	private DeepDungeonStateSnapshot _lastScopeSnapshot;

	private readonly HashSet<uint> _activeSkipStatuses = new();

	private readonly AutoSprintSkipStatusTracker _skipStatusTracker = new AutoSprintSkipStatusTracker();

	private RecastDetail _autoCooldown;

	private int _autoCooldownGroup = -1;

	private bool _autoCooldownValid;

	private bool _manualInFlight;

	private long _manualCallId;

	private long _manualDirectCallId;

	private string? _manualDirectPostError;

	private RecastDetail _manualCooldown;

	private int _manualCooldownGroup = -1;

	private bool _manualCooldownValid;

	public AutoSprintController(FsdSettings configuration, EncounterMechanicHost? host, DeepDungeonScopeService? scopeService = null)
	{
		_configuration = configuration;
		_host = host;
		_scopeService = scopeService ?? new DeepDungeonScopeService(bindEvents: false);
		_ownsScopeService = scopeService == null;
		_scopeConsumer = _scopeService.AcquireConsumer(nameof(AutoSprintController), allowResultTravel: true);
		_observedSessionGeneration = _scopeService.SessionGeneration;
		_dispatch = new AutoSprintDispatchLedger(_timing.Attempts, _confirmation);
		lock (OwnershipLock)
		{
			if (_owner == null || _owner._disposed)
			{
				_owner = this;
				_ownsGlobal = true;
			}
			else
			{
				_superseded = true;
			}
		}
		if (_ownsGlobal)
		{
			_host?.SetSprintUseHooks(this, OnPrepareSprintUse, OnSprintUseCompleted, IsSprintUseDirect);
		}
        Stage("not-attempted",null);
	}

	internal bool IsOperationalOwner => _ownsGlobal && !_disposed && !_superseded;

	internal int ScopeConsumerCount => _scopeService.ConsumerCount;

	internal bool HasPendingConfirmationForTests => _dispatch.ConfirmationPending;

	internal int ConfirmedSubmissionCountForTests => _dispatch.ConfirmedSubmissionCount;

	internal int IndependentBuffGainCountForTests => _dispatch.IndependentBuffGainCount;

	internal void SeedPendingConfirmationForTests(double nowSeconds)
	{
		_dispatch.CompleteAttempt(nowSeconds, success: true);
	}

	internal void ObserveSprintStatusForTests(double nowSeconds, bool active)
	{
		_dispatch.ObserveSprintStatus(nowSeconds, active);
	}

	internal void ObserveSessionGenerationForTests(long timestamp)
	{
		ObserveSessionGeneration(timestamp);
	}

	partial void TraceSprint(string stage,HashSet<uint> blocked);
    partial void SampleSprint(uint? actionStatus);
    partial void TraceSprintResult(string step,bool manual,string problem);
    partial void TraceRecast(int group,RecastDetail? before,RecastDetail? after,string error);
    internal bool AutoUnavailable=>_permanentlyDisabled || _dispatch.AutoStoppedReason.Length!=0;

    public unsafe void Update(in DeepDungeonStateSnapshot state, bool priorityOperationActive, bool suppressAutomatic = false)
	{
		if (_autoAttemptInProgress) return;
		_frame = default;
		_exceptionType = null;
		if (_disposed || _permanentlyDisabled || !EnsureOwnership())
        {
            Stage(_disposed?"disposed":_permanentlyDisabled?"disabled-by-error":"not-owner",null);
			return;
		}
		if (!Service.Framework.IsInFrameworkUpdateThread)
		{
			return;
		}
		long timestamp = Stopwatch.GetTimestamp();
		ObserveSessionGeneration(timestamp);
		// Orbit may start with manual Sprint or while the last auto-cast is in flight.
        if (suppressAutomatic)
        {
            Stage("orbit-suspended",null);
            // An intentional removal must not become a confirmation timeout.
            _confirmation.Reset();
            ResetContext(timestamp);
            if (Service.LocalPlayer is { Address: not 0 } player &&
                ShouldCancelSprint(suppressAutomatic, !player.IsDead && player.CurrentHp > 0,
                    HasSprintStatus(player), timestamp, _nextOrbitCancel))
            {
                _nextOrbitCancel = timestamp + Stopwatch.Frequency;
                TraceSprintResult("orbit-remove-request",false,null);
                StatusManager.ExecuteStatusOff(SprintStatusId);
            }
            return;
        }
        _nextOrbitCancel = 0;
        if (!_configuration.ActiveMovement().AutoSprint)
        {
            Stage("off",null);
            ResetContext(timestamp);
			return;
		}
		if (!_scopeConsumer.TryEvaluate(in state, out DeepDungeonStateSnapshot _, out string scopeReason))
		{
			Stage(scopeReason,null);
            ReportScope(allowed: false, in state, scopeReason);
			ResetContext(timestamp);
			return;
		}
		ReportScope(allowed: true, in state, string.Empty);
		IPlayerCharacter? localPlayer = Service.LocalPlayer;
		if (localPlayer == null || localPlayer.Address == 0)
        {
            Stage("player-unavailable",null);
            ResetContext(timestamp);
			return;
		}
		double nowSeconds = SecondsSinceOrigin(timestamp);
		if (_timing.BeginFrame(nowSeconds, state.DungeonId, state.Floor))
		{
			_dispatch.ResetSession();
		}
		bool playerDead = localPlayer.IsDead || localPlayer.CurrentHp == 0;
		bool inCombat = Service.Condition[ConditionFlag.InCombat];
		ActionManager* actionManager = ActionManager.Instance();
		bool zoneBlocked = IsZoneBlocked();
		bool actionQueued = actionManager != null && actionManager->ActionQueued;
		bool animationLocked = actionManager != null && actionManager->AnimationLock > 0.05f;
		bool actionEnvironmentAvailable = actionManager != null
			&& !actionQueued
			&& !animationLocked;
		bool? skillReady = null;
        SampleSprint(null);
		if (actionManager != null)
		{
			try
			{
				uint status = actionManager->GetActionStatus(ActionType.Action, SprintActionId, 3758096384uL, checkRecastActive: true, checkCastingActive: true, null);
				skillReady = status == 0;
                SampleSprint(status);
			}
			catch
			{
				skillReady = null;
			}
		}
		bool gaze = _host?.GazeTurn != null;
		bool mechanic = MechanicActionGate.Blocked(MechanicExecutionState.ActionsBlocked || MechanicExecutionState.MovementBlocked,
			gaze, ActionType.Action, SprintActionId, _host?.WaitingForSerenity == true);
		bool casting = localPlayer.IsCasting || Service.Condition[ConditionFlag.Casting] || Service.Condition[ConditionFlag.Casting87];
		bool nativeActionBlocked = actionManager == null || mechanic || casting
			|| IsActionBlocked()
			|| !actionEnvironmentAvailable
			|| _dispatch.IsRecentAttempt(nowSeconds);
		bool sprintStatusActive = false;
		bool hasBlockingStatus = false;
		var custom = _configuration.ActiveMovement().AutoSprintCustomSkipStatusIds;
		var activeSkipStatuses = _activeSkipStatuses;
		activeSkipStatuses.Clear();
		foreach (var status in localPlayer.StatusList)
		{
			if (status.StatusId == SprintStatusId)
			{
				sprintStatusActive = true;
			}
			if (AutoSprintSkipStatuses.IsDefaultStatus(status.StatusId) || status.StatusId != 0 && custom.Contains(status.StatusId))
			{
				hasBlockingStatus = true;
				activeSkipStatuses.Add(status.StatusId);
			}
		}
		_frame = new(inCombat, playerDead, zoneBlocked, casting, actionQueued, animationLocked, mechanic,
			gaze, actionEnvironmentAvailable, sprintStatusActive, skillReady, activeSkipStatuses);
		LogSkipStatusChange(activeSkipStatuses);
		if (_dispatch.ObserveActionQueue(nowSeconds, actionQueued))
		{
			ReportScheduler("action-queue-cleared");
		}
		if (_dispatch.ObserveAnimationLock(nowSeconds, animationLocked))
		{
			ReportScheduler("animation-lock-cleared");
		}
		if (_dispatch.ObserveActionEnvironment(nowSeconds, actionEnvironmentAvailable))
		{
			ReportScheduler("action-environment-available");
		}
		if (_dispatch.ObserveSkillReadiness(nowSeconds, skillReady))
		{
			ReportScheduler(skillReady.HasValue ? (skillReady.Value ? "skill-ready" : "skill-not-ready") : "skill-readiness-unknown");
		}
		if (_dispatch.ObservePriority(nowSeconds, priorityOperationActive))
		{
			ReportScheduler("priority-blocked");
		}
		AutoSprintStatusTransition statusTransition = _dispatch.ObserveSprintStatus(nowSeconds, sprintStatusActive);
		if (statusTransition != AutoSprintStatusTransition.None)
		{
			TraceSprintResult(statusTransition==AutoSprintStatusTransition.Gained ?
                (_dispatch.ConfirmationPending?"status-confirmed":"independent-gain"):"status-lost",false,null);
            ReportScheduler(statusTransition == AutoSprintStatusTransition.Gained ? "status-gained" : "status-lost");
		}
		_timing.ObserveSprintStatus(nowSeconds, sprintStatusActive);
		bool sprintConfirmationPending = _dispatch.RefreshConfirmation(nowSeconds, sprintStatusActive, out bool confirmationTimedOut, paused: hasBlockingStatus && !sprintStatusActive);
		if (confirmationTimedOut)
		{
			_dispatch.RecordStatusTimeout(nowSeconds, inCombat);
            TraceSprintResult("status-timeout",false,_dispatch.AutoStoppedReason);
			ReportScheduler("status-timeout");
			ReportFailure("status-unconfirmed", "sprint status was not observed within 3.0s");
		}
		string blockedReason = GetBlockedReason(priorityOperationActive, zoneBlocked, actionQueued, animationLocked, actionEnvironmentAvailable, sprintConfirmationPending, hasBlockingStatus);
		if (_dispatch.RecordBlockedWithAutoStop(nowSeconds, blockedReason))
		{
			ReportScheduler("blocked:" + _dispatch.LastBlockedReason);
		}
		bool actionBlocked = nativeActionBlocked || sprintConfirmationPending || hasBlockingStatus;
		_timing.ObserveBlocked(nowSeconds, zoneBlocked, actionBlocked);
		AutoSprintSnapshot snapshot = new AutoSprintSnapshot(
			Enabled: _configuration.ActiveMovement().AutoSprint,
			InDeepDungeon: state.IsInDeepDungeonTerritory && state.IsInDuty,
			PlayerAvailable: true,
			PlayerDead: playerDead,
			ZoneBlocked: zoneBlocked,
			ActionBlocked: actionBlocked,
			HasSprintBlockingStatus: hasBlockingStatus,
			PriorityOperationActive: priorityOperationActive,
			SecondsSinceZoneUnblocked: _timing.ZoneUnblockedSeconds(nowSeconds),
			SecondsSinceActionUnblocked: _timing.ActionUnblockedSeconds(nowSeconds));
		bool allowed = AutoSprintPolicy.ShouldSprint(in snapshot) && !_manualInFlight;
		if (_dispatch.AutoStoppedReason.Length != 0)
		{
			if (!_dispatch.TryBeginTimeoutRecovery(nowSeconds, inCombat, allowed && !gaze))
			{
				Stage(_dispatch.AutoStoppedReason, activeSkipStatuses);
				return;
			}
			// Dispatch with the same exception guard and action gates as an ordinary attempt.
		}
		else if (!allowed)
		{
			Stage(playerDead ? "dead" : sprintStatusActive ? "already-active" : hasBlockingStatus ? "skip-status" :
				blockedReason.Length > 0 ? blockedReason : mechanic ? "mechanic" :
				casting ? "casting" : _manualInFlight ? "manual" : nativeActionBlocked ? "action-blocked" : "safety-delay",
				activeSkipStatuses);
			return;
		}
		else if (!_dispatch.TryBeginAutoAttempt(nowSeconds, actionEnvironmentAvailable))
		{
			Stage("attempt-gate",activeSkipStatuses);
			return;
		}

		try
		{
			_attemptGuard.Run(_dispatch, nowSeconds, DispatchAutomatic);
		}
		catch (Exception ex)
		{
			if (_autoCooldownValid) RestoreCooldown(_autoCooldown, _autoCooldownGroup);
			if (ex is MissingMethodException or TypeLoadException or EntryPointNotFoundException)
				DisablePermanently("native-api-missing: " + ex.GetType().Name);
			_stage = "attempt-error";
			ReportException(ex, "automatic-attempt");
		}
		finally
		{
			_autoCooldownValid = false;
			_autoCooldownGroup = -1;
		}
	}

	private void DispatchAutomatic(double nowSeconds)
	{
		if (_dispatch.RecoveryResult == "probe-started") TraceSprintResult("timeout-recovery-probe",false,null);
		TraceSprintResult("attempt",false,null);
		Stage("attempt",_frame.Skips);
		var player = Service.LocalPlayer;
		if (player == null || player.Address == 0 || player.IsDead)
		{
			_dispatch.CompleteAttempt(nowSeconds, false);
			_attemptGuard.Accounted();
			Stage("player-unavailable",null);
			return;
		}
		_attemptGuard.EnterCall();
		var result = SprintPacketSender.SendSprintAction(player, out string failure);
		if (result is SprintPacketDispatchResult.NotSent or SprintPacketDispatchResult.Unavailable)
			_attemptGuard.NotSent();
		SprintPacketSender.ObserveDispatch(result, failure, true);
		if (result is SprintPacketDispatchResult.Sent or SprintPacketDispatchResult.SentWithLocalError)
		{
			FinishAutoAttempt(true, nowSeconds, true, result == SprintPacketDispatchResult.SentWithLocalError ? failure : null);
			return;
		}
		if (result is not (SprintPacketDispatchResult.NotSent or SprintPacketDispatchResult.Unavailable))
		{
			_dispatch.MarkSubmissionUncertain(nowSeconds,"unexpected-result");
			_attemptGuard.Accounted();
			return;
		}
		ReportFailure("sprint-packet", failure);
		if (!TryCaptureAndClearCooldown(out var cooldown, out int group, out string error))
		{
			_dispatch.RecordNativeUnavailable(nowSeconds);
			_attemptGuard.Accounted();
			_stage = "native-unavailable";
			TraceRecast(group,null,null,error);
			TraceSprintResult("native-unavailable",false,error);
			ReportFailure("cooldown-clear", error);
			return;
		}
		_autoCooldown = cooldown;
		_autoCooldownGroup = group;
		_autoCooldownValid = true;
		_attemptGuard.EnterCall();
		bool accepted = FsdActionExecutor.TryUseAction(ActionType.Action, SprintActionId, 3758096384uL, requireReady: true);
		if (!accepted) _attemptGuard.NotSent();
		FinishAutoAttempt(accepted, nowSeconds, false);
	}

	public void ReportException(Exception exception, string source)
	{
		if (source is "update" or "automatic-attempt")
		{
			_exceptionType = exception.GetType().Name;
			_stage = "attempt-error";
			_dispatch.InterruptRecovery();
			if (!_disposed && !_permanentlyDisabled && exception is (MissingMethodException or TypeLoadException or EntryPointNotFoundException))
				DisablePermanently("native-api-missing: " + exception.GetType().Name);
		}
		if (_disposed)
		{
			return;
		}
		long timestamp = Stopwatch.GetTimestamp();
		if (timestamp < _nextFailureLogTimestamp)
		{
			return;
		}
		_nextFailureLogTimestamp = timestamp + (long)(Stopwatch.Frequency * 5.0);
		TraceSprintResult("exception",false,exception.GetType().Name);
        Service.Log.Warning($"[AutoSprint] {source} error: {exception.GetType().Name}: {exception.Message}");
	}

	public void Dispose()
	{
		if (_disposed)
		{
			return;
		}
		_disposed = true;
		if (_ownsGlobal)
		{
			lock (OwnershipLock)
			{
				if (ReferenceEquals(_owner, this))
				{
					_owner = null;
				}
			}
			_host?.ClearSprintUseHooks(this);
		}
		if (_superseded)
		{
			_scopeConsumer.Dispose();
			if (_ownsScopeService)
			{
				_scopeService.Dispose();
			}
			return;
		}
		if (_manualInFlight && _manualCooldownValid)
		{
			RestoreCooldown(_manualCooldown, _manualCooldownGroup);
		}
		_manualInFlight = false;
		_manualCallId = 0L;
		_manualDirectCallId = 0L;
		_manualDirectPostError = null;
		_manualCooldownValid = false;
		_manualCooldownGroup = -1;
		if (_autoCooldownValid)
		{
			RestoreCooldown(_autoCooldown, _autoCooldownGroup);
		}
		_autoCooldownValid = false;
		_autoCooldownGroup = -1;
		_timing.Attempts.Reset();
		_dispatch.ResetSession();
		_scopeConsumer.Dispose();
		if (_ownsScopeService)
		{
			_scopeService.Dispose();
		}
	}

	private bool EnsureOwnership()
	{
		if (_ownsGlobal && !_disposed)
		{
			return true;
		}
		lock (OwnershipLock)
		{
			if (_owner == null || _owner._disposed)
			{
				_owner = this;
				_ownsGlobal = true;
				_superseded = false;
				_host?.SetSprintUseHooks(this, OnPrepareSprintUse, OnSprintUseCompleted, IsSprintUseDirect);
				return true;
			}
			return false;
		}
	}

	private bool OnPrepareSprintUse(ActionType actionType, uint actionId, ulong targetId, long callId)
	{
		if (_disposed || _permanentlyDisabled || _superseded)
		{
			return false;
		}
		if (!Service.Framework.IsInFrameworkUpdateThread)
		{
			return false;
		}
		if (_autoAttemptInProgress)
		{
			return true;
		}
		if (!_configuration.ActiveMovement().AutoSprint || !IsSprintAction(actionType, actionId))
		{
			return false;
		}
		if (!_scopeConsumer.TryAuthorizeManual(out DeepDungeonStateSnapshot liveSnapshot, out string scopeReason))
		{
			ReportScope(allowed: false, in liveSnapshot, scopeReason);
			return false;
		}
		ReportScope(allowed: true, in liveSnapshot, string.Empty);
		ObserveSessionGeneration(Stopwatch.GetTimestamp());
		if (_manualInFlight || !CanPrepareManual())
		{
			return false;
		}
		try
		{
			IPlayerCharacter? packetPlayer = Service.LocalPlayer;
			string packetFailure = "player-unavailable";
			SprintPacketDispatchResult packetResult = (packetPlayer == null)
				? SprintPacketDispatchResult.NotSent
				: SprintPacketSender.SendSprintAction(packetPlayer, out packetFailure);
        if(packetPlayer!=null)SprintPacketSender.ObserveDispatch(packetResult,packetFailure,_autoAttemptInProgress);
			if (packetResult == SprintPacketDispatchResult.Sent || packetResult == SprintPacketDispatchResult.SentWithLocalError)
			{
				_manualCooldownValid = false;
				_manualCooldownGroup = -1;
				_manualDirectCallId = callId;
				_manualDirectPostError = packetResult == SprintPacketDispatchResult.SentWithLocalError ? packetFailure : null;
				_manualInFlight = true;
				_manualCallId = callId;
				return true;
			}
			if (packetResult == SprintPacketDispatchResult.NotSent || packetResult == SprintPacketDispatchResult.Unavailable)
			{
				ReportFailure("sprint-packet", packetFailure);
			}
			if (!TryCaptureAndClearCooldown(out RecastDetail cooldown, out int group, out string failure))
			{
				ReportFailure("cooldown-clear", failure);
				return false;
			}
			_manualCooldown = cooldown;
			_manualCooldownGroup = group;
			_manualCooldownValid = true;
			_manualInFlight = true;
			_manualCallId = callId;
			return true;
		}
		catch (Exception ex)
		{
			if (_manualCooldownValid)
			{
				RestoreCooldown(_manualCooldown, _manualCooldownGroup);
			}
			_manualInFlight = false;
			_manualCallId = 0L;
			_manualDirectCallId = 0L;
			_manualDirectPostError = null;
			_manualCooldownValid = false;
			_manualCooldownGroup = -1;
			ReportException(ex, "prepare-manual");
			return false;
		}
	}

	private void ObserveSessionGeneration(long timestamp)
	{
		if (_observedSessionGeneration == _scopeService.SessionGeneration)
		{
			return;
		}
		_observedSessionGeneration = _scopeService.SessionGeneration;
		_dispatch.ResetSession();
		_timing.ResetContext(SecondsSinceOrigin(timestamp));
	}

	private bool IsSprintUseDirect(long callId)
	{
		return _manualInFlight && _manualCallId == callId && _manualDirectCallId == callId;
	}

	private void OnSprintUseCompleted(ActionType actionType, uint actionId, long callId, bool result, bool exceptional, string? error)
	{
		if (_disposed || _superseded || !IsSprintAction(actionType, actionId) || !Service.Framework.IsInFrameworkUpdateThread)
		{
			return;
		}
		if (_autoAttemptInProgress)
		{
			return;
		}
		if (!_manualInFlight || callId != _manualCallId)
		{
			return;
		}
		string? directPostError = _manualDirectPostError;
		FinishManualAttempt(result, exceptional, error, IsSprintUseDirect(callId), directPostError);
	}

	private void FinishAutoAttempt(bool success, double nowSeconds, bool direct, string? directPostError = null)
	{
		if (!success && _autoCooldownValid) RestoreCooldown(_autoCooldown, _autoCooldownGroup);
		_autoCooldownValid = false;
		_dispatch.CompleteAttempt(nowSeconds, success);
		if (success && directPostError != null)
			_dispatch.MarkSubmissionUncertain(nowSeconds, "post-send:" + directPostError);
		_attemptGuard.Accounted();
		_stage = success ? "submitted" : "rejected";
		if (success)
		{
			Service.Log.Debug($"[AutoSprint] {(direct ? "sprint-submitted" : "sprint-accepted")} source=auto statusPending=true");
			ReportScheduler("submitted-auto");
			TraceSprintResult("submitted",false,directPostError);
		}
		else
		{
			ReportScheduler("rejected");
			TraceSprintResult("rejected",false,null);
			ReportFailure("native-rejected", "native action was rejected or not ready");
		}
	}

	private void FinishManualAttempt(bool result, bool exceptional, string? error, bool direct, string? directPostError)
	{
		long timestamp = Stopwatch.GetTimestamp();
		double nowSeconds = SecondsSinceOrigin(timestamp);
		RecastDetail snapshot = _manualCooldown;
		int group = _manualCooldownGroup;
		try
		{
			bool success = result && !exceptional;
			if (!success)
			{
				RestoreCooldown(snapshot, group);
			}
			_dispatch.CompleteAttempt(nowSeconds, success);
			if (success && directPostError != null)
			{
				_dispatch.MarkSubmissionUncertain(nowSeconds, "post-send:" + directPostError);
			}
			if (success)
			{
				Service.Log.Debug($"[AutoSprint] {(direct ? "sprint-submitted" : "sprint-accepted")} source=manual statusPending=true");
				ReportScheduler("submitted-manual");
                TraceSprintResult("submitted",true,directPostError);
			}
			else if (exceptional)
			{
				ReportScheduler("exception");
				ReportFailure("manual-exception", error ?? "native call threw");
			}
			else
			{
				ReportScheduler("rejected");
				ReportFailure("manual-rejected", "native action was rejected or not ready");
			}
		}
		catch (Exception ex)
		{
			if (direct)
			{
				try
				{
					_dispatch.MarkSubmissionUncertain(nowSeconds, "post-submit:" + ex.GetType().Name);
				}
				catch
				{
				}
			}
			throw;
		}
		finally
		{
			_manualInFlight = false;
			_manualCallId = 0L;
			_manualDirectCallId = 0L;
			_manualDirectPostError = null;
			_manualCooldownValid = false;
			_manualCooldownGroup = -1;
		}
	}

	private unsafe bool CanPrepareManual()
	{
		if (MechanicExecutionState.ActionsBlocked || MechanicExecutionState.MovementBlocked)
		{
			return false;
		}
		if (IsZoneBlocked() || IsActionBlocked())
		{
			return false;
		}
		if (_dispatch.ConfirmationPending)
		{
			return false;
		}
		ActionManager* actionManager = ActionManager.Instance();
		if (actionManager == null || actionManager->ActionQueued || actionManager->AnimationLock > 0.05f)
		{
			return false;
		}
		IPlayerCharacter? localPlayer = Service.LocalPlayer;
		if (localPlayer == null || localPlayer.Address == 0 || localPlayer.IsDead)
		{
			return false;
		}
		return !HasSprintStatus(localPlayer);
	}

	private static bool IsSprintAction(ActionType actionType, uint actionId)
	{
		return (actionType == ActionType.Action && actionId == SprintActionId)
			|| (actionType == ActionType.GeneralAction && actionId == 4u);
	}

	private static bool HasSprintStatus(IPlayerCharacter localPlayer)
	{
		foreach (var status in localPlayer.StatusList)
		{
			if (status.StatusId == SprintStatusId)
			{
				return true;
			}
		}
		return false;
	}

	private unsafe bool TryCaptureAndClearCooldown(out RecastDetail snapshot, out int group, out string failure)
	{
		snapshot = default(RecastDetail);
		group = -1;
		failure = string.Empty;
		ActionManager* manager = ActionManager.Instance();
		if (manager == null)
		{
			failure = "action-manager-unavailable";
			return false;
		}
		bool snapshotCaptured = false;
		try
		{
			group = manager->GetRecastGroup((int)ActionType.Action, SprintActionId);
			if (group < 0)
			{
				group = manager->GetRecastGroup((int)ActionType.GeneralAction, 4u);
			}
			if (group < 0)
			{
				failure = "sprint-recast-group-unavailable";
				return false;
			}
			RecastDetail* detail = manager->GetRecastGroupDetail(group);
			if (detail == null)
			{
				failure = "sprint-recast-detail-unavailable";
				return false;
			}
			snapshot = *detail;
			snapshotCaptured = true;
			// API13 has no ActionManager.SetCooldown entry point; clear the recast detail directly below.
			detail->IsActive = false;
			detail->Elapsed = 0f;
			detail->Total = 0f;
            TraceRecast(group,snapshot,*detail,null);
			return true;
		}
		catch (Exception ex)
		{
			failure = ex.GetType().Name + ": " + ex.Message;
			if (snapshotCaptured && group >= 0)
			{
				try
				{
					RecastDetail* detail = manager->GetRecastGroupDetail(group);
					if (detail != null)
					{
						*detail = snapshot;
					}
				}
				catch
				{
				}
			}
			return false;
		}
	}

	private static unsafe void RestoreCooldown(RecastDetail snapshot, int group)
	{
		if (group < 0)
		{
			return;
		}
		try
		{
			ActionManager* manager = ActionManager.Instance();
			if (manager == null)
			{
				return;
			}
			RecastDetail* detail = manager->GetRecastGroupDetail(group);
			if (detail != null)
			{
				*detail = snapshot;
			}
		}
		catch
		{
		}
	}

	internal void InvalidateScope(string reason)
	{
		_scopeService.Invalidate(reason);
		long timestamp = Stopwatch.GetTimestamp();
		_timing.ResetContext(SecondsSinceOrigin(timestamp));
		ReportScope(allowed: false, in _lastScopeSnapshot, "invalidated:" + reason);
	}

	private void ReportScope(bool allowed, in DeepDungeonStateSnapshot snapshot, string reason)
	{
		string key = $"{allowed}|{reason}|{snapshot.DungeonId}|{snapshot.Floor}|{snapshot.FloorKind}|{snapshot.Revision}";
		if (string.Equals(_lastScopeLogKey, key, StringComparison.Ordinal))
		{
			return;
		}
		_lastScopeLogKey = key;
		_lastScopeSnapshot = snapshot;
		Service.Log.Info($"[AutoSprint] scope={(allowed ? "allowed" : "paused")} reason={(allowed ? "allowed" : reason)} dungeon={snapshot.DungeonId} floor={snapshot.Floor} kind={snapshot.FloorKind} revision={snapshot.Revision}");
	}

	private void ResetContext(long timestamp)
	{
		_dispatch.InterruptRecovery();
		_timing.ResetContext(SecondsSinceOrigin(timestamp));
	}

	private static double SecondsSinceOrigin(long timestamp)
	{
		return (double)timestamp / (double)Stopwatch.Frequency;
	}

	private static bool IsZoneBlocked()
	{
		return Service.Condition[ConditionFlag.Occupied33]
			|| Service.Condition[ConditionFlag.OccupiedInCutSceneEvent]
			|| Service.Condition[ConditionFlag.BetweenAreas]
			|| Service.Condition[ConditionFlag.BetweenAreas51]
			|| Service.Condition[ConditionFlag.WatchingCutscene78];
	}

	private static bool IsActionBlocked()
	{
		return Service.Condition[ConditionFlag.Unconscious]
			|| Service.Condition[ConditionFlag.Mounted]
			|| Service.Condition[ConditionFlag.Occupied]
			|| Service.Condition[ConditionFlag.Casting]
			|| Service.Condition[ConditionFlag.OccupiedInEvent]
			|| Service.Condition[ConditionFlag.OccupiedInQuestEvent];
	}

	private void LogSkipStatusChange(HashSet<uint> active)
	{
		AutoSprintSkipStatusChanges changes = _skipStatusTracker.Update(active);
		foreach (uint statusId in changes.Added)
		{
			Service.Log.Debug($"[AutoSprint] blocked=status id={statusId}");
		}
		if (changes.Cleared)
		{
			Service.Log.Debug("[AutoSprint] unblocked=status-cleared");
		}
	}

	private static string GetBlockedReason(bool priorityOperationActive, bool zoneBlocked, bool actionQueued, bool animationLocked, bool actionEnvironmentAvailable, bool confirmationPending, bool hasBlockingStatus)
	{
		if (priorityOperationActive)
		{
			return "priority";
		}
		if (zoneBlocked)
		{
			return "zone";
		}
		if (actionQueued)
		{
			return "action-queue";
		}
		if (animationLocked)
		{
			return "animation-lock";
		}
		if (!actionEnvironmentAvailable)
		{
			return "action-environment";
		}
		if (confirmationPending)
		{
			return "status-confirmation";
		}
		if (hasBlockingStatus)
		{
			return "sprint-status";
		}
		return string.Empty;
	}

	private void ReportScheduler(string eventName)
	{
		Service.Log.Debug($"[AutoSprint] scheduler event={eventName} submission={FormatSchedulerTime(_dispatch.LastSubmissionAtSeconds)} gained={FormatSchedulerTime(_dispatch.LastGainedAtSeconds)} lost={FormatSchedulerTime(_dispatch.LastLostAtSeconds)} environment={_dispatch.ActionEnvironmentAvailable}/{FormatSchedulerTime(_dispatch.LastActionEnvironmentAvailableAtSeconds)} skill={_dispatch.SkillReadiness}/{FormatSchedulerTime(_dispatch.LastReadyAtSeconds)} focusKnown={FormatSchedulerTime(_dispatch.LastSkillReadinessKnownAtSeconds)} focusSampled={FormatSchedulerTime(_dispatch.LastSkillReadinessSampledAtSeconds)} focusUnknown={FormatSchedulerTime(_dispatch.LastSkillReadinessUnknownAtSeconds)} queueCleared={FormatSchedulerTime(_dispatch.LastActionQueueClearedAtSeconds)} animationCleared={FormatSchedulerTime(_dispatch.LastAnimationLockClearedAtSeconds)} statusConfirmed={FormatSchedulerTime(_dispatch.LastStatusConfirmationAtSeconds)} priorityBlocked={FormatSchedulerTime(_dispatch.LastPriorityBlockedAtSeconds)} blocked={_dispatch.LastBlockedReason} outcome={_dispatch.LastOutcome} confirmed={_dispatch.ConfirmedSubmissionCount} independent={_dispatch.IndependentBuffGainCount} timeouts={_dispatch.ConsecutiveStatusTimeouts} stop={_dispatch.AutoStoppedReason}");
	}

	private static string FormatSchedulerTime(double seconds)
	{
		return double.IsNegativeInfinity(seconds) ? "none" : seconds.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture);
	}

	private void ReportFailure(string source, string reason)
	{
		long timestamp = Stopwatch.GetTimestamp();
		if (timestamp < _nextFailureLogTimestamp)
		{
			return;
		}
		_nextFailureLogTimestamp = timestamp + (long)(Stopwatch.Frequency * 5.0);
		Service.Log.Debug($"[AutoSprint] {source}: {reason}");
	}

	private void DisablePermanently(string reason)
	{
		_permanentlyDisabled = true;
        TraceSprintResult("permanently-disabled",false,reason);
		if (_permanentFailureLogged)
		{
			return;
		}
		_permanentFailureLogged = true;
		Service.Log.Warning("[AutoSprint] disabled permanently: " + reason);
	}
}
