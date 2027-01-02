// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-23.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
#nullable disable warnings
using System;
using System.Numerics;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Coord;

internal enum ChestSprintStage { None, Approach, Reapproach, Interrupted, Preparing, WaitingReply, Capacity, Adjusting }

internal sealed class OpenChestOp : FloorOperation
{
	private const int OpPriority = 10;

	private const float MissingDistanceLimit = 10f;

	private const float NearChestThreshold = 0.45f;

	private const float NearChestFallbackRadius = 0.35f;

	private const float NearbyStandMinDistance = 0.4f;

	private const float NearbyStandMaxDistance = 0.5f;

	private const float FallbackTimeoutSeconds = 3f;

	private const float FallbackDisplacementThreshold = 0.15f;

	private const float PostFallbackVerifyTimeoutSeconds = 0.8f;

	private const double OrdinaryOffsetSearchTimeoutSeconds = 2.0;

	private const float OrdinaryOffsetSearchProgressResetDistance = 0.25f;

	private enum RecoveryPhase
	{
		Normal,
		FallbackMoving,
		PostFallbackVerify,
		DirectInteract,
		Exhausted
	}

	private readonly ChestInteractionTarget _waypoint;

	private readonly ChestInteractionAttempt _attempt;

	private readonly HoardChestRetryEntry? _hoardChest;

	private readonly Func<bool>? _hoardMode;

	private readonly Func<bool>? _hoardTarget;

	private readonly Func<Vector3, Vector3, bool>? _allowChestOffsetRaise;

	private readonly Func<Vector3, Vector3, ChestOffsetRaiseGateResult>? _evaluateChestOffsetRaise;

	private readonly Action<string, object>? _record;

	private bool _clearingBlockingHostile;
    private ulong _hoardBlockerId;
    private int _hoardStandAttempts;
    private HoardPull _isolatedPull;
    private ulong _pullChest;
    private int _pullStarts, _blockedCount;
    private bool _attackAnnounced;
    private HoardStep? _lastStep;
    internal bool HoldsHoardLift => _isolatedPull?.Raised==true;
    internal bool Isolating => _isolatedPull!=null;
    internal void RevokeHoardPull() => _isolatedPull?.Dispose();

    private Vector3? _lastHoardStand, _firstHoardStand;

    private bool IsRevealedHoard => _waypoint.Kind == FloorChestKind.Banded &&
        (_hoardChest != null || _hoardMode?.Invoke() == true) && _hoardTarget?.Invoke() == true;

	private DateTime _clearingBlockingHostileStartedAtUtc;

	private const double ClearingBlockingHostileTimeoutSeconds = 25.0;

	private const int MaxRecoveryReturns = 2;
	private const double NoProgressSeconds = 35.0;
	private int _recoveryReturns;
	private bool _combatDuringVerify;
	private DateTime _lastProgressUtc;
	private float _bestDistance = float.PositiveInfinity;
	private bool _observedDispatch;

	private readonly NavigateOp _waypointNav;

	private NavigateOp? _unreachableFallbackNav;

	private DateTime _unreachableFallbackStartedAtUtc;

	private RecoveryPhase _recoveryPhase;

	private DateTime _postFallbackVerifyStartedAtUtc;

	private bool _postFallbackTemporaryZeroAttempted;

	private bool _postVerifyZeroOffsetSyncStepUsed;

	private NavigateOp? _postVerifyMicroStepNav;

	private DateTime _postVerifyMicroStepStartedAtUtc;

	private string _lastTemporaryZeroOffsetReason = "not-evaluated";

	private string _lastInteractionGateKey = string.Empty;

	private string _lastFallbackStateKey = string.Empty;

	private float _lastObservedChestRange = 2f;

	private Vector3? _lastObservedChestPosition;

	private ChestPositionObservation _lastChestObservation;

	private Vector3 _lastPlayerPosition;

	private Vector3 _fallbackStartPosition;

	private INativeBoundary? _temporaryZeroOffsetNative;

	private bool _temporaryZeroOffsetRequested;

	private bool _ordinaryTempZeroRetried;
	private bool _chestRaiseLeaseRequested;
	private bool _chestForceZeroFallback;
	private bool _chestRaiseAtZero;
	private int _lastInteractOffsetRaiseDispatchCount;

	private DateTime _ordinaryOffsetSearchStartedAtUtc;

	private Vector3 _ordinaryOffsetSearchAnchorPosition;

	private DateTime _missingSince;

	private DateTime _pauseStartedAtUtc;

	private long _missingEvidenceSequence;

	private ChestTargetVerb? _arrived;

	private DateTime _preWaitSince;

	private DateTime _openWaitSince;

	private DateTime _awaySince;

	private DateTime _lastFailure;

	private float _approachSeconds;

	internal SiteWorkToken Token { get; }

	internal ChestInteractionTarget Waypoint => _waypoint;

	internal override ChestInteractionAttempt? ActiveChestAttempt => _attempt;

	internal NavigationRegionExhaustion? Exhaustion { get; private set; }

	internal HoardInterruptionFlags LastInterruptionFlags { get; private set; }

	// Sprint is evaluated after movement and OnNavArrived. Do not change the lifetime
	// of ActiveChestAttempt or use the broader site-commit lock for this decision.
	internal float? SprintDistance
	{
		get
		{
			if (!_hasPlayerPosition) return null;
			float distance = Vector3.Distance(_lastPlayerPosition, _lastObservedChestPosition ?? _waypoint.Position);
			return float.IsFinite(distance) ? distance : null;
		}
	}

	private bool _hasPlayerPosition;
	private bool _observedChestThisTick;

	internal ChestSprintStage SprintStage(DateTime now)
	{
        if (_temporaryZeroOffsetRequested || _chestRaiseLeaseRequested || HoldsHoardLift)
			return ChestSprintStage.Adjusting;
		if (_attempt.NeedsGoldRetry || _attempt.AwaitingReopen || _attempt.SilverReliefIssued ||
			(_attempt.EntityId != 0 && (_attempt.NeedsCapacityRetry || _attempt.PendingGoldOvercapSlotIndex.HasValue)))
			return ChestSprintStage.Capacity;
		if (_attempt.NativeDispatchCount > 0 && !_attempt.AcceptanceRecorded && now < _attempt.NextInteractAt)
			return ChestSprintStage.WaitingReply;
		if (_pauseStartedAtUtc != default || _clearingBlockingHostile || Claim.Verb is AttackTargetVerb)
			return ChestSprintStage.Interrupted;
		if (_observedChestThisTick && _lastChestObservation.WaitingForReply)
			return ChestSprintStage.WaitingReply;
		if (_postVerifyMicroStepNav != null || _recoveryPhase is RecoveryPhase.PostFallbackVerify or RecoveryPhase.DirectInteract)
			return ChestSprintStage.Adjusting;
		if (_arrived.HasValue || (_observedChestThisTick && _lastChestObservation.InRange && !_lastChestObservation.SightBlocked))
			return _openWaitSince == default ? ChestSprintStage.Preparing : ChestSprintStage.WaitingReply;
		if (_awaySince != default || _attempt.Reapproaching || _unreachableFallbackNav != null ||
			(_observedChestThisTick && !_lastChestObservation.Available && Claim.Verb is GoToVerb && _openWaitSince != default))
			return ChestSprintStage.Reapproach;
		if (_openWaitSince != default || (_attempt.InteractionStartedAtUtc != default && !_attempt.AcceptanceRecorded))
			return ChestSprintStage.WaitingReply;
		return ChestSprintStage.Approach;
	}

	internal override bool ProtectsCommit
	{
		get
		{
			if (_pauseStartedAtUtc != default(DateTime))
			{
				return false;
			}
			if (!Failure.HasValue)
			{
				if (!(_attempt.InteractionStartedAtUtc != default(DateTime))
					&& !(_preWaitSince != default(DateTime))
					&& !(_openWaitSince != default(DateTime))
					&& _recoveryPhase != RecoveryPhase.FallbackMoving
					&& _recoveryPhase != RecoveryPhase.PostFallbackVerify
					&& _recoveryPhase != RecoveryPhase.DirectInteract)
				{
					return false;
				}
				return true;
			}
			return false;
		}
	}

	internal OpenChestOp(ChestInteractionTarget waypoint, SiteWorkToken token = default(SiteWorkToken), int maxAttempts = 6, ChestInteractionAttempt? overcap = null, HoardChestRetryEntry? hoardChest = null, Func<bool>? hoardMode = null, Action<string, object>? record = null, Func<bool>? hoardTarget = null, Func<Vector3, Vector3, bool>? allowChestOffsetRaise = null, Func<Vector3, Vector3, ChestOffsetRaiseGateResult>? evaluateChestOffsetRaise = null)
		: base(FloorObjectiveKind.OpenVisibleBandedChest, 10, maxAttempts)
	{
		_waypoint = waypoint;
		Token = token;
		_hoardChest = hoardChest;
		_hoardMode = hoardMode;
		_hoardTarget = hoardTarget;
		_allowChestOffsetRaise = allowChestOffsetRaise;
		_evaluateChestOffsetRaise = evaluateChestOffsetRaise;
		_record = record;
		_hoardChest?.ReopenIfCancelled();
		_attempt = new ChestInteractionAttempt(waypoint)
		{
			// After stock drops a TW coffer needs a fresh dispatch, not a stale receipt.
            PendingGoldOvercapSlotIndex = overcap?.Gold == null ? overcap?.PendingGoldOvercapSlotIndex : null,
            GoldSource = overcap is {Gold:null,PendingGoldOvercapSlotIndex:not null} ? overcap.GoldEntity : 0,
			PendingSilverOvercapStoneRowId = overcap?.PendingSilverOvercapStoneRowId
		};
		_waypointNav = new NavigateOp(waypoint.Position, 10, maxAttempts);
	}

	internal OpenChestActivityProjection GetActivityProjection()
	{
		OpenChestActivityPhase phase;
		if (_postVerifyMicroStepNav != null || _recoveryPhase == RecoveryPhase.FallbackMoving)
		{
			phase = OpenChestActivityPhase.AdjustingPosition;
		}
		else if (_recoveryPhase == RecoveryPhase.PostFallbackVerify)
		{
			phase = OpenChestActivityPhase.ConfirmingConditions;
		}
		else if (_recoveryPhase == RecoveryPhase.DirectInteract)
		{
			phase = _openWaitSince != default(DateTime) ? OpenChestActivityPhase.WaitingResult : OpenChestActivityPhase.ConfirmingConditions;
		}
		else if (_recoveryPhase == RecoveryPhase.Exhausted)
		{
			phase = OpenChestActivityPhase.Exhausted;
		}
		else
		{
			phase = _openWaitSince != default(DateTime) ? OpenChestActivityPhase.WaitingResult : OpenChestActivityPhase.Opening;
		}
		float? distance = null;
		if (_lastObservedChestPosition.HasValue && _lastPlayerPosition != Vector3.Zero)
		{
			distance = Vector3.Distance(_lastPlayerPosition, _lastObservedChestPosition.Value);
		}
		int attempts = _attempt.NativeDispatchCount > 0 ? _attempt.NativeDispatchCount : _attempt.InteractionCallCount;
		return new OpenChestActivityProjection(phase, _hoardTarget?.Invoke() ?? false, attempts > 0 ? attempts : null, distance);
	}

	internal override void OnNavArrived()
	{
		_arrived = Claim.Verb as ChestTargetVerb?;
	}

	internal override void OnPreempted()
	{
		_arrived = null;
		EndTemporaryZeroOffset();
		ResetOrdinaryOffsetSearchWait();
		_hoardChest?.MarkInactive();
	}

	internal override void OnSuspended()
	{
		base.OnSuspended();
		// An inactive operation may not receive any ticks until its site is selected again.
		_lastProgressUtc = default;
	}

	internal override void OnRetired()
	{
		_unreachableFallbackNav = null;
		_unreachableFallbackStartedAtUtc = default(DateTime);
		_recoveryPhase = RecoveryPhase.Normal;
		_postFallbackVerifyStartedAtUtc = default(DateTime);
		_postFallbackTemporaryZeroAttempted = false;
		_postVerifyZeroOffsetSyncStepUsed = false;
		_ordinaryTempZeroRetried = false;
		_lastInteractOffsetRaiseDispatchCount = 0;
		ResetOrdinaryOffsetSearchWait();
		_postVerifyMicroStepNav = null;
		_postVerifyMicroStepStartedAtUtc = default(DateTime);
		_lastInteractionGateKey = string.Empty;
		_lastFallbackStateKey = string.Empty;
		_lastObservedChestPosition = null;
        _hoardStandAttempts = 0;
        _lastHoardStand = _firstHoardStand = null;
        _hoardBlockerId = 0;
        _clearingBlockingHostile = false;
		_clearingBlockingHostileStartedAtUtc = default(DateTime);
		EndTemporaryZeroOffset();
		_hoardChest?.MarkInactive();
		base.OnRetired();
	}

	internal bool OnNavUnreachable(NavigationRegionExhaustion exhaustion)
	{
		return OnNavUnreachable(exhaustion, default(DateTime), null, false, false);
	}

	internal bool OnNavUnreachable(NavigationRegionExhaustion exhaustion, DateTime now)
	{
		return OnNavUnreachable(exhaustion, now, null, false, false);
	}

	internal bool OnNavUnreachable(NavigationRegionExhaustion exhaustion, DateTime now, INativeBoundary? native, bool inCombat, bool playerDead)
	{
		Exhaustion = exhaustion;
		GetChestPosition(out Vector3 chestPosition, out Vector3 playerPosition);
		if (_recoveryPhase == RecoveryPhase.Normal)
		{
			// A confirmed hoard can already be in reach when the offset region fails.
            // Probe at the original offset before raising or pulling a blocker.
            if (!inCombat && !playerDead && !_temporaryZeroOffsetRequested && IsRevealedHoard &&
                _lastChestObservation is { Available: true, InRange: true, HasYOffset: true, WaitingForReply: false,
                    NormalSight: CombatSight.Clear, OffsetSight: CombatSight.Blocked } &&
                EvaluateChestOffsetGate(playerPosition,chestPosition) is ChestOffsetRaiseGateResult.Allowed or ChestOffsetRaiseGateResult.BlockedByHostile)
            {
                _recoveryPhase = RecoveryPhase.PostFallbackVerify;
                _postFallbackVerifyStartedAtUtc = now;
                Claim = MoveClaim.None;
                native?.ResetChestRegion();
                RecordFallbackState("hoard-in-range-verify",playerPosition,chestPosition);
                return true;
            }
            bool ordinaryChest = IsOrdinaryChest();
            bool temporaryZeroStarted = false;
			if (!ordinaryChest || !_ordinaryTempZeroRetried || _chestRaiseLeaseRequested)
			{
				temporaryZeroStarted = TryBeginTemporaryZeroOffset(native, inCombat, playerDead, requireClearNormalSight: !ordinaryChest);
			}
			if (ordinaryChest && temporaryZeroStarted)
			{
				_ordinaryTempZeroRetried = true;
				_unreachableFallbackNav = null;
				_unreachableFallbackStartedAtUtc = default(DateTime);
				Claim = MoveClaim.None;
				ResetOrdinaryOffsetSearchWait();
				native?.ResetChestRegion();
				RecordFallbackState("nav-unreachable-temp-zero-retry", playerPosition, chestPosition);
				return true;
			}
			float distanceToChest = Vector3.Distance(playerPosition, chestPosition);
			if (ordinaryChest && distanceToChest > NearChestThreshold && !HasChestOffsetGate)
			{
				_recoveryPhase = RecoveryPhase.Exhausted;
				Claim = MoveClaim.None;
				Failure = FailureKind.Unreachable;
				EndTemporaryZeroOffset();
				ResetOrdinaryOffsetSearchWait();
				RecordFallbackState(_ordinaryTempZeroRetried ? "nav-unreachable-temp-zero-retry-exhausted" : "nav-unreachable-no-interaction-stand", playerPosition, chestPosition);
				return false;
			}
			_recoveryPhase = RecoveryPhase.FallbackMoving;
			_postFallbackVerifyStartedAtUtc = default(DateTime);
			_postFallbackTemporaryZeroAttempted = false;
			Vector3 fallbackTarget;
			float fallbackRadius;
			if (distanceToChest > NearChestThreshold)
			{
				fallbackTarget = chestPosition;
				fallbackRadius = NearChestFallbackRadius;
			}
			else if (native != null && native.TryFindNearbyStandPoint(playerPosition, chestPosition, NearbyStandMinDistance, NearbyStandMaxDistance, out Vector3 nearbyPoint))
			{
				fallbackTarget = nearbyPoint;
				fallbackRadius = 0.1f;
			}
			else
			{
				fallbackTarget = chestPosition;
				fallbackRadius = 0.1f;
			}
			_fallbackStartPosition = playerPosition;
			_unreachableFallbackNav = new NavigateOp(fallbackTarget, OpPriority, 1, fallbackRadius);
			_unreachableFallbackStartedAtUtc = now;
			RecordFallbackState("nav-unreachable-start", playerPosition, chestPosition);
			return true;
		}
		if (_recoveryPhase == RecoveryPhase.FallbackMoving)
		{
			bool moved = Vector3.Distance(playerPosition, _fallbackStartPosition) >= FallbackDisplacementThreshold;
			_unreachableFallbackNav = null;
			_unreachableFallbackStartedAtUtc = default(DateTime);
			Claim = MoveClaim.None;
			if (!moved)
			{
				Failure = FailureKind.Unreachable;
				_recoveryPhase = RecoveryPhase.Exhausted;
				EndTemporaryZeroOffset();
				RecordFallbackState("fallback-unreachable-without-displacement", playerPosition, chestPosition);
				return false;
			}
			_recoveryPhase = RecoveryPhase.PostFallbackVerify;
			_postFallbackVerifyStartedAtUtc = now;
			_postFallbackTemporaryZeroAttempted = false;
			native?.ResetChestRegion();
			RecordFallbackState("fallback-unreachable-verify", playerPosition, chestPosition);
			return true;
		}
		if (_recoveryPhase == RecoveryPhase.PostFallbackVerify || _recoveryPhase == RecoveryPhase.DirectInteract)
		{
			return true;
		}
		return false;
	}

	private bool HasChestOffsetGate => _evaluateChestOffsetRaise != null || _allowChestOffsetRaise != null;

	private ChestOffsetRaiseGateResult EvaluateChestOffsetGate(Vector3 playerPosition, Vector3 chestPosition)
	{
		if (_evaluateChestOffsetRaise != null)
		{
			return _evaluateChestOffsetRaise(playerPosition, chestPosition);
		}
		if (_allowChestOffsetRaise != null)
		{
			return _allowChestOffsetRaise(playerPosition, chestPosition)
				? ChestOffsetRaiseGateResult.Allowed
				: ChestOffsetRaiseGateResult.Disabled;
		}
		return ChestOffsetRaiseGateResult.Allowed;
	}

	private bool IsOrdinaryChest()
	{
		return _waypoint.Kind != FloorChestKind.Banded
			&& (HasChestOffsetGate || !(_hoardMode?.Invoke() ?? false));
	}

	private bool IsOrdinaryProactiveOffsetCandidate(in FloorFacts facts, ChestPositionObservation observation)
	{
		return _recoveryPhase == RecoveryPhase.Normal
			&& IsOrdinaryChest()
			&& !_ordinaryTempZeroRetried
			&& !_temporaryZeroOffsetRequested
			&& !facts.InCombat
			&& !facts.PlayerDead
			&& observation.Available
			&& observation.HasYOffset;
	}

	private bool HasOrdinaryOffsetSearchProgress(Vector3 playerPosition)
	{
		if (_ordinaryOffsetSearchStartedAtUtc == default(DateTime))
		{
			return false;
		}
		Vector2 current = new Vector2(playerPosition.X, playerPosition.Z);
		Vector2 anchor = new Vector2(_ordinaryOffsetSearchAnchorPosition.X, _ordinaryOffsetSearchAnchorPosition.Z);
		return Vector2.DistanceSquared(current, anchor) > OrdinaryOffsetSearchProgressResetDistance * OrdinaryOffsetSearchProgressResetDistance;
	}

	private bool TryStartProactiveOrdinaryTempZeroRetry(INativeBoundary native, in FloorFacts facts, ChestPositionObservation observation, string reason, bool requireClearNormalSight)
	{
		if (!IsOrdinaryProactiveOffsetCandidate(in facts, observation))
		{
			return false;
		}
		if (!TryBeginTemporaryZeroOffset(native, facts.InCombat, facts.PlayerDead, requireClearNormalSight))
		{
			return false;
		}
		_ordinaryTempZeroRetried = true;
		_unreachableFallbackNav = null;
		_unreachableFallbackStartedAtUtc = default(DateTime);
		Claim = MoveClaim.None;
		_fallbackStartPosition = facts.PlayerPosition;
		ResetOrdinaryOffsetSearchWait();
		native.ResetChestRegion();
		RecordFallbackState(reason, facts.PlayerPosition, observation.Position);
		return true;
	}

	private void ResetOrdinaryOffsetSearchWait()
	{
		_ordinaryOffsetSearchStartedAtUtc = default(DateTime);
		_ordinaryOffsetSearchAnchorPosition = default(Vector3);
	}

	private bool TryBeginTemporaryZeroOffset(INativeBoundary? native, bool inCombat, bool playerDead, bool requireClearNormalSight = true, ChestOffsetRaiseGateResult? knownGate = null)
	{
		if (native == null)
		{
			_lastTemporaryZeroOffsetReason = "native-unavailable";
			return false;
		}
		if (inCombat)
		{
			_lastTemporaryZeroOffsetReason = "in-combat";
			return false;
		}
		if (playerDead)
		{
			_lastTemporaryZeroOffsetReason = "player-dead";
			return false;
		}
		Vector3 chestPosForGate = _lastChestObservation.Available ? _lastChestObservation.Position : (_lastObservedChestPosition ?? _waypoint.Position);
		ChestOffsetRaiseGateResult gateResult = knownGate ?? EvaluateChestOffsetGate(_lastPlayerPosition, chestPosForGate);
		if (gateResult != ChestOffsetRaiseGateResult.Allowed)
		{
			_lastTemporaryZeroOffsetReason = gateResult == ChestOffsetRaiseGateResult.BlockedByHostile
				? "hostile-nearby"
				: "flexible-offset-disabled";
			return false;
		}
		bool hoardMode = _hoardMode?.Invoke() ?? false;
		bool ordinaryChest = IsOrdinaryChest();
		if (!ordinaryChest && _waypoint.Kind != FloorChestKind.Banded)
		{
			_lastTemporaryZeroOffsetReason = "not-banded";
			return false;
		}
		if (!ordinaryChest && !hoardMode && !IsRevealedHoard)
		{
			_lastTemporaryZeroOffsetReason = "not-hoard-mode";
			return false;
		}
		if (_temporaryZeroOffsetRequested)
		{
			if (_chestRaiseLeaseRequested && (_lastChestObservation.NormalSight == CombatSight.Clear || ordinaryChest))
			{
				if (_chestRaiseAtZero)
				{
					EndTemporaryZeroOffset();
					_lastTemporaryZeroOffsetReason = "zero-offset-still-failed";
					return false;
				}
				float current = CombatPositionNavigation.CurrentYOffset;
				float next = CombatOffsetRaisePolicy.NextShallower(current);
				DeepDungeon.Fsd.Dalamud.FixedPartyOffsetBridge.AcquireOrUpdate(DeepDungeon.Fsd.Dalamud.FixedPartyOffsetBridge.ChestRaiseLease, next);
				if (next >= 0f) _chestRaiseAtZero = true;
				_lastTemporaryZeroOffsetReason = "raised-next-step";
				return true;
			}
			else
			{
			_lastTemporaryZeroOffsetReason = "already-active";
			return false;
			}
		}
		if (!_lastChestObservation.Available)
		{
			_lastTemporaryZeroOffsetReason = "observation-unavailable";
			return false;
		}
		if (!_lastChestObservation.HasYOffset)
		{
			_lastTemporaryZeroOffsetReason = "no-y-offset";
			return false;
		}
		if (requireClearNormalSight && _lastChestObservation.NormalSight != CombatSight.Clear)
		{
			_lastTemporaryZeroOffsetReason = "normal-sight-" + _lastChestObservation.NormalSight;
			return false;
		}
		if (_lastChestObservation.OffsetSight == CombatSight.Clear)
		{
			_lastTemporaryZeroOffsetReason = "offset-sight-clear";
			return false;
		}
		_temporaryZeroOffsetNative = native;
		_temporaryZeroOffsetRequested = true;
		_lastTemporaryZeroOffsetReason = "activated";
		float currentOffset = CombatPositionNavigation.CurrentYOffset;
		float? preferred;
		if (_chestForceZeroFallback)
		{
			preferred = 0f;
		}
		else if ((_lastChestObservation.NormalSight == CombatSight.Clear || ordinaryChest) && _lastChestObservation.OffsetSight == CombatSight.Blocked && currentOffset < CombatOffsetRaisePolicy.RaiseOffset && Service.LocalPlayer is { } localPlayer)
		{
			Vector3 nearChestProbe = ChestOffsetFallbackPolicy.ComputeNearChestProbePoint(localPlayer.Position, _lastChestObservation.Position);
			float chestScanStart = Math.Max(currentOffset, ChestOffsetFallbackPolicy.ChestInteractScanFloor);
			preferred = CombatOffsetRaisePolicy.FindStableOffset(chestScanStart, offset => CombatPositionNavigation.Sight(nearChestProbe, _lastChestObservation.Position, offset, out _) == CombatSight.Clear) ?? 0f;
		}
		else
		{
			preferred = 0f;
		}
		_chestForceZeroFallback = false;
		if (preferred.HasValue && preferred.Value < 0f)
		{
			_chestRaiseLeaseRequested = true;
			DeepDungeon.Fsd.Dalamud.FixedPartyOffsetBridge.AcquireOnce(DeepDungeon.Fsd.Dalamud.FixedPartyOffsetBridge.ChestRaiseLease, preferred.Value);
			_lastTemporaryZeroOffsetReason = "activated-raised";
		}
		else
		{
			native.BeginTemporaryZeroOffset();
		}
		return true;
	}

	private void EndTemporaryZeroOffset()
	{
        EndIsolatedPull();
		if (!_temporaryZeroOffsetRequested)
		{
			return;
		}
		_temporaryZeroOffsetRequested = false;
		if (_chestRaiseLeaseRequested)
		{
			_chestRaiseLeaseRequested = false;
			_chestRaiseAtZero = false;
			DeepDungeon.Fsd.Dalamud.FixedPartyOffsetBridge.Release(DeepDungeon.Fsd.Dalamud.FixedPartyOffsetBridge.ChestRaiseLease);
		}
		_temporaryZeroOffsetNative?.EndTemporaryZeroOffset();
		_temporaryZeroOffsetNative = null;
		_lastTemporaryZeroOffsetReason = "ended";
	}

	private bool TryStepChestOffsetOnInteractRetry(INativeBoundary native, in FloorFacts facts, in ChestPositionObservation observation, DateTime now)
	{
		if (_attempt.NativeDispatchCount <= 0
			|| _attempt.NativeDispatchCount <= _lastInteractOffsetRaiseDispatchCount
			|| now < _attempt.NextInteractAt
			|| facts.InCombat
			|| facts.PlayerDead)
		{
			return false;
		}
		if (EvaluateChestOffsetGate(facts.PlayerPosition, observation.Position) != ChestOffsetRaiseGateResult.Allowed)
		{
			return false;
		}
		float currentOffset = CombatPositionNavigation.CurrentYOffset;
		if (!float.IsFinite(currentOffset) || currentOffset >= CombatOffsetRaisePolicy.RaiseOffset)
		{
			return false;
		}
		float nextOffset = ChestOffsetFallbackPolicy.NextInteractRetryOffset(currentOffset);
		_lastInteractOffsetRaiseDispatchCount = _attempt.NativeDispatchCount;
		_temporaryZeroOffsetNative ??= native;
		_temporaryZeroOffsetRequested = true;
		_chestRaiseLeaseRequested = true;
		_chestRaiseAtZero = nextOffset >= CombatOffsetRaisePolicy.RaiseOffset;
		DeepDungeon.Fsd.Dalamud.FixedPartyOffsetBridge.AcquireOrUpdate(DeepDungeon.Fsd.Dalamud.FixedPartyOffsetBridge.ChestRaiseLease, nextOffset);
		_lastTemporaryZeroOffsetReason = $"interact-retry-raise:{nextOffset:F1}";
		RecordFallbackState("interact-retry-offset-raise", facts.PlayerPosition, observation.Position);
		if (native.TryFindNearbyStandPoint(facts.PlayerPosition, observation.Position, NearbyStandMinDistance, NearbyStandMaxDistance, out Vector3 nearbyPoint))
		{
			_postVerifyMicroStepNav = new NavigateOp(nearbyPoint, OpPriority, 1, 0.1f);
			_postVerifyMicroStepStartedAtUtc = now;
			Claim = MoveClaim.None;
		}
		return true;
	}

	private void StopUnreachableFallback()
	{
		_unreachableFallbackNav = null;
		_unreachableFallbackStartedAtUtc = default(DateTime);
		_recoveryPhase = RecoveryPhase.Exhausted;
		_postFallbackVerifyStartedAtUtc = default(DateTime);
		Claim = MoveClaim.None;
		Failure = FailureKind.Unreachable;
		EndTemporaryZeroOffset();
	}

	internal override void OnPermanentRetire()
	{
		base.OnPermanentRetire();
		EndTemporaryZeroOffset();
		ResetOrdinaryOffsetSearchWait();
		_hoardChest?.MarkCancelled("pipeline-permanent-retire", DateTime.UtcNow, historical: true);
	}

	internal override void OnNavFailed(DateTime now)
	{
        if (_isolatedPull!=null) { _isolatedPull.Dispose(); return; }
		if (_recoveryPhase == RecoveryPhase.PostFallbackVerify || _recoveryPhase == RecoveryPhase.DirectInteract)
		{
			return;
		}
		EndTemporaryZeroOffset();
		ResetOrdinaryOffsetSearchWait();
		if (_unreachableFallbackNav != null && Claim.Verb is GoToVerb)
		{
			_unreachableFallbackNav.OnNavFailed(now);
			return;
		}
		if (Claim.Verb is GoToVerb)
		{
			_waypointNav.OnNavFailed(now);
		}
		else if (Claim.Verb is ChestTargetVerb && !(now - _lastFailure < TimeSpan.FromSeconds(1L)))
		{
			_lastFailure = now;
			base.OnNavFailed(now);
		}
	}

	internal override string Describe()
	{
		if (!Failure.HasValue)
		{
			if (!(_awaySince != default(DateTime)))
			{
				if (!(_openWaitSince != default(DateTime)))
				{
					if (!(_preWaitSince != default(DateTime)))
					{
						return "OpenChest";
					}
					return "OpenChest(pre-wait)";
				}
				return "OpenChest(open-wait)";
			}
			return "OpenChest(reapproach)";
		}
		return $"OpenChest(failed:{Failure})";
	}

	internal override OpStatus Tick(in FloorFacts facts, INativeBoundary native, DateTime now, in OpAuthority authority)
	{
		ChestTargetVerb? arrived = _arrived;
		_arrived = null;
		Claim = MoveClaim.None;
		_lastPlayerPosition = facts.PlayerPosition;
		_hasPlayerPosition = true;
		_observedChestThisTick = false;
		if (arrived.HasValue)
		{
			ResetOrdinaryOffsetSearchWait();
		}
		bool paused = IsPaused(in facts, in authority);
		LastInterruptionFlags = BuildInterruptionFlags(in facts, in authority);
		if (paused || facts.InCombat || facts.PlayerDead
			|| (_temporaryZeroOffsetRequested && EvaluateChestOffsetGate(facts.PlayerPosition, _lastObservedChestPosition ?? _waypoint.Position) != ChestOffsetRaiseGateResult.Allowed))
		{
			if (_temporaryZeroOffsetRequested)
			{
				_ordinaryTempZeroRetried = false;
			}
			EndTemporaryZeroOffset();
			ResetOrdinaryOffsetSearchWait();
		}
		if (paused)
		{
			if (facts.InCombat && _recoveryPhase == RecoveryPhase.PostFallbackVerify)
			{
				_combatDuringVerify = true;
			}
			_pauseStartedAtUtc = ((_pauseStartedAtUtc == default(DateTime)) ? now : _pauseStartedAtUtc);
			_missingSince = default(DateTime);
			_hoardChest?.RecordInterruption(LastInterruptionFlags, "openchest-paused", now);
		}
		else if (_pauseStartedAtUtc != default(DateTime))
		{
			ShiftWaitTimers(now);
			_pauseStartedAtUtc = default(DateTime);
		}
		if (_hoardChest != null)
		{
			if (_hoardChest.State == HoardChestLifecycleState.ConfirmedCompleted)
			{
				EndTemporaryZeroOffset();
				return OpStatus.Succeeded;
			}
			if (_hoardChest.State == HoardChestLifecycleState.ExternallyCompleted || _hoardChest.State == HoardChestLifecycleState.ExhaustedUnconfirmed)
			{
				EndTemporaryZeroOffset();
				return OpStatus.PolicySkipped;
			}
			_hoardChest.MarkActive();
		}
		// A full inventory means the first interaction did not award the item, even
		// if the native chest briefly appears opened or loses targetability.
		if (!_attempt.NeedsCapacityRetry && native.IsChestAccepted(_attempt, facts.Evidence, out var snapshot))
		{
			bool isOpeningBandedTreasure = _waypoint.Kind == FloorChestKind.Banded && snapshot.Evidence.NativeCompletionKind == NativeTreasureCompletionKind.TreasureState && !NativeTreasureCompletionPlanner.IsOpenedState((byte)snapshot.Evidence.State, (byte)snapshot.Evidence.Flags);
			if (!isOpeningBandedTreasure)
			{
				Failure = null;
				EndTemporaryZeroOffset();
				return OpStatus.Succeeded;
			}
		}
		if (Failure.HasValue)
		{
			_recoveryPhase = RecoveryPhase.Exhausted;
			EndTemporaryZeroOffset();
			return OpStatus.Failed;
		}
		if (paused)
		{
			if (facts.InCombat
				&& !facts.PlayerDead
				&& !MechanicExecutionState.MovementBlocked
				&& authority.MaskedDt <= 0f)
			{
				EnemyChaseTarget? chase = native.ChaseTarget(facts.PlayerPosition, allowNewTargets: false);
				if (chase.HasValue)
				{
					Claim = new MoveClaim(OpPriority, new AttackTargetVerb(chase.Value.GameObjectId, chase.Value.LivePosition), -1L);
				}
			}
			return OpStatus.Running;
		}
		if (_hoardChest != null)
		{
			if (_hoardChest.State == HoardChestLifecycleState.RetryPending)
			{
				if (now < _hoardChest.NextRetryAtUtc)
				{
					return OpStatus.Running;
				}
				_hoardChest.BeginAttemptIfReady(now);
			}
			if (!ShouldPauseActiveTime(in facts) && authority.HeldDt > 0f && _hoardChest.AddActiveTime(authority.HeldDt, now))
			{
				Failure = FailureKind.Terminal;
				EndTemporaryZeroOffset();
				return OpStatus.Failed;
			}
		}
        if (_attempt.GoldCapacityDeferred)
        {
            EndTemporaryZeroOffset();
            return OpStatus.PolicySkipped;
        }
		if (_attempt.NeedsGoldRetry && !_attempt.AwaitingReopen)
        {
            if (_goldWaitSince==default)_goldWaitSince=now;
            if (_attempt.Gold!.Spent)
            {
                var step=native.ResolveChestOvercap(_attempt);
                if(step==ChestOvercapProgress.PolicySkipped)
                {
                    EndTemporaryZeroOffset();
                    return OpStatus.PolicySkipped;
                }
                if(step==ChestOvercapProgress.Ready && _attempt.AwaitingReopen)BeginGoldRetry(now);
                else if (now-_goldWaitSince<TimeSpan.FromSeconds(12))return OpStatus.Running;
            }
            if (now-_goldWaitSince>=TimeSpan.FromSeconds(12))
            {
                _attempt.Gold!.Report("capacity-timeout");
                _attempt.GoldCapacityDeferred=true;
                EndTemporaryZeroOffset();
                return OpStatus.PolicySkipped;
            }
        }
        if (_attempt.PendingSilverOvercapStoneRowId.HasValue && _attempt.EntityId != 0)
		{
			if (_attempt.SilverReopenDispatched) return DeferSilver("silver-full-again");
			if (_silverWaitSince == default) _silverWaitSince = now;
			if (now - _silverWaitSince >= TimeSpan.FromSeconds(12))
				return DeferSilver("silver-capacity-timeout");
			if (_attempt.SilverReliefIssued)
			{
				// Do not proceed to a different site or spend another item during summon latency.
				var progress = native.ResolveChestOvercap(_attempt);
				if (progress == ChestOvercapProgress.PolicySkipped) return DeferSilver("silver-relief-unavailable");
				if (progress != ChestOvercapProgress.Ready) return OpStatus.Running;
				BeginSilverRetry(now);
			}
		}
		// Skip this chest once, without scheduling a quota pull or counting it as opened.
		if (HasChestOffsetGate && !facts.InCombat
			&& Vector3.DistanceSquared(facts.PlayerPosition, _waypoint.Position) <= 18f * 18f
			&& EvaluateChestOffsetGate(facts.PlayerPosition, _waypoint.Position) == ChestOffsetRaiseGateResult.OnlyExcludedHostiles)
		{
            if (IsRevealedHoard && native.HoardField!=null && _hoardChest!=null && _attempt.NativeDispatchCount==0)
                return ParkBlocked("excluded-hostiles",facts.PlayerPosition,now);
            return ExhaustRecovery("chest-only-excluded-hostiles", facts.PlayerPosition, now);
		}
		if (ChestProgressExpired(facts.PlayerPosition, now))
		{
			return ExhaustRecovery("chest-no-progress", facts.PlayerPosition, now);
		}
		if (_unreachableFallbackNav != null)
		{
			if (_unreachableFallbackStartedAtUtc == default(DateTime))
			{
				_unreachableFallbackStartedAtUtc = now;
			}
			if ((now - _unreachableFallbackStartedAtUtc).TotalSeconds >= FallbackTimeoutSeconds)
			{
				Vector3 chestPosition = _lastObservedChestPosition ?? _waypoint.Position;
				bool moved = Vector3.Distance(facts.PlayerPosition, _fallbackStartPosition) >= FallbackDisplacementThreshold;
				ChestPositionObservation timeoutObs = native.ObserveChestPosition(_attempt, facts.Evidence);
				_lastChestObservation = timeoutObs;
				_observedChestThisTick = true;
				bool inRangeBlockedByHostile = !_temporaryZeroOffsetRequested
					&& timeoutObs.Available
					&& timeoutObs.InRange
					&& EvaluateChestOffsetGate(facts.PlayerPosition, chestPosition) == ChestOffsetRaiseGateResult.BlockedByHostile;
				if ((moved && timeoutObs.Available && timeoutObs.InRange) || inRangeBlockedByHostile)
				{
					_unreachableFallbackNav = null;
					_unreachableFallbackStartedAtUtc = default(DateTime);
					Claim = MoveClaim.None;
					_recoveryPhase = RecoveryPhase.PostFallbackVerify;
					_postFallbackVerifyStartedAtUtc = now;
					_postFallbackTemporaryZeroAttempted = false;
					native.ResetChestRegion();
					RecordFallbackState("fallback-timeout-in-range-verify", facts.PlayerPosition, chestPosition);
					return OpStatus.Running;
				}
				StopUnreachableFallback();
				RecordFallbackState("fallback-timeout", facts.PlayerPosition, chestPosition);
				return OpStatus.Failed;
			}
			OpStatus fallbackStatus = _unreachableFallbackNav.Tick(in facts, native, now, in authority);
			if (fallbackStatus == OpStatus.Succeeded)
			{
				bool moved = Vector3.Distance(facts.PlayerPosition, _fallbackStartPosition) >= FallbackDisplacementThreshold;
				_unreachableFallbackNav = null;
				_unreachableFallbackStartedAtUtc = default(DateTime);
				Claim = MoveClaim.None;
				if (!moved)
				{
					Failure = FailureKind.Unreachable;
					_recoveryPhase = RecoveryPhase.Exhausted;
					EndTemporaryZeroOffset();
					RecordFallbackState("fallback-no-displacement", facts.PlayerPosition, _lastObservedChestPosition ?? _waypoint.Position);
					return OpStatus.Failed;
				}
				_recoveryPhase = RecoveryPhase.PostFallbackVerify;
				_postFallbackVerifyStartedAtUtc = now;
				_postFallbackTemporaryZeroAttempted = false;
				native.ResetChestRegion();
				RecordFallbackState("fallback-arrived-verify", facts.PlayerPosition, _lastObservedChestPosition ?? _waypoint.Position);
				return OpStatus.Running;
			}
			if (fallbackStatus == OpStatus.Failed || _unreachableFallbackNav.Failure.HasValue)
			{
				Vector3 chestPosition = _lastObservedChestPosition ?? _waypoint.Position;
				StopUnreachableFallback();
				RecordFallbackState("fallback-failed", facts.PlayerPosition, chestPosition);
				return OpStatus.Failed;
			}
			Claim = _unreachableFallbackNav.Claim;
			return OpStatus.Running;
		}
		ChestPositionObservation chestPositionObservation = native.ObserveChestPosition(_attempt, facts.Evidence);
		_lastChestObservation = chestPositionObservation;
		_observedChestThisTick = true;
		if (_attempt.AwaitingReopen && !chestPositionObservation.Available)
		{
			// Let the same chest reappear after the animation, without accepting a neighbour.
			if (now - _lastProgressUtc < TimeSpan.FromSeconds(4)) return OpStatus.Running;
			return ExhaustRecovery(_attempt.AwaitingSilverReopen?"silver-reopen-missing":"gold-reopen-missing", facts.PlayerPosition, now);
		}
		// The gate scans live enemies. Use one consistent observation for the whole verification tick.
		Vector3 target = chestPositionObservation.Available ? chestPositionObservation.Position : (_lastObservedChestPosition ?? _waypoint.Position);
		ChestOffsetRaiseGateResult? verifyGate = _recoveryPhase == RecoveryPhase.PostFallbackVerify && !_temporaryZeroOffsetRequested
			? EvaluateChestOffsetGate(facts.PlayerPosition, target) : null;
        if (_isolatedPull!=null)
            return RunIsolatedPull(in facts,native,chestPositionObservation,verifyGate,now);
		if (_recoveryPhase == RecoveryPhase.PostFallbackVerify &&
			(_combatDuringVerify || (_clearingBlockingHostile && verifyGate == ChestOffsetRaiseGateResult.Allowed)))
		{
			_combatDuringVerify = false;
            _hoardBlockerId = 0;
            bool outside = chestPositionObservation.Available
				? !chestPositionObservation.InRange
				: Vector3.Distance(facts.PlayerPosition, target) > _lastObservedChestRange;
			if (outside)
			{
				if (_recoveryReturns >= MaxRecoveryReturns)
				{
					return ExhaustRecovery("chest-return-limit", facts.PlayerPosition, now);
				}
				// Drop the stale arrival and use ordinary navigation (or the waypoint if the chest unloaded).
				_recoveryReturns++;
				arrived = null;
				ResetForReturn(native, facts.PlayerPosition, target);
			}
		}
		if (IsOrdinaryProactiveOffsetCandidate(in facts, chestPositionObservation))
		{
			if (chestPositionObservation.NormalSight == CombatSight.Clear && chestPositionObservation.OffsetSight != CombatSight.Clear
				&& TryStartProactiveOrdinaryTempZeroRetry(native, in facts, chestPositionObservation, "proactive-temp-zero-retry", requireClearNormalSight: true))
			{
				return OpStatus.Running;
			}
			bool waitingForSearch = !arrived.HasValue
				&& !chestPositionObservation.InRange
				&& !chestPositionObservation.WaitingForReply;
			if (waitingForSearch)
			{
				if (_ordinaryOffsetSearchStartedAtUtc == default(DateTime) || HasOrdinaryOffsetSearchProgress(facts.PlayerPosition))
				{
					_ordinaryOffsetSearchStartedAtUtc = now;
					_ordinaryOffsetSearchAnchorPosition = facts.PlayerPosition;
				}
				if ((now - _ordinaryOffsetSearchStartedAtUtc).TotalSeconds >= OrdinaryOffsetSearchTimeoutSeconds
					&& TryStartProactiveOrdinaryTempZeroRetry(native, in facts, chestPositionObservation, "proactive-temp-zero-search-timeout-retry", requireClearNormalSight: false))
				{
					return OpStatus.Running;
				}
			}
			else
			{
				ResetOrdinaryOffsetSearchWait();
			}
		}
		else
		{
			ResetOrdinaryOffsetSearchWait();
		}
		if (_postVerifyMicroStepNav != null)
		{
			OpStatus? microStepStatus = TickPostVerifyMicroStep(in facts, native, now, in authority);
			if (microStepStatus.HasValue)
			{
				return microStepStatus.Value;
			}
		}
		if (_recoveryPhase == RecoveryPhase.PostFallbackVerify)
		{
			OpStatus? verifyStatus = VerifyPostFallback(facts, native, chestPositionObservation, arrived, now, verifyGate);
			if (verifyStatus.HasValue)
			{
				return verifyStatus.Value;
			}
		}
		if (_recoveryPhase == RecoveryPhase.DirectInteract
			&& (!chestPositionObservation.Available
				|| !chestPositionObservation.InRange
				|| !IsDirectInteractionSightSafe(chestPositionObservation)))
		{
			Failure = FailureKind.Unreachable;
			_recoveryPhase = RecoveryPhase.Exhausted;
			EndTemporaryZeroOffset();
			RecordInteractionGate(facts, chestPositionObservation, arrivedMatched: false, "reject", "direct-phase-invalid");
			return OpStatus.Failed;
		}
		if (chestPositionObservation.Available)
		{
			_lastObservedChestRange = chestPositionObservation.Range.Radius;
			_lastObservedChestPosition = chestPositionObservation.Position;
			_missingSince = default(DateTime);
		}
		else
		{
			if (IsBandedMissingCompletionCandidate(in facts))
			{
				if (TryConfirmBandedChestMissing(in facts, now))
				{
					Failure = null;
					EndTemporaryZeroOffset();
					return OpStatus.Succeeded;
				}
				return OpStatus.Running;
			}
			_missingSince = default(DateTime);
			OpStatus opStatus = _waypointNav.Tick(in facts, native, now, in authority);
			bool nearWaypoint = Vector3.Distance(facts.PlayerPosition, _waypoint.Position) <= MissingDistanceLimit;
			if (nearWaypoint && (_openWaitSince != default(DateTime) || opStatus == OpStatus.Succeeded) && native.IsChestTargetMissing(_attempt, facts.Evidence))
			{
				Failure = FailureKind.Blocked;
				EndTemporaryZeroOffset();
				return OpStatus.Failed;
			}
			Claim = _waypointNav.Claim;
			if (opStatus == OpStatus.Failed)
			{
				Failure = _waypointNav.Failure;
			}
			if (OpenTimedOut(native, now))
			{
				EndTemporaryZeroOffset();
				return OpStatus.Failed;
			}
			if (opStatus != OpStatus.Failed)
			{
				return OpStatus.Running;
			}
			return opStatus;
		}
		ChestTargetVerb chestTargetVerb = new ChestTargetVerb(chestPositionObservation.GameObjectId, chestPositionObservation.Position, chestPositionObservation.Range);
		bool directInteract = _recoveryPhase == RecoveryPhase.DirectInteract
			&& IsDirectInteractionSightSafe(chestPositionObservation);
		Claim = directInteract ? MoveClaim.None : new MoveClaim(Priority, chestTargetVerb, -1L);
		ChestTargetVerb? chestTargetVerb2 = arrived;
		ChestTargetVerb chestTargetVerb3 = chestTargetVerb;
		bool arrivedMatched = chestTargetVerb2.HasValue && chestTargetVerb2.GetValueOrDefault() == chestTargetVerb3;
		bool interactionGateOpen = (arrivedMatched || directInteract)
			&& chestPositionObservation.InRange
			&& !chestPositionObservation.SightBlocked
			&& (!directInteract || IsDirectInteractionSightSafe(chestPositionObservation));
		if (directInteract)
		{
			RecordInteractionGate(facts, chestPositionObservation, arrivedMatched, "allow", "direct-interact-verified");
		}
		if (!interactionGateOpen)
		{
			if (chestPositionObservation.WaitingForReply && OpenTimedOutForDirect(native, facts, chestPositionObservation, arrivedMatched, now))
			{
				EndTemporaryZeroOffset();
				return OpStatus.Failed;
			}
			if (!chestPositionObservation.WaitingForReply && _openWaitSince != default(DateTime) && _awaySince == default(DateTime))
			{
				_awaySince = now;
			}
			_approachSeconds += authority.HeldDt;
			if (_approachSeconds >= 30f)
			{
				_approachSeconds = 0f;
				OnNavFailed(now);
			}
			if (!Failure.HasValue)
			{
				return OpStatus.Running;
			}
			EndTemporaryZeroOffset();
			return OpStatus.Failed;
		}
		_approachSeconds = 0f;
		if (_awaySince != default(DateTime))
		{
			_openWaitSince += now - _awaySince;
			_awaySince = default;
		}
		if (OpenTimedOutForDirect(native, facts, chestPositionObservation, arrivedMatched, now))
		{
			EndTemporaryZeroOffset();
			return OpStatus.Failed;
		}
		if (_openWaitSince == default(DateTime))
		{
			if (!native.CanStartChest(_attempt))
			{
				if (_preWaitSince == default(DateTime))
				{
					_preWaitSince = now;
				}
				if ((now - _preWaitSince).TotalSeconds >= 30.0)
				{
					Failure = FailureKind.Terminal;
					EndTemporaryZeroOffset();
					return OpStatus.Failed;
				}
				return OpStatus.Running;
			}
			_preWaitSince = default;
			_openWaitSince = now;
		}
		bool goldWasFull = _attempt.NeedsGoldRetry && !_attempt.AwaitingReopen;
        bool silverWasFull = _attempt.PendingSilverOvercapStoneRowId.HasValue;
		switch (native.ResolveChestOvercap(_attempt))
		{
		case ChestOvercapProgress.PolicySkipped:
			EndTemporaryZeroOffset();
			return OpStatus.PolicySkipped;
		case ChestOvercapProgress.Ready:
			if (silverWasFull) BeginSilverRetry(now);
            if (goldWasFull && _attempt.AwaitingReopen)BeginGoldRetry(now);
			if (facts.Evidence != null)
			{
				if (TryStepChestOffsetOnInteractRetry(native, in facts, chestPositionObservation, now))
				{
					return OpStatus.Running;
				}
				native.TryChestInteract(_attempt, facts.Evidence, out snapshot, out var _);
			}
			break;
		}
		return OpStatus.Running;
	}

	private DateTime _silverWaitSince, _goldWaitSince;

	private void BeginGoldRetry(DateTime now)
    {
        _openWaitSince=_preWaitSince=_awaySince=default;
        _lastProgressUtc=now;
        _lastInteractOffsetRaiseDispatchCount=_attempt.NativeDispatchCount;
        _goldWaitSince=now;
    }

    private OpStatus DeferSilver(string reason)
    {
        _attempt.SilverCapacityDeferred = true;
        _record?.Invoke("silver-overcap-deferred",new { _attempt.EntityId, reason, _attempt.NativeDispatchCount });
        EndTemporaryZeroOffset();
        return OpStatus.PolicySkipped;
    }

    private void BeginSilverRetry(DateTime now)
	{
		_openWaitSince = _preWaitSince = _awaySince = default;
		_lastProgressUtc = now;
		_lastInteractOffsetRaiseDispatchCount = _attempt.NativeDispatchCount;
		_record?.Invoke("silver-overcap-reopen", new { entityId = _attempt.EntityId, _attempt.NativeDispatchCount });
	}

	private OpStatus? TickPostVerifyMicroStep(in FloorFacts facts, INativeBoundary native, DateTime now, in OpAuthority authority)
	{
		NavigateOp? microStep = _postVerifyMicroStepNav;
		if (microStep == null)
		{
			return null;
		}
		if ((now - _postVerifyMicroStepStartedAtUtc).TotalSeconds >= PostFallbackVerifyTimeoutSeconds)
		{
			_postVerifyMicroStepNav = null;
			_postVerifyMicroStepStartedAtUtc = default(DateTime);
			Claim = MoveClaim.None;
			RecordFallbackState("post-fallback-sync-step-timeout", facts.PlayerPosition, _lastObservedChestPosition ?? _waypoint.Position);
			return null;
		}
		OpStatus status = microStep.Tick(in facts, native, now, in authority);
		if (status == OpStatus.Succeeded)
		{
			_postVerifyMicroStepNav = null;
			_postVerifyMicroStepStartedAtUtc = default(DateTime);
			Claim = MoveClaim.None;
			RecordFallbackState("post-fallback-sync-step-arrived", facts.PlayerPosition, _lastObservedChestPosition ?? _waypoint.Position);
			return null;
		}
		if (status == OpStatus.Failed || microStep.Failure.HasValue)
		{
			_postVerifyMicroStepNav = null;
			_postVerifyMicroStepStartedAtUtc = default(DateTime);
			Claim = MoveClaim.None;
			RecordFallbackState("post-fallback-sync-step-failed", facts.PlayerPosition, _lastObservedChestPosition ?? _waypoint.Position);
			return null;
		}
		Claim = microStep.Claim;
		return OpStatus.Running;
	}

	// HeldDt can be zero throughout verification. Count unpaused time even without a movement claim.
	private bool ChestProgressExpired(Vector3 player, DateTime now)
	{
		Vector3 delta = player - (_lastObservedChestPosition ?? _waypoint.Position);
		float distance = MathF.Sqrt(delta.X * delta.X + delta.Z * delta.Z);
		bool firstDispatch = !_observedDispatch && _attempt.NativeDispatchCount > 0;
		if (_lastProgressUtc == default || distance <= _bestDistance - 0.5f || firstDispatch)
		{
			_lastProgressUtc = now;
			_bestDistance = Math.Min(_bestDistance, distance);
			_observedDispatch |= firstDispatch;
		}
		return (now - _lastProgressUtc).TotalSeconds >= NoProgressSeconds;
	}

	private OpStatus ExhaustRecovery(string reason, Vector3 player, DateTime now)
	{
		StopUnreachableFallback();
		if (_attempt.Gold?.IsOwner(_attempt)==true)_attempt.Gold.Report(reason);
        _hoardChest?.MarkExhausted(reason, now);
		RecordFallbackState(reason, player, _lastObservedChestPosition ?? _waypoint.Position);
		return OpStatus.Failed;
	}

	private void ResetForReturn(INativeBoundary native, Vector3 player, Vector3 target)
	{
		EndTemporaryZeroOffset();
		ResetOrdinaryOffsetSearchWait();
		_clearingBlockingHostile = false;
		_clearingBlockingHostileStartedAtUtc = default;
		_postVerifyMicroStepNav = null;
		_postVerifyMicroStepStartedAtUtc = default;
		_postVerifyZeroOffsetSyncStepUsed = false;
		_postFallbackTemporaryZeroAttempted = false;
		_postFallbackVerifyStartedAtUtc = default;
		_ordinaryTempZeroRetried = false;
		_recoveryPhase = RecoveryPhase.Normal;
		_approachSeconds = 0;
		_bestDistance = float.PositiveInfinity;
		Exhaustion = null;
		native.ResetChestRegion();
		RecordFallbackState("chest-return-after-combat", player, target);
	}

	private OpStatus? VerifyPostFallback(in FloorFacts facts, INativeBoundary native, in ChestPositionObservation observation, ChestTargetVerb? arrived, DateTime now, ChestOffsetRaiseGateResult? gate)
	{
		Vector3 chestPosition = observation.Available ? observation.Position : (_lastObservedChestPosition ?? _waypoint.Position);
		if (_postFallbackVerifyStartedAtUtc == default(DateTime))
		{
			_postFallbackVerifyStartedAtUtc = now;
		}
		bool arrivedMatched = arrived.HasValue
			&& observation.Available
			&& arrived.Value.TargetId == observation.GameObjectId;
		bool inRange = observation.Available && observation.InRange;
		bool sightBlocked = observation.Available
			&& (observation.SightBlocked || observation.NormalSight == CombatSight.Blocked);
		bool sightUnknown = observation.Available
			&& (observation.NormalSight == CombatSight.Unknown
				|| (observation.HasYOffset && observation.OffsetSight == CombatSight.Unknown));
		bool directSafe = observation.Available
			&& inRange
			&& !sightBlocked
			&& !sightUnknown
			&& IsDirectInteractionSightSafe(observation);
		if (_clearingBlockingHostile && gate == ChestOffsetRaiseGateResult.Allowed)
		{
			// Grant a fresh verification window only on the transition out of clearing.
			_clearingBlockingHostile = false;
			_clearingBlockingHostileStartedAtUtc = default;
			_postFallbackTemporaryZeroAttempted = false;
			_postFallbackVerifyStartedAtUtc = now;
		}
		if (directSafe)
		{
			_clearingBlockingHostile = false;
			_recoveryPhase = RecoveryPhase.DirectInteract;
			RecordInteractionGate(facts, observation, arrivedMatched, "allow", "post-fallback-verified");
			RecordFallbackState("post-fallback-direct-interact", facts.PlayerPosition, chestPosition);
			return null;
		}
		if (!_temporaryZeroOffsetRequested && !_clearingBlockingHostile && inRange &&
            observation is { HasYOffset: true, WaitingForReply: false, OffsetSight: CombatSight.Blocked } &&
            gate is ChestOffsetRaiseGateResult.BlockedByHostile or ChestOffsetRaiseGateResult.Allowed &&
            IsRevealedHoard && _hoardStandAttempts < 3)
        {
            if (native.TryHoardStand(facts.PlayerPosition,chestPosition,observation.Range.Radius,_lastHoardStand,out var point) &&
                (!_firstHoardStand.HasValue || HoardAccess.Distance2(point,_firstHoardStand.Value)>.36f*.36f))
            {
                _firstHoardStand ??= point;
                _hoardStandAttempts++;
                _lastHoardStand = point;
                _postVerifyMicroStepNav = new NavigateOp(point, OpPriority, 1, 0.1f);
                _postVerifyMicroStepStartedAtUtc = now;
                _postFallbackVerifyStartedAtUtc = now;
                RecordFallbackState("hoard-offset-stand-" + _hoardStandAttempts,facts.PlayerPosition,chestPosition);
                return OpStatus.Running;
            }
            _hoardStandAttempts = 3;
        }
        if (!_temporaryZeroOffsetRequested && !_postFallbackTemporaryZeroAttempted
			&& TryBeginTemporaryZeroOffset(native, facts.InCombat, facts.PlayerDead, knownGate: gate))
		{
			_postFallbackTemporaryZeroAttempted = true;
			native.ResetChestRegion();
			RecordFallbackState("post-fallback-temp-zero", facts.PlayerPosition, chestPosition);
			RecordInteractionGate(facts, observation, arrivedMatched, "wait", "post-fallback-temp-zero-activated");
			if (!_postVerifyZeroOffsetSyncStepUsed
				&& native.TryFindNearbyStandPoint(facts.PlayerPosition, chestPosition, NearbyStandMinDistance, NearbyStandMaxDistance, out Vector3 nearbyPoint))
			{
				_postVerifyZeroOffsetSyncStepUsed = true;
				_postVerifyMicroStepNav = new NavigateOp(nearbyPoint, OpPriority, 1, 0.1f);
				_postVerifyMicroStepStartedAtUtc = now;
				Claim = MoveClaim.None;
				RecordFallbackState("post-fallback-zero-offset-sync-step", facts.PlayerPosition, chestPosition);
			}
			return OpStatus.Running;
		}
		double elapsed = (now - _postFallbackVerifyStartedAtUtc).TotalSeconds;
		if (sightBlocked && !_temporaryZeroOffsetRequested && gate != ChestOffsetRaiseGateResult.Allowed)
		{
            if (gate==ChestOffsetRaiseGateResult.BlockedByHostile && IsRevealedHoard &&
                native.HoardField is { } field && _hoardChest!=null)
            {
                if (_attempt.NativeDispatchCount!=0 || observation.WaitingForReply)
                    return ExhaustRecovery("hoard-await-receipt",facts.PlayerPosition,now);
                if (!inRange || !observation.HasYOffset || observation.NormalSight!=CombatSight.Clear ||
                    observation.OffsetSight!=CombatSight.Blocked || observation.GameObjectId==0 ||
                    Vector3.DistanceSquared(_waypoint.Position,chestPosition)>.25f ||
                    !MatchesRevealedChest(facts.Evidence,observation) ||
                    _pullStarts>=2 || !field.Observe(facts.PlayerPosition,chestPosition,0))
                    return ParkBlocked("no-safe-start",facts.PlayerPosition,now);
                _blockedCount=0;
                foreach(var enemy in field.Enemies) if(enemy.Blocks) ++_blockedCount;
                if (HoardAccess.Plan(field,facts.PlayerPosition,chestPosition) is not { } plan)
                    return ParkBlocked("no-isolated-stand",facts.PlayerPosition,now);
                _pullChest=observation.GameObjectId;
                _isolatedPull=new HoardPull(field,chestPosition,plan,now);
                _clearingBlockingHostile=true;
                ++_pullStarts;
                _record?.Invoke("hoard-clear-plan",new { chestId=_pullChest, targetId=plan.Target,
                    blockers=_blockedCount, lift=plan.Lift, height=plan.Height,
                    x=plan.Point.X,y=plan.Point.Y,z=plan.Point.Z,attempt=_pullStarts });
                return RunIsolatedPull(in facts,native,observation,gate,now);
            }
			if (gate == ChestOffsetRaiseGateResult.BlockedByHostile && TryClearHostileBlockingChestRaise(in facts, native, chestPosition, now))
			{
				return OpStatus.Running;
			}
			Failure = FailureKind.Unreachable;
			_recoveryPhase = RecoveryPhase.Exhausted;
			EndTemporaryZeroOffset();
			RecordInteractionGate(facts, observation, arrivedMatched, "reject", "post-fallback-sight-blocked");
			RecordFallbackState("post-fallback-rejected-blocked", facts.PlayerPosition, chestPosition);
			return OpStatus.Failed;
		}
		if (elapsed >= PostFallbackVerifyTimeoutSeconds)
		{
			Failure = FailureKind.Unreachable;
			_recoveryPhase = RecoveryPhase.Exhausted;
			EndTemporaryZeroOffset();
			string reason = sightBlocked ? "post-fallback-timeout-blocked"
				: (sightUnknown ? "post-fallback-timeout-sight-unknown"
					: (inRange ? "post-fallback-timeout-sight" : "post-fallback-timeout-out-of-range"));
			RecordInteractionGate(facts, observation, arrivedMatched, "reject", reason);
			RecordFallbackState("post-fallback-rejected-timeout", facts.PlayerPosition, chestPosition);
			return OpStatus.Failed;
		}
		string waitReason = sightBlocked ? "post-fallback-blocked-wait"
			: (sightUnknown ? "post-fallback-sight-unknown"
				: (inRange ? "post-fallback-sight-wait" : "post-fallback-out-of-range"));
		RecordInteractionGate(facts, observation, arrivedMatched, "wait", waitReason);
		RecordFallbackState("post-fallback-wait", facts.PlayerPosition, chestPosition);
		return OpStatus.Running;
	}

    private void EndIsolatedPull()
    {
        var job=_isolatedPull;
        if (job==null) return;
        _isolatedPull=null;
        _lastStep=null;
        _clearingBlockingHostile=false;
        _attackAnnounced=false;
        job.Dispose();
    }

    private OpStatus ParkBlocked(string reason,Vector3 player,DateTime now)
    {
        EndTemporaryZeroOffset();
        Claim=MoveClaim.None;
        Failure=FailureKind.Unreachable;
        _recoveryPhase=RecoveryPhase.Exhausted;
        bool parked=_hoardChest!=null && _attempt.NativeDispatchCount==0 && _hoardChest.Park(now,_blockedCount);
        RecordFallbackState(parked?"hoard-deferred":"hoard-final-stop",player,_waypoint.Position);
        _record?.Invoke("hoard-clear-stop",new {chestId=_hoardChest?.EntityId,reason,parked,
            blockers=_blockedCount,dispatches=_attempt.NativeDispatchCount,returnPass=_hoardChest?.Returned});
        return OpStatus.Failed;
    }

    // Observation uses the 64-bit object id; the floor tracker stores the entity id.
    // Resolve both through one snapshot, never by truncation or proximity alone.
    private bool MatchesRevealedChest(FloorObjectEvidenceSnapshot evidence,ChestPositionObservation observation)
    {
        if (_hoardChest==null || _hoardChest.EntityId==0 || evidence is not { Available:true }) return false;
        foreach (var chest in evidence.Chests)
        {
            var obj=chest.Object;
            if (obj.GameObjectId!=observation.GameObjectId || obj.EntityId!=_hoardChest.EntityId) continue;
            return chest.Kind==FloorChestKind.Banded && obj.IsTargetable &&
                Vector3.DistanceSquared(obj.Position,observation.Position)<=.25f;
        }
        return false;
    }

    private OpStatus RunIsolatedPull(in FloorFacts facts,INativeBoundary native,
        ChestPositionObservation sight,ChestOffsetRaiseGateResult? gate,DateTime now)
    {
        var job=_isolatedPull!;
        try
        {
            if (!sight.Available || sight.WaitingForReply || !IsRevealedHoard || sight.GameObjectId!=_pullChest ||
                !MatchesRevealedChest(facts.Evidence,sight) ||
                Vector3.DistanceSquared(sight.Position,_waypoint.Position)>.25f ||
                gate is null or ChestOffsetRaiseGateResult.Disabled or ChestOffsetRaiseGateResult.OnlyExcludedHostiles)
                return ParkBlocked("stale-chest-or-disabled",facts.PlayerPosition,now);
            var step=job.Step(facts.PlayerPosition,now,gate==ChestOffsetRaiseGateResult.Allowed ||
                !job.Raised && sight.InRange && IsDirectInteractionSightSafe(sight));
            if (_lastStep!=step)
            {
                _lastStep=step;
                _record?.Invoke("hoard-clear-step",new {chestId=_pullChest,target=job.Target,
                    step=step.ToString(),reason=job.Reason,height=job.Requested,lift=job.Raised});
            }
            switch(step)
            {
                case HoardStep.Move:
                    Claim=new MoveClaim(OpPriority,new GoToVerb(job.Destination,.2f),-1L);
                    break;
                case HoardStep.Fire:
                    if (!_attackAnnounced)
                    {
                        _attackAnnounced=true;
                        _record?.Invoke("hoard-clear-blocker",new {chestId=_pullChest,targetId=job.Target,
                            facts.PassageOpen,distance=Vector3.Distance(sight.Position,job.TargetPosition)});
                    }
                    Claim=new MoveClaim(OpPriority,new AttackTargetVerb(job.Target,job.TargetPosition)
                        { IsHoardBlocker=true },-1L);
                    break;
                case HoardStep.Return:
                    EndIsolatedPull();
                    if (!sight.InRange)
                    {
                        if (_recoveryReturns>=MaxRecoveryReturns)
                            return ParkBlocked("return-limit",facts.PlayerPosition,now);
                        ++_recoveryReturns;
                        ResetForReturn(native,facts.PlayerPosition,sight.Position);
                    }
                    else _postFallbackVerifyStartedAtUtc=now;
                    break;
                case HoardStep.Defer:
                    return ParkBlocked(job.Reason,facts.PlayerPosition,now);
            }
            return OpStatus.Running;
        }
        catch { EndIsolatedPull(); throw; }
    }

	private bool TryClearHostileBlockingChestRaise(in FloorFacts facts, INativeBoundary native, Vector3 chestPosition, DateTime now)
	{
		if (facts.InCombat || facts.PlayerDead || MechanicExecutionState.MovementBlocked)
		{
			return false;
		}
		if (!_clearingBlockingHostile)
		{
			_clearingBlockingHostileStartedAtUtc = now;
		}
		else if ((now - _clearingBlockingHostileStartedAtUtc).TotalSeconds >= ClearingBlockingHostileTimeoutSeconds)
		{
			_clearingBlockingHostile = false;
			_clearingBlockingHostileStartedAtUtc = default(DateTime);
			return false;
		}
		bool hoard = IsRevealedHoard;
        if (hoard && (!_lastChestObservation.Available || _lastChestObservation.WaitingForReply ||
            (!_clearingBlockingHostile && !_lastChestObservation.InRange) ||
            !_lastChestObservation.HasYOffset || _lastChestObservation.NormalSight != CombatSight.Clear ||
            _lastChestObservation.OffsetSight != CombatSight.Blocked)) return false;
        EnemyChaseTarget? blockingTarget = hoard
            ? native.HoardBlocker(facts.PlayerPosition,chestPosition,_hoardBlockerId)
            : native.ChaseTarget(facts.PlayerPosition, allowNewTargets: true);
		if (!blockingTarget.HasValue)
        {
            if (hoard) RecordFallbackState("hoard-no-safe-blocker",facts.PlayerPosition,chestPosition);
            _clearingBlockingHostile = false;
			_clearingBlockingHostileStartedAtUtc = default(DateTime);
			return false;
		}
		Vector3 mobPos = blockingTarget.Value.LivePosition;
		float clearRadiusSq = FlexibleDynamicOffsetPolicy.ChestBlockingHostileClearRadiusMeters * FlexibleDynamicOffsetPolicy.ChestBlockingHostileClearRadiusMeters;
		float pdx = mobPos.X - facts.PlayerPosition.X;
		float pdz = mobPos.Z - facts.PlayerPosition.Z;
		float cdx = mobPos.X - chestPosition.X;
		float cdz = mobPos.Z - chestPosition.Z;
		if (cdx * cdx + cdz * cdz > clearRadiusSq && (hoard || pdx * pdx + pdz * pdz > clearRadiusSq))
		{
			_clearingBlockingHostile = false;
			_clearingBlockingHostileStartedAtUtc = default(DateTime);
			return false;
		}
		_clearingBlockingHostile = true;
		if (hoard && _hoardBlockerId != blockingTarget.Value.GameObjectId)
        {
            _hoardBlockerId = blockingTarget.Value.GameObjectId;
            _record?.Invoke("hoard-clear-blocker", new { chestId = _lastChestObservation.GameObjectId,
                targetId = _hoardBlockerId, facts.PassageOpen, distance = MathF.Sqrt(cdx*cdx + cdz*cdz) });
        }
        Claim = new MoveClaim(OpPriority, new AttackTargetVerb(blockingTarget.Value.GameObjectId, mobPos,
            AllowUnaggroedRaise: !hoard) { IsHoardBlocker = hoard }, -1L);
		RecordFallbackState("clear-hostile-before-chest-raise", facts.PlayerPosition, chestPosition);
		return true;
	}

	private static bool IsDirectInteractionSightSafe(in ChestPositionObservation observation)
	{
		if (!observation.Available || observation.SightBlocked)
		{
			return false;
		}
		if (observation.NormalSight != CombatSight.Clear)
		{
			return false;
		}
		if (observation.HasYOffset && observation.OffsetSight != CombatSight.Clear)
		{
			return false;
		}
		return true;
	}

	private void GetChestPosition(out Vector3 chestPosition, out Vector3 playerPosition)
	{
		chestPosition = _lastObservedChestPosition ?? _waypoint.Position;
		playerPosition = _lastPlayerPosition;
	}

	private void RecordFallbackState(string reason, Vector3 playerPosition, Vector3 chestPosition)
	{
		if (_record == null)
		{
			return;
		}
		string key = $"{_recoveryPhase}|{reason}|{_temporaryZeroOffsetRequested}";
		if (string.Equals(key, _lastFallbackStateKey, StringComparison.Ordinal))
		{
			return;
		}
		_lastFallbackStateKey = key;
		_record("chest-fallback-state", new
		{
			chestId = _lastChestObservation.Available ? _lastChestObservation.GameObjectId : _attempt.EntityId,
			phase = _recoveryPhase.ToString(),
			recoveryReturns = _recoveryReturns,
			reason,
			temporaryZeroOffset = _temporaryZeroOffsetRequested,
			temporaryZeroOffsetReason = _lastTemporaryZeroOffsetReason,
			currentYOffset = CombatPositionNavigation.CurrentYOffset,
			normalSight = _lastChestObservation.NormalSight.ToString(),
			offsetSight = _lastChestObservation.OffsetSight.ToString(),
			startDistance = Vector3.Distance(_fallbackStartPosition, chestPosition),
			endDistance = Vector3.Distance(playerPosition, chestPosition),
			displacement = Vector3.Distance(playerPosition, _fallbackStartPosition)
		});
	}

	private void RecordInteractionGate(in FloorFacts facts, in ChestPositionObservation observation, bool arrivedMatched, string decision, string reason)
	{
		if (_record == null)
		{
			return;
		}
		string key = string.Join("|",
			decision,
			reason,
			observation.InRange,
			observation.SightBlocked,
			observation.NormalSight,
			observation.OffsetSight,
			arrivedMatched);
		if (string.Equals(key, _lastInteractionGateKey, StringComparison.Ordinal))
		{
			return;
		}
		_lastInteractionGateKey = key;
		_record("chest-interaction-gate", new
		{
			chestId = observation.Available ? observation.GameObjectId : _attempt.EntityId,
			distance = Vector3.Distance(facts.PlayerPosition, observation.Position),
			inRange = observation.InRange,
			sightBlocked = observation.SightBlocked,
			normalSight = observation.NormalSight.ToString(),
			offsetSight = observation.OffsetSight.ToString(),
			arrivedMatched,
			decision,
			reason
		});
	}

	private static HoardInterruptionFlags BuildInterruptionFlags(in FloorFacts facts, in OpAuthority authority)
	{
		HoardInterruptionFlags flags = HoardInterruptionFlags.None;
		if (facts.InCombat)
		{
			flags |= HoardInterruptionFlags.InCombat;
		}
		if (facts.PlayerDead)
		{
			flags |= HoardInterruptionFlags.PlayerDead;
		}
		if (MechanicExecutionState.ActionsBlocked)
		{
			flags |= HoardInterruptionFlags.ActionsBlocked;
		}
		if (MechanicExecutionState.MovementBlocked)
		{
			flags |= HoardInterruptionFlags.MovementBlocked;
		}
		if (authority.MaskedDt > 0f)
		{
			flags |= HoardInterruptionFlags.MaskedDt;
		}
		return flags;
	}

	private static bool ShouldPauseActiveTime(in FloorFacts facts)
	{
		return facts.InCombat || facts.PlayerDead || MechanicExecutionState.ActionsBlocked || MechanicExecutionState.MovementBlocked;
	}

	private static bool IsPaused(in FloorFacts facts, in OpAuthority authority)
	{
		return authority.MaskedDt > 0f || ShouldPauseActiveTime(in facts);
	}

	private void ShiftWaitTimers(DateTime now)
	{
		if (_pauseStartedAtUtc == default(DateTime))
		{
			return;
		}
		TimeSpan timeSpan = now - _pauseStartedAtUtc;
		if (!(timeSpan <= TimeSpan.Zero))
		{
			if (_silverWaitSince != default) _silverWaitSince += timeSpan;
        if (_goldWaitSince != default) _goldWaitSince += timeSpan;
			if (_lastProgressUtc != default)
			{
				_lastProgressUtc += timeSpan;
			}
			if (_clearingBlockingHostileStartedAtUtc != default)
			{
				_clearingBlockingHostileStartedAtUtc += timeSpan;
			}
			if (_openWaitSince != default(DateTime))
			{
				_openWaitSince += timeSpan;
			}
			if (_preWaitSince != default(DateTime))
			{
				_preWaitSince += timeSpan;
			}
			if (_awaySince != default(DateTime))
			{
				_awaySince += timeSpan;
			}
			if (_unreachableFallbackStartedAtUtc != default(DateTime))
			{
				_unreachableFallbackStartedAtUtc += timeSpan;
			}
			if (_postFallbackVerifyStartedAtUtc != default(DateTime))
			{
				_postFallbackVerifyStartedAtUtc += timeSpan;
			}
			if (_postVerifyMicroStepStartedAtUtc != default(DateTime))
			{
				_postVerifyMicroStepStartedAtUtc += timeSpan;
			}
		}
	}

	private bool IsBandedMissingCompletionCandidate(in FloorFacts facts)
	{
		if (_hoardChest == null || _waypoint.Kind != FloorChestKind.Banded)
		{
			return false;
		}
		if (_attempt.InteractionStartedAtUtc == default(DateTime))
		{
			return false;
		}
		if (facts.Evidence == null || !facts.Evidence.Available)
		{
			return false;
		}
		return Vector3.Distance(facts.PlayerPosition, _waypoint.Position) <= MissingDistanceLimit;
	}

	private bool TryConfirmBandedChestMissing(in FloorFacts facts, DateTime now)
	{
		if (!IsBandedMissingCompletionCandidate(in facts) || ShouldPauseActiveTime(in facts))
		{
			_missingSince = default(DateTime);
			return false;
		}
		FloorObjectEvidenceSnapshot evidence = facts.Evidence;
		long refreshSequence = evidence.RefreshSequence;
		if (_missingSince == default(DateTime))
		{
			_missingSince = now;
			_missingEvidenceSequence = refreshSequence;
			return false;
		}
		if (now - _missingSince < TimeSpan.FromSeconds(1.5))
		{
			return false;
		}
		if (refreshSequence <= _missingEvidenceSequence)
		{
			return false;
		}
		foreach (FloorChestEvidence chest in evidence.Chests)
		{
			if (chest.Kind == FloorChestKind.Banded && Vector3.DistanceSquared(chest.Object.Position, _waypoint.Position) <= 16f)
			{
				_missingSince = default(DateTime);
				return false;
			}
		}
		return true;
	}

	private bool OpenTimedOutForDirect(INativeBoundary native, in FloorFacts facts, in ChestPositionObservation observation, bool arrivedMatched, DateTime now)
	{
		bool wasDirect = _recoveryPhase == RecoveryPhase.DirectInteract;
		if (!OpenTimedOut(native, now))
		{
			return false;
		}
		if (wasDirect)
		{
			RecordInteractionGate(facts, observation, arrivedMatched, "reject", "direct-interact-timeout");
			RecordFallbackState("direct-interact-timeout", facts.PlayerPosition, observation.Available ? observation.Position : (_lastObservedChestPosition ?? _waypoint.Position));
		}
		return true;
	}

	private bool OpenTimedOut(INativeBoundary native, DateTime now)
	{
		if (_pauseStartedAtUtc != default(DateTime))
		{
			return false;
		}
		if (_openWaitSince == default(DateTime) || (now - _openWaitSince).TotalSeconds <= (double)native.ChestOpenTimeoutSeconds(_waypoint))
		{
			return false;
		}
		Failure = _recoveryPhase == RecoveryPhase.DirectInteract ? FailureKind.Unreachable : FailureKind.Terminal;
		if (_recoveryPhase == RecoveryPhase.DirectInteract)
		{
			_recoveryPhase = RecoveryPhase.Exhausted;
		}
		return true;
	}
}
