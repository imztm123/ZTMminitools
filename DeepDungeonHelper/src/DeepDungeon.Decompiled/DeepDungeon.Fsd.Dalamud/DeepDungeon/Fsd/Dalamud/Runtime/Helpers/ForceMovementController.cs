using System;
using System.Collections.Generic;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using DeepDungeon.Fsd.Dalamud.Actions;
using DeepDungeon.Fsd.Runtime;
using FFXIVClientStructs.FFXIV.Client.Game;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Helpers;

internal readonly record struct ForceMovementSafetySnapshot(
	bool LocalPlayerAvailable,
	bool LocalPlayerDead,
	bool MechanicMovementBlocked,
	bool MechanicActionsBlocked,
	bool Casting,
	bool Occupied,
	bool Transitioning,
	bool EncounterHoldMovement,
	bool FsdInteractionProtected = false,
	bool AnimationLocked = false,
	bool AnimationStateUnavailable = false,
	bool RecoveryDispatchedThisFrame = false,
	bool SafetyReadFailed = false);

internal sealed partial class ForceMovementController : IDisposable
{
	private static readonly object OwnershipLock = new object();

	private static ForceMovementController? _owner;

	private readonly FsdSettings _configuration;

	private readonly DeepDungeonScopeConsumer _scopeConsumer;

	private readonly DeepDungeonScopeService _scopeService;

	private readonly Func<EncounterPlanningSnapshot?>? _encounterSnapshotProvider;

	private readonly Func<bool>? _fsdInteractionProvider;

	private readonly Func<bool>? _recoveryDispatchedProvider;

	private readonly Func<ForceMovementSafetySnapshot> _safetyProvider;

	private readonly Func<IForceMovementHook> _hookFactory;

	private readonly Func<bool> _canApply;

	private readonly Dictionary<string, string> _lastLogKeys = new Dictionary<string, string>();

	private IForceMovementHook? _hook;

	private bool _ownsGlobal;

	private bool _superseded;

	private bool _disposed;

	private bool _scopeAllowed;

	private bool _safetyAllowed;

	private string? _unavailableReason;

	private string _lastState = string.Empty;

	private string _lastDetail = string.Empty;

	public bool IsUnavailable => _unavailableReason != null;

	public string? UnavailableReason => _unavailableReason;

	public bool IsReady => _hook != null && _hook.IsAvailable;

	public bool IsScopeAllowed => _scopeAllowed;

	public bool IsSafetyAllowed => _safetyAllowed;

	public bool IsOperationalOwner => _ownsGlobal && !_disposed && !_superseded;

	internal int LogCount { get; private set; }

	public ForceMovementController(FsdSettings configuration, DeepDungeonScopeService scopeService, Func<EncounterPlanningSnapshot?>? encounterSnapshotProvider = null, Func<ForceMovementSafetySnapshot>? safetyProvider = null, Func<IForceMovementHook>? hookFactory = null, Func<bool>? fsdInteractionProvider = null, Func<bool>? recoveryDispatchedProvider = null)
	{
		_configuration = configuration;
		_scopeService = scopeService;
		_encounterSnapshotProvider = encounterSnapshotProvider;
		_fsdInteractionProvider = fsdInteractionProvider;
		_recoveryDispatchedProvider = recoveryDispatchedProvider;
		_safetyProvider = safetyProvider == null
			? () => CaptureSafety(encounterSnapshotProvider, fsdInteractionProvider, recoveryDispatchedProvider)
			: () => ApplyInteractionProof(safetyProvider(), fsdInteractionProvider, recoveryDispatchedProvider);
		_scopeConsumer = scopeService.AcquireConsumer(nameof(ForceMovementController));
		_hookFactory = hookFactory ?? (() => new ForceMovementHook());
		_canApply = CanApply;
		lock (OwnershipLock)
		{
			if (_owner == null || _owner._disposed)
			{
				_owner = this;
				_ownsGlobal = true;
				RecordState("owner-acquired");
			}
			else
			{
				_superseded = true;
				RecordState("owner-superseded");
			}
		}
		RecordState("config-read", $"enabled={_configuration.UseForceMovement()}");
	}

	public void Update(in DeepDungeonStateSnapshot state)
	{
		if (_disposed || !EnsureOwnership())
        {
            ObserveForce(_disposed?"disposed":"not-owner","");
            return;
        }
        if (TwTrace.Enabled && IsUnavailable)
        {
            if (_configuration.UseForceMovement())
            {
                ObserveForce("unavailable",_unavailableReason!);
                return;
            }
            // Only an off/on cycle may retry a failed TW hook.
            _unavailableReason=null;
        }
        if (!_configuration.UseForceMovement() || (IsUnavailable && !_configuration.ActiveMovement().ForceMovementEnabled))
		{
			_scopeAllowed = false;
			_safetyAllowed = false;
			_hook?.SetPermission(null);
			RecordState("disabled");
			return;
		}
		if (_hook == null)
		{
			IForceMovementHook hook;
			try
			{
				hook = _hookFactory();
			}
			catch (Exception ex)
			{
				FailUnavailable(ex.GetType().Name + ": " + ex.Message);
				return;
			}
			if (TwTrace.Enabled)
            {
                try
                {
                    if (!hook.TryInitialize(out var twReason) || !hook.IsAvailable)
                    {
                        _hook=hook;
                        FailUnavailable(string.IsNullOrWhiteSpace(twReason)?"hook-not-enabled":twReason);
                        return;
                    }
                }
                catch(Exception ex)
                {
                    _hook=hook;
                    FailUnavailable(ex.GetType().Name);
                    return;
                }
            }
            else if (!hook.TryInitialize(out string failure))
            {
                hook.Dispose();
                FailUnavailable(failure);
                return;
            }
			_hook = hook;
			_unavailableReason = null;
			RecordState("initialized");
			RecordState("hook-ready", _hook.IsAvailable.ToString());
		}
		if (TwTrace.Enabled && !_hook.IsAvailable)
        {
            FailUnavailable("hook-no-longer-enabled");
            return;
        }
        bool scopeAllowed = _scopeConsumer.TryEvaluate(in state, out _, out string scopeReason);
		if (!scopeAllowed)
		{
			_scopeAllowed = false;
			_safetyAllowed = false;
			_hook.SetPermission(null);
			RecordState("scope-paused", scopeReason);
			return;
		}
		_scopeAllowed = true;
		_hook.SetPermission(_canApply);
		if (!TryCheckSafety(out string safetyReason, out _))
		{
			_safetyAllowed = false;
			RecordState("safety-paused", safetyReason);
			return;
		}
		_safetyAllowed = true;
		RecordState("scope-allowed");
	}

	private bool CanApply()
	{
		if (_disposed || _superseded || (TwTrace.Enabled && IsUnavailable) || (!_configuration.UseForceMovement() || (IsUnavailable && !_configuration.ActiveMovement().ForceMovementEnabled)))
		{
			return false;
		}
        if (!_scopeConsumer.TryEvaluateCurrent(out _, out var scope))
        {
            TraceCheck(false,scope);
            return false;
        }
        bool safe=TryCheckSafety(out var reason, out _);
        TraceCheck(safe,reason);
        return safe;
    }

    partial void TraceCheck(bool safe,string reason);

	private bool TryCheckSafety(out string reason, out ForceMovementSafetySnapshot snapshot)
	{
		snapshot = default(ForceMovementSafetySnapshot);
		try
		{
			snapshot = _safetyProvider();
		}
		catch
		{
			reason = "safety-read-failed";
			return false;
		}
		if (snapshot.SafetyReadFailed)
		{
			reason = "safety-read-failed";
			return false;
		}
		if (!snapshot.LocalPlayerAvailable)
		{
			reason = "local-player-unavailable";
			return false;
		}
		if (snapshot.LocalPlayerDead)
		{
			reason = "player-dead";
			return false;
		}
		if (snapshot.MechanicMovementBlocked)
		{
			reason = "mechanic-movement-blocked";
			return false;
		}
		if (snapshot.MechanicActionsBlocked)
		{
			reason = "mechanic-actions-blocked";
			return false;
		}
		if (snapshot.Casting)
		{
			reason = "casting";
			return false;
		}
		if (snapshot.Transitioning)
		{
			reason = "transitioning";
			return false;
		}
		if (snapshot.Occupied)
		{
			reason = "interaction-occupied";
			return false;
		}
		if (snapshot.FsdInteractionProtected)
		{
			reason = "fsd-interaction-protected";
			return false;
		}
		if (snapshot.RecoveryDispatchedThisFrame)
		{
			reason = "recovery-dispatched";
			return false;
		}
		if (snapshot.AnimationStateUnavailable)
		{
			reason = "animation-state-unavailable";
			return false;
		}
		if (snapshot.AnimationLocked)
		{
			reason = "animation-locked";
			return false;
		}
		if (snapshot.EncounterHoldMovement)
		{
			reason = "encounter-hold-movement";
			return false;
		}
		reason = string.Empty;
		return true;
	}

	private static ForceMovementSafetySnapshot ApplyInteractionProof(ForceMovementSafetySnapshot snapshot, Func<bool>? fsdInteractionProvider, Func<bool>? recoveryDispatchedProvider)
	{
		bool fsdInteractionProtected = snapshot.FsdInteractionProtected;
		bool recoveryDispatched = snapshot.RecoveryDispatchedThisFrame;
		try
		{
			if (fsdInteractionProvider != null)
			{
				fsdInteractionProtected |= fsdInteractionProvider();
			}
			if (recoveryDispatchedProvider != null)
			{
				recoveryDispatched |= recoveryDispatchedProvider();
			}
			return snapshot with
			{
				FsdInteractionProtected = fsdInteractionProtected,
				RecoveryDispatchedThisFrame = recoveryDispatched
			};
		}
		catch
		{
			return snapshot with { SafetyReadFailed = true };
		}
	}

	private unsafe static ForceMovementSafetySnapshot CaptureSafety(Func<EncounterPlanningSnapshot?>? encounterSnapshotProvider, Func<bool>? fsdInteractionProvider, Func<bool>? recoveryDispatchedProvider)
	{
		try
		{
			IPlayerCharacter? player = Service.LocalPlayer;
			bool conditionReadFailed = false;
			bool casting = false;
			bool occupied = false;
			bool transitioning = false;
			try
			{
				casting = Service.Condition[ConditionFlag.Casting];
				transitioning = Service.Condition[ConditionFlag.BetweenAreas]
					|| Service.Condition[ConditionFlag.BetweenAreas51]
					|| Service.Condition[ConditionFlag.WatchingCutscene78];
				occupied = Service.Condition[ConditionFlag.Occupied]
					|| Service.Condition[ConditionFlag.OccupiedInEvent]
					|| Service.Condition[ConditionFlag.OccupiedInQuestEvent]
					|| Service.Condition[ConditionFlag.Occupied33];
			}
			catch
			{
				conditionReadFailed = true;
			}
			bool holdMovement = false;
			bool fsdInteractionProtected = false;
			bool recoveryDispatched = false;
			bool animationLocked = false;
			bool animationStateUnavailable = false;
			ActionManager* actionManager = null;
			try
			{
				EncounterPlanningSnapshot? snapshot = encounterSnapshotProvider?.Invoke();
				holdMovement = snapshot?.Hints?.HoldMovement(DateTime.UtcNow) == true;
				fsdInteractionProtected = fsdInteractionProvider?.Invoke() == true;
				recoveryDispatched = recoveryDispatchedProvider?.Invoke() == true;
				actionManager = ActionManager.Instance();
				if (actionManager == null)
				{
					animationStateUnavailable = true;
				}
				else
				{
					animationLocked = actionManager->AnimationLock > 0.05f;
				}
			}
			catch
			{
				conditionReadFailed = true;
				animationStateUnavailable = true;
			}
			return new ForceMovementSafetySnapshot(
				LocalPlayerAvailable: player != null,
				LocalPlayerDead: player?.IsDead == true,
				MechanicMovementBlocked: MechanicExecutionState.MovementBlocked,
				MechanicActionsBlocked: MechanicExecutionState.ActionsBlocked,
				Casting: casting,
				Occupied: occupied,
				Transitioning: transitioning,
				EncounterHoldMovement: holdMovement,
				FsdInteractionProtected: fsdInteractionProtected,
				AnimationLocked: animationLocked,
				AnimationStateUnavailable: animationStateUnavailable,
				RecoveryDispatchedThisFrame: recoveryDispatched,
				SafetyReadFailed: conditionReadFailed);
		}
		catch
		{
			return new ForceMovementSafetySnapshot(
				LocalPlayerAvailable: false,
				LocalPlayerDead: false,
				MechanicMovementBlocked: false,
				MechanicActionsBlocked: false,
				Casting: false,
				Occupied: false,
				Transitioning: false,
				EncounterHoldMovement: false,
				SafetyReadFailed: true);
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
				return true;
			}
			return false;
		}
	}

	private void FailUnavailable(string reason)
	{
		_unavailableReason = reason;
        if (TwTrace.Enabled)
        {
            _scopeAllowed=_safetyAllowed=false;
            try { _hook?.SetPermission(null); } catch { }
            try { _hook?.Dispose(); } catch { }
            _hook=null;
            RecordState("unavailable",reason);
            return;
        }
		if (!_configuration.ActiveMovement().ForceMovementEnabled) return;
		_configuration.ActiveMovement().ForceMovementEnabled = false;
		try
		{
			_configuration.Save();
		}
		catch
		{
		}
		try
		{
			_hook?.Dispose();
		}
		catch
		{
		}
		_hook = null;
		_scopeAllowed = false;
		_safetyAllowed = false;
		RecordState("unavailable", reason);
	}

	partial void ObserveForce(string stage,string reason);

    private void RecordState(string state, string detail = "")
    {
        ObserveForce(state,detail);
		if (string.Equals(_lastState, state, StringComparison.Ordinal) && string.Equals(_lastDetail, detail, StringComparison.Ordinal))
		{
			return;
		}
		_lastState = state;
		_lastDetail = detail;
		string key = state + "|" + detail;
		if (_lastLogKeys.TryGetValue("state", out string? last) && string.Equals(last, key, StringComparison.Ordinal))
		{
			return;
		}
		_lastLogKeys["state"] = key;
		LogCount++;
		try
		{
			if (Service.Log != null)
			{
				Service.Log.Info(detail.Length == 0 ? "[ForceMovement] " + state : "[ForceMovement] " + state + " value=" + detail);
			}
		}
		catch
		{
		}
	}

	public void ReportException(Exception exception, string source)
	{
		if (_disposed)
		{
			return;
		}
		try
		{
			_hook?.SetPermission(null);
		}
		catch
		{
		}
		_scopeAllowed = false;
		_safetyAllowed = false;
		RecordState("runtime-exception", source + ":" + exception.GetType().Name);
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
		}
		try
		{
			_hook?.SetPermission(null);
		}
		catch
		{
		}
		try
		{
			_hook?.Dispose();
		}
		catch
		{
		}
		_hook = null;
		_scopeAllowed = false;
		_safetyAllowed = false;
		_scopeConsumer.Dispose();
		RecordState("disposed");
	}
}
