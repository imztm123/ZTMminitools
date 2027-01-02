// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-22.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Types;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Dalamud.Coord;
using DeepDungeon.Fsd.Dalamud.Encounter;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;
using DeepDungeon.Fsd.Dalamud.Runtime.Helpers;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

internal sealed class CombatPositionRecoveryController(RunContext context, EnemyChaseHelper chase, RunFloorTelemetryTrace? telemetry, CombatActionEvidence actionEvidence, Action<string> setStatus, Action<string, object> record)
{
	private ulong _id;

	private uint _entityId;

	private uint _hp;

	private bool _aggroObserved;

	private DateTime _lastUpdate;

	private Vector3 _lastPosition;
	private Vector3 _diagPlayerPosition;
	private Vector3 _diagTargetPosition;
	private float _diagRange;

	private TimeSpan _stalledMovementTime;

	private bool _recovering;
    private DateTime _outputMoveUntil;

    internal bool RequestOutputMove(NavigationSurface surface, ulong target, Vector3 player, DateTime now)
    {
        if (target != _id || _trapLocked) return false;
        // Reuse the normal attack-region search, not a direct movement command.
        _outputMoveUntil = now.AddSeconds(2);
        surface.FailedStands.Reject(target,player);
        surface.AttackRegion.Reject(player);
        _window.Interrupt();
        return true;
    }

	private CombatAttackWindow _window;
	private string _raiseDecision = "not-attempted";

	private bool _wasDriving;

	private int _failures;


	private bool _suspended;
	private bool _combatRaiseLease;

	private bool _allowImmediateUnaggroedRaise;
	private float _combatLeaseTarget;
	private float _combatBaseOffset;
	private CombatOffsetLeasePhase _combatRaisePhase;
	private bool _suppressLeaseReleaseOnSuspend;
	private DateTime _fallbackEnteredAtUtc;
	private Vector3 _fallbackEnteredPlayerPos;
	private Vector3 _fallbackEnteredTargetPos;
	private bool _fallbackEnteredFromStall;
	private DateTime _lastActionEvidenceStepAtUtc;
	private DateTime _offsetRegionSearchStartedAtUtc;
	private ulong _offsetRegionSearchTargetId;


	private readonly PartnerStallGuard _partnerStall = new();
	private readonly CombatAttackNoProgressTracker _attackNoProgress = new CombatAttackNoProgressTracker();

	private readonly CombatPullRecoveryState _pullRecovery = new CombatPullRecoveryState();
    private readonly RangedSpacing _spacing = new();

	private DateTime _pullProgressLoggedAtUtc;

	private DateTime _availabilitySnapshotAt = DateTime.MinValue;

	private readonly Dictionary<ulong, (bool Alive, bool Targetable, uint Hp, Vector3 Position)> _availabilitySnapshot = new();

	internal ulong BlockedAggroId { get; private set; }

	internal void Suspend()
	{
		_partnerStall.Reset();
		if (!_suppressLeaseReleaseOnSuspend)
		{
			ReleaseCombatRaise();
			_suspended = true;
			_lastActionEvidenceStepAtUtc = default;
		}
		_offsetRegionSearchStartedAtUtc = default;
		_offsetRegionSearchTargetId = 0uL;
		_window.Interrupt();
		_wasDriving = false;
		_pullRecovery.HandleAttackSuspended();
	}

	internal void ResetPullRecovery(string reason = "manual")
	{
		ReleaseCombatRaise();
		_offsetRegionSearchStartedAtUtc = default;
		_offsetRegionSearchTargetId = 0uL;
		context.PullResets.Reset();
        bool hadState = _pullRecovery.HasTransientState;
		_pullRecovery.ClearAll();
		_availabilitySnapshotAt = DateTime.MinValue;
		_availabilitySnapshot.Clear();
		BlockedAggroId = 0uL;
		_recovering = false;
		_window.Interrupt();
		if (hadState)
		{
			record("combat-pull-reset", new
			{
				floor = context.Duty.Floor,
				reason,
				currentYOffset = CombatPositionNavigation.CurrentYOffset,
				temporaryZeroUsed = false
			});
		}
	}

	internal void CancelPullMotionKeepCooldowns(string reason = "external-cancel")
	{
		if (_pullRecovery.SuppressAttackSuspendedReset)
		{
			return;
		}
		if (_pullRecovery.Phase == CombatPullPhase.Idle)
		{
			return;
		}
		_pullRecovery.CancelMotionKeepCooldowns();
		BlockedAggroId = 0uL;
		record("combat-pull-motion-cancelled", new
		{
			floor = context.Duty.Floor,
			reason,
			currentYOffset = CombatPositionNavigation.CurrentYOffset,
			temporaryZeroUsed = false
		});
	}

	internal bool IsPullCooldownActive(ulong targetId, Vector3 currentPosition, DateTime now)
	{
		return _pullRecovery.IsCooldownActive(targetId, currentPosition, now);
	}

	internal bool IsPullTargetUnavailable(ulong targetId, Vector3 currentPosition, DateTime now)
	{
		return _pullRecovery.IsTargetUnavailable(targetId, currentPosition, now);
	}

	internal bool IsPullTargetUnavailable(ulong targetId, DateTime now)
	{
		if (targetId == 0L)
		{
			return false;
		}
		EnsureAvailabilitySnapshot(now);
		if (!_availabilitySnapshot.TryGetValue(targetId, out var snapshot)
			|| !ShouldKeepPullState(found: true, snapshot.Alive, snapshot.Targetable, snapshot.Hp))
		{
			_pullRecovery.ForgetTarget(targetId);
			return false;
		}
		// A live but temporarily untargetable actor keeps its cooldown/exhausted state.
		return _pullRecovery.IsTargetUnavailable(targetId, snapshot.Position, now);
	}

	internal static bool ShouldKeepPullState(bool found, bool alive, bool targetable, uint hp)
	{
		// Targetable is intentionally not required: live-but-temporarily-untargetable
		// actors must not lose their cooldown/exhausted record.
		return found && alive && hp > 0;
	}

	private void EnsureAvailabilitySnapshot(DateTime now)
	{
		if (_availabilitySnapshotAt == now)
		{
			return;
		}
		_availabilitySnapshotAt = now;
		_availabilitySnapshot.Clear();
		foreach (IGameObject gameObject in Service.GameObjects)
		{
			if (gameObject is IBattleChara battleChara)
			{
				_availabilitySnapshot[battleChara.GameObjectId] =
					(!battleChara.IsDead, battleChara.IsTargetable, battleChara.CurrentHp, battleChara.Position);
			}
		}
	}

	internal bool ShouldExcludeBlockedAggro(
		ulong blockedAggroId,
		Vector3 player,
		float range,
		DateTime now)
	{
		bool hasYOffset = CombatPositionNavigation.HasYOffset(CombatPositionNavigation.CurrentYOffset);
		if (hasYOffset || blockedAggroId == 0L)
		{
			return false;
		}
		bool hasAlternative = HasAlternativeAggroTarget(blockedAggroId, player, range, now);
		return CombatPullRecoveryState.ShouldExcludeBlockedAggro(false, blockedAggroId, hasAlternative);
	}

	// CN Status marks 1092 and 1060 as permanent floor effects.
	internal static bool IsTemporaryActionLock(uint id, float remaining) =>
		remaining is > 0 and <= 120 &&
		id is 5 or 4210 or 6 or 213 or 620 or 5188 or 7 or 1347 or 4470 or 439 or 441 or 1101 or 2671 or 1546 or 3502 or 4586
            // Petrification / Stone Curse. Gradual Petrification still allows attacks.
            or 1 or 610 or 1511 or 3007 or 4445 or 4891 or 437 or 1417 or 4537 or 5058
            // Action-locking Stun, Daze, Sleep, Terror and involuntary movement.
            or 2 or 142 or 149 or 1343 or 1513 or 1522 or 2656 or 2953 or 3408 or 3465 or 4163 or 4374 or 4378 or 4433 or 5043 or 5411 or 5803
            or 4 or 3 or 926 or 1348 or 1510 or 1596 or 2983 or 3466 or 4894 or 66 or 3942
            or 11 or 1047 or 1283 or 296 or 4167 or 227 or 823 or 991 or 1389 or 3024 or 3363 or 3624
            // Deep Freeze, Down for the Count and action-locking Fetters.
            or 487 or 1254 or 1731 or 1758 or 2252 or 2658 or 3219 or 3287 or 3479 or 3480 or 3481 or 3519 or 4150
            or 625 or 774 or 783 or 1963 or 2408 or 2910 or 2961 or 3165 or 3908 or 4132 or 4350
            or 504 or 510 or 667 or 668 or 770 or 800 or 822 or 901 or 1399 or 1460 or 1477 or 1497 or 1614 or 1757 or 1849 or 2286 or 2407 or 3324 or 3421 or 3552 or 4578 or 5349;

	private bool _trapLocked;
    internal bool ActionLocked => _trapLocked;
	private bool HoldForTrap(NavigationSurface surface, DateTime now)
	{
		bool locked = false;
		if (!context.Duty.IsBossFloor && Service.LocalPlayer is { IsDead: false } player)
		{
			foreach (var status in player.StatusList)
			{
				if (!IsTemporaryActionLock(status.StatusId, status.RemainingTime)) continue;
				locked = true;
				break;
			}
		}
		if (!locked && !_trapLocked) return false;
		if (locked && !_trapLocked)
		{
			// Releasing the combat override restores the normal mob floor (-7 m)
			// without enabling offsets on ground jobs or changing user settings.
			ReleaseCombatRaise();
			_pullRecovery.CancelMotionKeepCooldowns();
			CancelAttackPreservingLease(surface, _id);
		}
		_trapLocked = locked;
		_lastUpdate = now;
		_window.Interrupt();
		_lastActionEvidenceStepAtUtc = default;
		_offsetRegionSearchStartedAtUtc = default;
		_wasDriving = false;
		ResetAttackRecoveryTimers(_id);
		return locked;
	}

	internal void ObserveTargetEngagement(NavigationSurface surface)
	{
		if (!Service.Condition[ConditionFlag.InCombat] && _pullRecovery.HasTransientState)
		{
			_pullRecovery.ClearAll();
			CancelSurfaceNavigation(surface, 0uL);
		}
		if (_id == 0L || _suspended)
		{
			return;
		}
		if (Service.GameObjects.SearchById(_id) is not IBattleChara current
			|| current.IsDead || current.CurrentHp == 0)
		{
			ReleaseCombatRaise();
			ulong missingId = _id;
			_pullRecovery.ForgetTarget(missingId);
			if (BlockedAggroId == missingId)
			{
				BlockedAggroId = 0uL;
			}
			CancelSurfaceNavigation(surface, missingId);
			_id = 0uL;
			_recovering = false;
			_window.Interrupt();
			return;
		}
		if (!context.Duty.IsBossFloor && !context.MayAttackClearingTarget(current, CombatTargetingHelpers.CombatActive(), context.Duty.PassageOpen))
		{
			DropInvalidTarget(surface);
			return;
		}
		if (_combatRaiseLease && !CanRaiseCurrentTarget())
		{
			ReleaseCombatRaise();
			CancelAttackPreservingLease(surface, _id);
			ResetAttackRecoveryTimers(_id);
		}
		if (HoldForTrap(surface, DateTime.UtcNow)) return;
		bool? flag = EnemyChaseHelper.ReadAggro(_entityId);
		if (flag == true && !CombatTargetingHelpers.IsFighting(current)) flag = false;
		if (!flag.HasValue)
		{
			return;
		}
		if (flag == true)
		{
			_aggroObserved = true;
		}
		else if (_aggroObserved)
		{
			DropInvalidTarget(surface);
		}
	}

	internal NavOutcome Navigate(NavigationSurface surface, IBattleChara target, Vector3 player, Vector3 targetPosition, float range, DateTime now, bool allowImmediateUnaggroedRaise = false, bool proactivePull = false)
	{
		_diagPlayerPosition = player;
		_diagTargetPosition = targetPosition;
		_diagRange = range;
		_allowImmediateUnaggroedRaise = allowImmediateUnaggroedRaise;
		ulong gameObjectId = target.GameObjectId;
		if (!context.Duty.IsBossFloor && !context.MayAttackClearingTarget(target, CombatTargetingHelpers.CombatActive(), context.Duty.PassageOpen))
		{
			if (_id != 0) DropInvalidTarget(surface);
			else surface.CancelAttack(gameObjectId);
			return NavOutcome.Pending;
		}
		if (gameObjectId != _id || !IsFlexibleDynamicOffsetEnabled)
		{
			ReleaseCombatRaise();
		}
		if (gameObjectId != _id)
		{
			_pullRecovery.CancelMotionKeepCooldowns();
			_partnerStall.Reset();
			_id = gameObjectId;
			_entityId = target.EntityId;
			_hp = target.CurrentHp;
			_aggroObserved = CombatTargetingHelpers.IsEngaged(target);
			_lastUpdate = now;
			surface.FailedStands.Clear();
			_stalledMovementTime = default;
			_recovering = _wasDriving = false;
			_lastPosition = player;
			_window.Interrupt();
			_lastActionEvidenceStepAtUtc = default;
			_attackNoProgress.Reset(gameObjectId);
		}
		if (_suspended)
		{
			_lastUpdate = now;
			_suspended = false;
			ObserveTargetEngagement(surface);
			if (_id == 0L)
			{
				return NavOutcome.Pending;
			}
		}
		if (HoldForTrap(surface, now))
		{
			_hp = target.CurrentHp;
			return NavOutcome.Pending;
		}
		bool targetAggroed = CombatTargetingHelpers.IsEngaged(target);
		if (targetAggroed)
		{
			_aggroObserved = true;
		}
		bool targetHpDropped = target.CurrentHp < _hp;
		if (CombatOffsetRaisePolicy.ShouldReleasePullAggroLease(_combatRaisePhase, targetAggroed, targetHpDropped))
		{
			ReleaseCombatRaise();
			CancelAttackPreservingLease(surface, gameObjectId);
			ResetAttackRecoveryTimers(gameObjectId);
			_hp = target.CurrentHp;
			_lastUpdate = now;
			CombatAttackCheck deepCheck = CombatPositionNavigation.CheckAttack(player, targetPosition, range);
			if (!deepCheck.Allowed
				&& CombatPositionNavigation.HasYOffset(CombatPositionNavigation.CurrentYOffset)
				&& !surface.NeedsSafetyPlan
				&& TryStartPullRecovery(surface, target, player, targetPosition, range, now))
			{
				return NavOutcome.Pending;
			}
		}
		else if (_combatRaisePhase == CombatOffsetLeasePhase.FallbackKill
			&& _combatBaseOffset < CombatOffsetRaisePolicy.RaiseOffset
			&& CombatOffsetRaisePolicy.CanReturnFromFallbackKill(
				now - _fallbackEnteredAtUtc,
				XZDistance(player, _fallbackEnteredPlayerPos),
				XZDistance(targetPosition, _fallbackEnteredTargetPos),
				_fallbackEnteredFromStall)
			&& CombatPositionNavigation.CheckAttack(player, targetPosition, range, _combatBaseOffset, 0f, 0f).Allowed)
		{
			float returnedOffset = _combatBaseOffset;
			ReleaseCombatRaise();
			CancelAttackPreservingLease(surface, gameObjectId);
			ResetAttackRecoveryTimers(gameObjectId);
			Service.Log?.Info($"[FixedParty] combat fallback-kill returned to deep offset={returnedOffset:F1}");
		}
		if (_pullRecovery.Phase != CombatPullPhase.Idle && _pullRecovery.TargetId == gameObjectId)
		{
			_hp = target.CurrentHp;
			return UpdatePullRecovery(surface, target, player, targetPosition, range, now);
		}
		if (context.PullResets.Drops>0 && RetryResetPull(surface,target,player,targetPosition,range,now) is { } retry)
            return retry;
        bool canReposition = CombatAttackWindow.CanReposition(proactivePull && !context.HasHoardBlocker && !allowImmediateUnaggroedRaise,
			context.Duty.IsBossFloor, _aggroObserved || CombatTargetingHelpers.IsFighting(target) ||
			CombatTargetingHelpers.CombatActive(), context.Duty.PassageOpen, range);
		if (!canReposition && (now >= _outputMoveUntil || surface.NeedsSafetyPlan || !CombatTargetingHelpers.IsFighting(target) ||
            targetHpDropped || surface.AttackRegion.Unreachable)) surface.FailedStands.Clear();
		bool needsSafetyPlan = surface.NeedsSafetyPlan;
        if (!needsSafetyPlan && !_combatRaiseLease && !_recovering && !context.Duty.IsBossFloor &&
            targetAggroed && target is IBattleNpc mob && range >= 12 && !context.HasHoardBlocker &&
            _spacing.TrySpace(surface, mob, player, range, context.Duty.DungeonId, context.Duty.Floor, now,
                (context.Encounters as EncounterMechanicHost)?.Gaze, record))
        {
            _window.Interrupt();
            _lastUpdate = now;
            _hp = target.CurrentHp;
            return NavOutcome.Moving;
        }
        _spacing.Interrupt();
		NavigationState navigationState = surface.NavigateToAttack(gameObjectId, targetPosition, player, range);
		NavigationRegionGoal attackRegion = surface.AttackRegion;
		TimeSpan timeSpan = TimeSpan.FromSeconds(Math.Clamp((now - _lastUpdate).TotalSeconds, 0.0, 0.5));
		_lastUpdate = now;
		bool inCombat = Service.Condition[ConditionFlag.InCombat];
		if (targetHpDropped)
		{
			_pullRecovery.OnTargetProgress(gameObjectId);
			if (BlockedAggroId == gameObjectId)
			{
				BlockedAggroId = 0uL;
			}
			_window.Interrupt();
			surface.FailedStands.Clear();
			_attackNoProgress.Reset(gameObjectId);
			if (_recovering)
			{
				record("sight-recovery-completed", new
				{
					targetId = gameObjectId,
					reason = "target-hp-progress"
				});
				_recovering = false;
				attackRegion.ClearRejected();
			}
			timeSpan = default;
		}
		_hp = target.CurrentHp;
		if (attackRegion.Holding || Vector3.DistanceSquared(player, _lastPosition) > 0.04f)
		{
			_stalledMovementTime = default;
			_lastPosition = player;
		}
		int num;
		if (attackRegion.Holding && target.IsTargetable && !needsSafetyPlan && !MechanicExecutionState.ActionsBlocked
            && context.Encounters is not EncounterMechanicHost { GazeTurn: not null }
            && context.Encounters is not EncounterMechanicHost { WaitingForSerenity: true })
		{
			IGameObject? target2 = Service.TargetManager.Target;
			num = ((target2 != null && target2.GameObjectId == gameObjectId) ? 1 : 0);
		}
		else
		{
			num = 0;
		}
		bool flag = (byte)num != 0;
        if (inCombat && !context.Duty.IsBossFloor && (Service.Condition[ConditionFlag.Casting] ||
            Service.LocalPlayer?.IsCasting == true || MechanicExecutionState.MovementBlocked))
            flag = false;
		// The safety planner has already run. A failed party buff cannot justify moving
		// the player vertically or rejecting the monster's stand.
		bool partnerWindow = flag && !inCombat && !targetAggroed && !targetHpDropped &&
			!_aggroObserved && !context.Duty.IsBossFloor && context.FarmingPlan?.IsTeam == true &&
			Service.LocalPlayer is { IsDead: false, IsCasting: false } dancer && dancer.ClassJob.RowId == 38 &&
			!MechanicExecutionState.MovementBlocked && !Service.Condition[ConditionFlag.Casting] &&
			!Service.Condition[ConditionFlag.Casting87];
		if (!partnerWindow)
		{
			if (_partnerStall.Holding) _window.Interrupt();
			_partnerStall.Reset();
		}
		_window.Observe(flag, now, timeSpan);
		if (partnerWindow && _window.ContinuousSince != default && _window.Elapsed.TotalSeconds >= 1.5)
		{
			var response = _partnerStall.Check(context, actionEvidence, gameObjectId, _window.ContinuousSince, now, record);
			if (response != PartnerResponse.None)
			{
				_wasDriving = false;
				_stalledMovementTime = default;
				if (response != PartnerResponse.Hold) _window.Interrupt();
				// A release starts a fresh observation window. Neither DDH's target
				// choice nor the rotation's partner/skill choice is changed here.
				return NavOutcome.Arrived;
			}
		}
		if (inCombat)
		{
			_attackNoProgress.Reset(gameObjectId);
		}
		bool hasOffsetOrLease = _combatRaiseLease || CombatPositionNavigation.CurrentYOffset < CombatOffsetRaisePolicy.RaiseOffset;
		if (hasOffsetOrLease && flag && _window.ContinuousSince != default(DateTime)
			&& now - _window.ContinuousSince >= TimeSpan.FromSeconds(2.5)
			&& (_lastActionEvidenceStepAtUtc == default(DateTime) || now - _lastActionEvidenceStepAtUtc >= TimeSpan.FromSeconds(3.0)))
		{
			DateTime checkSince = _lastActionEvidenceStepAtUtc > _window.ContinuousSince
				? _lastActionEvidenceStepAtUtc
				: _window.ContinuousSince;
			if (actionEvidence != null && actionEvidence.HasUnansweredTargetedActionsSince(gameObjectId, checkSince, minCalls: 2))
			{
				_lastActionEvidenceStepAtUtc = now;
				// If a mimic blocks raising, keep the stall timer alive so the
				// region search rejects this spot and moves at the original depth.
				if (AdvanceOffsetOnStall(surface, out _))
				{
					return NavOutcome.Pending;
				}
			}
		}
		bool rejectedAction = hasOffsetOrLease && flag && _window.Elapsed >= CombatOffsetRaisePolicy.OffsetActionRejectedLimit
			&& actionEvidence != null && actionEvidence.HasRejectedTargetedActionSince(gameObjectId, _window.StartedAt);
		TimeSpan timeSpan2 = CombatOffsetRaisePolicy.GetNoProgressLimit(
			hasOffsetOrLease,
			_recovering,
			rejectedAction,
			CombatPositionPolicy.UnknownNoProgressLimit,
			TimeSpan.FromSeconds(6L));
		if (flag && _window.Elapsed >= timeSpan2)
		{
            // A confirmed self-only sequence is not a failed line-of-sight attack.
            // Let the output watchdog act without repeated vertical steps or micromoves.
            if (inCombat && !context.Duty.IsBossFloor && actionEvidence != null &&
                Service.LocalPlayer is {IsDead:false} self &&
                actionEvidence.ReadOutput(gameObjectId,self.EntityId,now.AddSeconds(-8)).SelfLoop)
            {
                _window.Interrupt();
                return NavOutcome.Arrived;
            }
			if (AdvanceOffsetOnStall(surface, out bool otherUntried)) return NavOutcome.Pending;
			if (_recovering)
			{
				bool unanswered = actionEvidence?.HasUnansweredTargetedActionsSince(gameObjectId, _window.ContinuousSince, requireSent: true) == true;
				bool switchTarget = CombatAttackWindow.ShouldSwitch(canReposition, CombatPositionNavigation.CurrentYOffset, otherUntried, unanswered,
					surface.FailedStands.Repositioned(gameObjectId, player));
				record("sight-recovery-position-rejected", new
				{
					currentYOffset = CombatPositionNavigation.CurrentYOffset,
					combatRaiseLease = _combatRaiseLease,
					combatRaisePhase = _combatRaisePhase.ToString(),
					flexibleDynamicOffset = IsFlexibleDynamicOffsetEnabled,
					raiseDecision = _raiseDecision,
					attackSeconds = _window.Elapsed.TotalSeconds,
					targetId = gameObjectId,
					canReposition, unanswered, switchTarget,
					playerPos = Position(player), targetPos = Position(targetPosition),
					reason = "attack-no-progress"
				});
				if (switchTarget)
					return FailTarget(surface, "unanswered-after-reposition", _hp);
				if (_attackNoProgress.RecordRejection(gameObjectId, inCombat, targetHpDropped, targetChanged: false))
				{
					int rejectCount = _attackNoProgress.Rejections;
					record("combat-attack-no-progress-exhausted", new
					{
						currentYOffset = CombatPositionNavigation.CurrentYOffset,
						combatRaiseLease = _combatRaiseLease,
						combatRaisePhase = _combatRaisePhase.ToString(),
						flexibleDynamicOffset = IsFlexibleDynamicOffsetEnabled,
						raiseDecision = _raiseDecision,
						attackSeconds = _window.Elapsed.TotalSeconds,
						targetId = gameObjectId,
						rejectCount, unanswered, canReposition,
						reason = "attack-no-progress-exhausted"
					});
					_attackNoProgress.Reset(gameObjectId);
					return FailTarget(surface, "attack-no-progress-exhausted", _hp);
				}
			}
			else
			{
				RecordStalledAttack(target, player, attackRegion.Holding, now);
				telemetry?.ObserveStalledEngageRecoveryStarted();
				record("sight-recovery-started", new
				{
					currentYOffset = CombatPositionNavigation.CurrentYOffset,
					combatRaiseLease = _combatRaiseLease,
					combatRaisePhase = _combatRaisePhase.ToString(),
					flexibleDynamicOffset = IsFlexibleDynamicOffsetEnabled,
					raiseDecision = _raiseDecision,
					attackSeconds = _window.Elapsed.TotalSeconds,
					targetId = gameObjectId,
					reason = "no-target-progress",
					failures = _failures
				});
			}
			_recovering = true;
			_window.Interrupt();
			if (canReposition)
				surface.FailedStands.Reject(gameObjectId, player);
			NavigationPath path = attackRegion.Path;
			if ((object)path != null)
			{
				attackRegion.Reject(path.Points[^1]);
			}
			attackRegion.Reject(player);
		}
		bool flag2 = navigationState == NavigationState.Moving && surface.InputEnabled && !needsSafetyPlan;
		if (flag2 && _wasDriving)
		{
			_stalledMovementTime += timeSpan;
		}
		_wasDriving = flag2;
		bool flag3 = flag2 && _stalledMovementTime >= CombatPositionPolicy.AttemptLimit;
		bool offsetRegionSearchActive = !needsSafetyPlan
			&& CombatPositionNavigation.CurrentYOffset < CombatOffsetRaisePolicy.RaiseOffset
			&& !attackRegion.Holding
			&& !attackRegion.Unreachable
			&& (attackRegion.Searching || string.Equals(surface.Failure, "region-search", StringComparison.Ordinal));
		bool regionSearchTimedOut = false;
		if (offsetRegionSearchActive)
		{
			if (_offsetRegionSearchTargetId != gameObjectId || _offsetRegionSearchStartedAtUtc == default(DateTime))
			{
				_offsetRegionSearchTargetId = gameObjectId;
				_offsetRegionSearchStartedAtUtc = now;
			}
			else if (now - _offsetRegionSearchStartedAtUtc >= CombatOffsetRaisePolicy.OffsetRegionSearchLimit)
			{
				regionSearchTimedOut = true;
			}
		}
		else
		{
			_offsetRegionSearchStartedAtUtc = default;
			_offsetRegionSearchTargetId = 0uL;
		}
		if (regionSearchTimedOut)
		{
			_offsetRegionSearchStartedAtUtc = default;
			_offsetRegionSearchTargetId = 0uL;
			if (!targetAggroed)
			{
				return FailTarget(surface, "offset-region-search-timeout", _hp);
			}
			if (_combatRaisePhase == CombatOffsetLeasePhase.FallbackKill && _combatLeaseTarget < 0f)
			{
				StepCombatRaiseShallower(surface, "fallback-kill-search-timeout", fastStallStep: true);
				return NavOutcome.Pending;
			}
			if (CombatPositionNavigation.HasYOffset(CombatPositionNavigation.CurrentYOffset)
				&& TryStartPullRecovery(surface, target, player, targetPosition, range, now))
			{
				return NavOutcome.Pending;
			}
		}
		bool pullEligible = attackRegion.Unreachable
			&& EnemyChaseHelper.IsAggroedToPlayer(_entityId)
			&& CombatPositionNavigation.HasYOffset(CombatPositionNavigation.CurrentYOffset)
			&& !needsSafetyPlan;
		if (_pullRecovery.ObserveAttackBlocked(gameObjectId, pullEligible, attackRegion.Searching, now)
			&& TryStartPullRecovery(surface, target, player, targetPosition, range, now))
		{
			return NavOutcome.Pending;
		}
		if (!needsSafetyPlan && ((attackRegion.Unreachable || navigationState == NavigationState.Failed) | flag3))
		{
			string text = (attackRegion.Unreachable ? "no-reachable-standing-position" : (surface.Failure ?? "combat-position-no-progress"));
			if (!EnemyChaseHelper.IsAggroedToPlayer(_entityId))
			{
				return FailTarget(surface, text, _hp);
			}
			if (_combatRaisePhase == CombatOffsetLeasePhase.FallbackKill && _combatLeaseTarget < 0f)
			{
				StepCombatRaiseShallower(surface, "fallback-kill-unreachable");
				return NavOutcome.Pending;
			}
			string obj = "已交战，等待可攻击站位：" + text;
			if (BlockedAggroId != gameObjectId)
			{
				BlockedAggroId = gameObjectId;
				_failures++;
				record("combat-position-blocked", new
				{
					targetId = gameObjectId,
					reason = text,
					hp = _hp,
					failures = _failures
				});
			}
			if (flag3)
			{
				_stalledMovementTime = default;
				surface.CancelAttack(gameObjectId);
			}
			setStatus(obj);
			return NavOutcome.Pending;
		}
		if (BlockedAggroId == gameObjectId && navigationState == NavigationState.Arrived)
		{
			BlockedAggroId = 0uL;
		}
		if (navigationState != NavigationState.Arrived)
		{
			return NavOutcome.Moving;
		}
		return NavOutcome.Arrived;
	}

	private NavOutcome? RetryResetPull(NavigationSurface surface,IBattleChara target,Vector3 player,
        Vector3 position,float range,DateTime now)
    {
        var guard=context.PullResets;
        ulong id=target.GameObjectId;
        bool idle=!context.Duty.IsBossFloor && !context.Duty.PassageOpen && !context.HasHoardBlocker &&
            !surface.NeedsSafetyPlan && !_combatRaiseLease && !_trapLocked && !_recovering &&
            context.Encounters is not EncounterMechanicHost { GazeTurn:not null } &&
            context.Encounters is not EncounterMechanicHost { WaitingForSerenity:true } &&
            !MechanicExecutionState.ActionsBlocked && !MechanicExecutionState.MovementBlocked &&
            !CombatTargetingHelpers.IsFighting(target) && !CombatTargetingHelpers.CombatActive() &&
            Service.LocalPlayer is { IsCasting:false, IsDead:false } && !Service.Condition[ConditionFlag.Casting];
        int drops=guard.Drops;
        var action=guard.Next(id,target.EntityId,now,player,target.Position,target.CurrentHp,target.MaxHp,range,idle);
        if (action==ResetPullAction.None) return null;
        if (action!=ResetPullAction.Hold)
            record("combat-reset-recovery",new { floor=context.Duty.Floor,targetId=id,target.NameId,
                target.CurrentHp,target.MaxHp,drops,action=action.ToString(),player=Position(player),
                mob=Position(target.Position),offset=CombatPositionNavigation.CurrentYOffset });
        if (action==ResetPullAction.Release) return null;
        if (action==ResetPullAction.Reposition)
        {
            context.CombatAssist.Suspend();
            surface.AttackRegion.Reject(player);
            _window.Interrupt();
        }
        if (action!=ResetPullAction.Cooldown)
        {
            // The same attack-region solver performs ground, reach and line-of-sight
            // checks. The rejection applies only to this neutral retry during this call.
            NavigationState state;
            surface.FailedStands.Retry=guard;
            try { state=surface.NavigateToAttack(id,position,player,range); }
            finally { surface.FailedStands.Retry=null; }
            if (!surface.AttackRegion.Unreachable && state is not (NavigationState.Failed or NavigationState.StuckGiveUp))
                return state==NavigationState.Moving ? NavOutcome.Moving : NavOutcome.Pending;
            guard.Defer(id,now);
            record("combat-reset-unreachable",new {targetId=id,state=state.ToString()});
        }
        context.CombatAssist.Suspend();
        DropInvalidTarget(surface);
        return NavOutcome.Pending;
    }

    private void RecordStalledAttack(IBattleChara target, Vector3 player, bool holding, DateTime now)
	{
		try
		{
			Vector3 position = target.Position;
			record("combat-attack-no-progress", new
			{
				currentYOffset = CombatPositionNavigation.CurrentYOffset,
				combatRaiseLease = _combatRaiseLease,
				combatRaisePhase = _combatRaisePhase.ToString(),
				flexibleDynamicOffset = IsFlexibleDynamicOffsetEnabled,
				raiseDecision = _raiseDecision,
				attackSeconds = _window.Elapsed.TotalSeconds,
				floor = context.Duty.Floor,
				observedAtUtc = now,
				attackWindowStartedAtUtc = _window.StartedAt,
				inCombat = Service.Condition[ConditionFlag.InCombat],
				fsdTargetId = target.GameObjectId,
				fsdTargetEntityId = target.EntityId,
				gameTargetId = Service.TargetManager.Target?.GameObjectId,
				hp = target.CurrentHp,
				maxHp = target.MaxHp,
				targetable = target.IsTargetable,
				holding = holding,
				playerPosition = new { player.X, player.Y, player.Z },
				targetPosition = new { position.X, position.Y, position.Z },
				native = actionEvidence.Snapshot(_window.StartedAt,target.GameObjectId)
			});
		}
		catch (Exception exception)
		{
			Service.Log.Warning(exception, "[FSD] Could not record combat attack evidence.");
		}
	}

	internal static CombatPullNavigationResult ToPullNavigationResult(NavigationState state)
	{
		return state switch
		{
			NavigationState.Arrived => CombatPullNavigationResult.Arrived,
			NavigationState.Failed or NavigationState.StuckGiveUp => CombatPullNavigationResult.Failed,
			_ => CombatPullNavigationResult.Moving
		};
	}

	internal bool HasAlternativeAggroTarget(
		ulong currentTargetId,
		Vector3 player,
		float range,
		DateTime now)
	{
		foreach (IGameObject gameObject in Service.GameObjects)
		{
			if (gameObject is not IBattleChara actor
				|| gameObject.ObjectKind != global::Dalamud.Game.ClientState.Objects.Enums.ObjectKind.BattleNpc
				|| gameObject.SubKind != 5
				|| actor.GameObjectId == currentTargetId
				|| actor.IsDead
				|| actor.CurrentHp == 0
				|| !actor.IsTargetable)
			{
				continue;
			}
			if (!EnemyChaseHelper.IsAggroedToPlayer(actor.GameObjectId)
				|| !context.IsNewCombatTargetAllowed(actor)
				|| context.IsCombatTargetSuppressed(actor.GameObjectId)
				|| _pullRecovery.IsTargetUnavailable(actor.GameObjectId, actor.Position, now))
			{
				continue;
			}
			if (CombatPositionNavigation.CheckAttack(player, actor.Position, range).Allowed)
			{
				return true;
			}
		}
		return false;
	}

	private bool TryStartPullRecovery(
		NavigationSurface surface,
		IBattleChara target,
		Vector3 player,
		Vector3 targetPosition,
		float range,
		DateTime now)
	{
		ulong targetId = target.GameObjectId;
		if (HasAlternativeAggroTarget(target.GameObjectId, player, range, now))
		{
			CoolAndRelease(surface, target, player, now, "alternate-aggro", 0, markExhausted: false);
			return true;
		}
		List<CombatPullAnchor> anchors = CombatPullAnchorSelector.Select(
			surface.CurrentBitmap,
			player,
			targetPosition);
		PrioritizeAnchorsAwayFromExcludedElites(anchors);
		if (anchors.Count == 0
			|| !_pullRecovery.TryBeginPull(targetId, targetPosition, anchors, now))
		{
			if (TryEnterFallbackKillOnPullExhausted(surface, target, player, targetPosition, range, now, anchors.Count == 0 ? "no-anchor" : "cycle-limit"))
			{
				return true;
			}
			CoolAndRelease(surface, target, player, now, anchors.Count == 0 ? "no-anchor" : "cycle-limit", 0, markExhausted: true);
			return true;
		}
		BlockedAggroId = 0uL;
		_pullProgressLoggedAtUtc = now;
		record("combat-pull-started", new
		{
			floor = context.Duty.Floor,
			targetId,
			targetPosition = Position(targetPosition),
			playerPosition = Position(player),
			currentYOffset = CombatPositionNavigation.CurrentYOffset,
			blocks = anchors.Count,
			cycle = _pullRecovery.CyclesForTarget(targetId),
			temporaryZeroUsed = false
		});
		RecordCurrentAnchorSelected(player, targetPosition);
		if (DriveCurrentAnchor(surface, player, target, now) == CombatPullNavigationAction.Exhausted)
		{
			if (!TryEnterFallbackKillOnPullExhausted(surface, target, player, targetPosition, range, now, "anchor-navigation-exhausted"))
			{
				CoolAndRelease(surface, target, player, now, "anchor-navigation-exhausted", 0, markExhausted: true);
			}
		}
		return true;
	}

	private NavOutcome UpdatePullRecovery(
		NavigationSurface surface,
		IBattleChara target,
		Vector3 player,
		Vector3 targetPosition,
		float range,
		DateTime now)
	{
		ulong targetId = target.GameObjectId;
		DateTime pullStartedAt = _pullRecovery.PullStartedAtUtc;
		Vector3 origin = _pullRecovery.TargetOriginPosition;
		int anchorIndex = _pullRecovery.AnchorIndex;
		if (now - _pullProgressLoggedAtUtc >= CombatPullRecoveryState.ProbeInterval)
		{
			_pullProgressLoggedAtUtc = now;
			record("combat-pull-progress", new
			{
				floor = context.Duty.Floor,
				targetId,
				anchorIndex,
				anchorKind = _pullRecovery.TryGetCurrentAnchor(out CombatPullAnchor progressAnchor)
					? progressAnchor.Kind
					: "",
				elapsedMs = (long)Math.Max(0.0, (now - pullStartedAt).TotalMilliseconds),
				targetDriftMeters = XZDistance(targetPosition, origin),
				playerToAnchorMeters = _pullRecovery.TryGetCurrentAnchor(out CombatPullAnchor progressAnchor2)
					? XZDistance(player, progressAnchor2.Position)
					: 0f,
				currentYOffset = CombatPositionNavigation.CurrentYOffset,
				temporaryZeroUsed = false
			});
		}
		bool hasOpenDoorAnchor = _pullRecovery.TryGetCurrentAnchor(out CombatPullAnchor currentAnchor)
			&& string.Equals(currentAnchor.Kind, "open-door", StringComparison.Ordinal);
		if (hasOpenDoorAnchor
			&& _pullRecovery.Phase == CombatPullPhase.WaitingAtAnchor
			&& now + TimeSpan.FromMilliseconds(200) >= _pullRecovery.AnchorDwellUntilUtc
			&& XZDistance(targetPosition, origin) >= CombatOffsetRaisePolicy.PullStationaryDriftThreshold
			&& XZDistance(targetPosition, player) > 5.0f)
		{
			_pullRecovery.TryExtendAnchorDwell(now, TimeSpan.FromMilliseconds(1000), TimeSpan.FromMilliseconds(4500));
		}
		bool suppressPrematureDrift = hasOpenDoorAnchor
			&& (_pullRecovery.Phase == CombatPullPhase.Pulling || _pullRecovery.Phase == CombatPullPhase.WaitingAtAnchor);
		CombatPullTickAction action = _pullRecovery.Tick(
			suppressPrematureDrift ? origin : targetPosition,
			() => surface.ProbeAttackStand(player, targetPosition, range),
			now);
		switch (action)
		{
		case CombatPullTickAction.FinishedStandClear:
		case CombatPullTickAction.FinishedDrift:
			return FinishPullAndResume(
				surface, target, player, targetPosition, range, now,
				action == CombatPullTickAction.FinishedDrift ? "target-drift" : "stand-clear",
				pullStartedAt, origin);
		case CombatPullTickAction.Exhausted:
			if (TryEnterFallbackKillOnPullExhausted(surface, target, player, targetPosition, range, now, "anchors-exhausted"))
			{
				return NavOutcome.Pending;
			}
			return CoolAndRelease(surface, target, player, now, "anchors-exhausted", anchorIndex, origin, markExhausted: true);
		case CombatPullTickAction.RotateAnchor:
			if (CombatOffsetRaisePolicy.ShouldEscalateStationaryPullToFallback(
				EnemyChaseHelper.IsAggroedToPlayer(_entityId),
				CombatPositionNavigation.CurrentYOffset,
				XZDistance(targetPosition, origin),
				anchorIndex + 1)
				&& TryEnterFallbackKillOnPullExhausted(surface, target, player, targetPosition, range, now, "stationary-target"))
			{
				return NavOutcome.Pending;
			}
			record("combat-pull-anchor-rotated", new
			{
				targetId,
				reason = now - pullStartedAt >= CombatPullRecoveryState.PullTotalTimeout
					? "total-timeout"
					: (_pullRecovery.Phase == CombatPullPhase.WaitingAtAnchor ? "dwell" : "anchor-timeout"),
				anchorIndex = _pullRecovery.AnchorIndex,
				cycle = _pullRecovery.CyclesForTarget(targetId),
				temporaryZeroUsed = false
			});
			RecordCurrentAnchorSelected(player, targetPosition);
			DriveCurrentAnchor(surface, player, target, now);
			return NavOutcome.Pending;
		case CombatPullTickAction.None:
			return NavOutcome.Pending;
		default:
			if (_pullRecovery.Phase == CombatPullPhase.Idle)
			{
				if (TryEnterFallbackKillOnPullExhausted(surface, target, player, targetPosition, range, now, "anchors-exhausted"))
				{
					return NavOutcome.Pending;
				}
				return CoolAndRelease(surface, target, player, now, "anchors-exhausted", anchorIndex, origin, markExhausted: true);
			}
			CombatPullNavigationAction navigationAction = DriveCurrentAnchor(surface, player, target, now);
			if (navigationAction == CombatPullNavigationAction.Exhausted)
			{
				if (TryEnterFallbackKillOnPullExhausted(surface, target, player, targetPosition, range, now, "anchor-navigation-exhausted"))
				{
					return NavOutcome.Pending;
				}
				return CoolAndRelease(surface, target, player, now, "anchor-navigation-exhausted", _pullRecovery.AnchorIndex, origin, markExhausted: true);
			}
			return NavOutcome.Pending;
		}
	}

	private CombatPullNavigationAction DriveCurrentAnchor(
		NavigationSurface surface,
		Vector3 player,
		IBattleChara target,
		DateTime now)
	{
		if (!_pullRecovery.TryGetCurrentAnchor(out CombatPullAnchor anchor))
		{
			return CombatPullNavigationAction.None;
		}
		bool previousSuppress = _pullRecovery.SuppressAttackSuspendedReset;
		_pullRecovery.SuppressAttackSuspendedReset = true;
		NavigationState state;
		try
		{
			state = surface.Navigate(anchor.Position, player, CombatPullRecoveryState.AnchorArrivalRadius);
		}
		finally
		{
			_pullRecovery.SuppressAttackSuspendedReset = previousSuppress;
		}
		CombatPullNavigationResult result = ToPullNavigationResult(state);
		CombatPullNavigationAction action = _pullRecovery.ObserveAnchorNavigation(result, now);
		if (action == CombatPullNavigationAction.Arrived)
		{
			record("combat-pull-anchor-arrived", new
			{
				targetId = target.GameObjectId,
				anchorIndex = _pullRecovery.AnchorIndex,
				anchorKind = anchor.Kind,
				anchorPosition = Position(anchor.Position),
				playerPosition = Position(player),
				dwellMs = (long)CombatPullRecoveryState.AnchorDwellAfterArrival.TotalMilliseconds,
				currentYOffset = CombatPositionNavigation.CurrentYOffset,
				temporaryZeroUsed = false
			});
		}
		else if (action == CombatPullNavigationAction.Rotated)
		{
			record("combat-pull-anchor-rotated", new
			{
				targetId = target.GameObjectId,
				reason = "navigation-failed",
				anchorIndex = _pullRecovery.AnchorIndex,
				cycle = _pullRecovery.CyclesForTarget(target.GameObjectId),
				temporaryZeroUsed = false
			});
			RecordCurrentAnchorSelected(player, target.Position);
		}
		else if (action == CombatPullNavigationAction.Exhausted)
		{
			record("combat-pull-anchor-rotated", new
			{
				targetId = target.GameObjectId,
				reason = "navigation-failed-exhausted",
				anchorIndex = _pullRecovery.AnchorIndex,
				cycle = _pullRecovery.CyclesForTarget(target.GameObjectId),
				temporaryZeroUsed = false
			});
		}
		return action;
	}

	private NavOutcome FinishPullAndResume(
		NavigationSurface surface,
		IBattleChara target,
		Vector3 player,
		Vector3 targetPosition,
		float range,
		DateTime now,
		string reason,
		DateTime pullStartedAt = default,
		Vector3 origin = default)
	{
		ulong targetId = target.GameObjectId;
		if (pullStartedAt == default)
		{
			pullStartedAt = now;
		}
		CancelSurfaceNavigation(surface, 0uL);
		surface.AttackRegion.ClearRejected();
		_recovering = false;
		_window.Interrupt();
		_stalledMovementTime = default;
		_wasDriving = false;
		record("combat-pull-recovered", new
		{
			floor = context.Duty.Floor,
			targetId,
			reason,
			elapsedMs = (long)Math.Max(0.0, (now - pullStartedAt).TotalMilliseconds),
			targetDriftMeters = XZDistance(targetPosition, origin),
			playerPosition = Position(player),
			targetPosition = Position(targetPosition),
			currentYOffset = CombatPositionNavigation.CurrentYOffset,
			temporaryZeroUsed = false
		});
		NavigationState resumed = surface.NavigateToAttack(
			targetId,
			target.Position,
			player,
			range);
		_lastUpdate = now;
		return resumed == NavigationState.Arrived ? NavOutcome.Arrived : NavOutcome.Moving;
	}

	private NavOutcome CoolAndRelease(
		NavigationSurface surface,
		IBattleChara target,
		Vector3 player,
		DateTime now,
		string reason,
		int anchorIndex,
		Vector3? originOverride = null,
		bool markExhausted = false)
	{
		ulong targetId = target.GameObjectId;
		Vector3 origin = originOverride ?? (_pullRecovery.Phase == CombatPullPhase.Idle
			? target.Position
			: _pullRecovery.TargetOriginPosition);
		int cycle = _pullRecovery.CyclesForTarget(targetId);
		bool newlyExhausted = markExhausted && _pullRecovery.TryMarkPullExhausted(targetId, origin);
		_pullRecovery.Cool(targetId, origin, now);
		_pullRecovery.CancelMotionKeepCooldowns();
		if (BlockedAggroId == targetId)
		{
			BlockedAggroId = 0uL;
		}
		CancelSurfaceNavigation(surface, targetId);
		chase.ReleaseTarget(targetId);
		context.ClearingTargetId = null;
		_id = 0uL;
		_window.Interrupt();
		_attackNoProgress.Reset(targetId);
		_recovering = false;
		_stalledMovementTime = default;
		record("combat-pull-cooldown", new
		{
			floor = context.Duty.Floor,
			targetId,
			reason,
			anchorIndex,
			cycle,
			originPosition = Position(origin),
			targetPosition = Position(target.Position),
			playerPosition = Position(player),
			cooldownSeconds = CombatPullRecoveryState.CooldownDuration.TotalSeconds,
			currentYOffset = CombatPositionNavigation.CurrentYOffset,
			temporaryZeroUsed = false
		});
		if (newlyExhausted)
		{
			record("combat-pull-exhausted", new
			{
				floor = context.Duty.Floor,
				targetId,
				reason,
				cycle,
				anchorIndex,
				originPosition = Position(origin),
				currentYOffset = CombatPositionNavigation.CurrentYOffset,
				temporaryZeroUsed = false
			});
		}
		setStatus("Switching target after pull recovery cooldown");
		return NavOutcome.Pending;
	}

	private void RecordCurrentAnchorSelected(Vector3 player, Vector3 targetPosition)
	{
		if (!_pullRecovery.TryGetCurrentAnchor(out CombatPullAnchor anchor))
		{
			return;
		}
		record("combat-pull-anchor-selected", new
		{
			floor = context.Duty.Floor,
			targetId = _pullRecovery.TargetId,
			anchorIndex = _pullRecovery.AnchorIndex,
			kind = anchor.Kind,
			roomIndex = anchor.RoomIndex,
			doorCell = anchor.DoorCell,
			anchorPosition = Position(anchor.Position),
			playerPosition = Position(player),
			targetPosition = Position(targetPosition),
			pathDistanceMeters = anchor.PathDistanceMeters,
			targetDistanceMeters = anchor.TargetDistanceMeters,
			currentYOffset = CombatPositionNavigation.CurrentYOffset,
			temporaryZeroUsed = false
		});
	}

	private void CancelSurfaceNavigation(NavigationSurface surface, ulong attackTargetId)
	{
		bool previousSuppress = _pullRecovery.SuppressAttackSuspendedReset;
		_pullRecovery.SuppressAttackSuspendedReset = true;
		try
		{
			if (attackTargetId != 0uL)
			{
				surface.CancelAttack(attackTargetId);
			}
			surface.Cancel();
		}
		finally
		{
			_pullRecovery.SuppressAttackSuspendedReset = previousSuppress;
		}
	}

	private static object Position(Vector3 p)
	{
		return new { p.X, p.Y, p.Z };
	}

	private static float XZDistance(Vector3 a, Vector3 b)
	{
		float dx = a.X - b.X;
		float dz = a.Z - b.Z;
		return MathF.Sqrt(dx * dx + dz * dz);
	}

	private void DropInvalidTarget(NavigationSurface surface)
    {
        ulong id = _id;
        if (_aggroObserved && !context.Duty.IsBossFloor && !context.Duty.PassageOpen &&
            Service.LocalPlayer is { IsDead:false } player &&
            Service.GameObjects.SearchById(id) is IBattleChara { IsDead:false, CurrentHp:>0 } mob &&
            mob.EntityId==_entityId && !CombatTargetingHelpers.IsEngaged(mob))
            context.PullResets.Lost(id,mob.EntityId,DateTime.UtcNow,player.Position,mob.Position,
                _hp<mob.MaxHp || mob.CurrentHp<mob.MaxHp);
		ReleaseCombatRaise();
		_pullRecovery.CancelMotionKeepCooldowns();
		_pullRecovery.ForgetTarget(id);
		chase.ReleaseTarget(id);
		if (context.ClearingTargetId == id) context.ClearingTargetId = null;
		if (context.LastResortTargetId == id) context.LastResortTargetId = 0;
		if (BlockedAggroId == id) BlockedAggroId = 0;
		_id = 0;
		_aggroObserved = false;
		CancelSurfaceNavigation(surface, id);
		record("combat-target-no-longer-eligible", new { targetId = id });
	}

	private bool CanRaiseCurrentTarget() => RaiseBlockReason() == null;

	private string? RaiseBlockReason()
	{
		if (!IsFlexibleDynamicOffsetEnabled) return "flexible-disabled";
        if (context.Rescue.Active && !context.Duty.IsBossFloor &&
            !CombatTargetingHelpers.CombatActive()) return "rescue-clear-before-surfacing";
		if (_id == 0 || Service.LocalPlayer is not { IsDead: false } player
			|| Service.GameObjects.SearchById(_id) is not IBattleChara mob || mob.EntityId != _entityId) return "invalid-player-or-target";
		if (!context.MayAttackClearingTarget(mob, CombatTargetingHelpers.CombatActive(), context.Duty.PassageOpen)) return "target-ineligible";
		if (context.HasHoardBlocker && !CombatTargetingHelpers.IsEngaged(mob)) return "hoard-blocker";
		if (context.IsPullExcluded(mob) && !CombatTargetingHelpers.IsEngaged(mob)) return "pull-excluded";
		return PriorityAggroTargeting.IsMimic(mob.NameId) || PriorityAggroTargeting.MimicNearby(player.Position, mob.Position)
			? "mimic-nearby" : null;
	}

	private NavOutcome FailTarget(NavigationSurface surface, string reason, uint hp)
	{
		bool targetAggroed = EnemyChaseHelper.IsAggroedToPlayer(_entityId);
		if (!CanRaiseCurrentTarget())
		{
			ReleaseCombatRaise();
		}
		else if (!_combatRaiseLease)
		{
			bool canRaise = targetAggroed
				|| FlexibleDynamicOffsetPolicy.AllowsUnaggroedCombatRaise(
					IsFlexibleDynamicOffsetEnabled,
					!_allowImmediateUnaggroedRaise && HasOtherUntriedHostileOnFloor(_id, DateTime.UtcNow));
			CombatOffsetLeasePhase nextPhase = targetAggroed ? CombatOffsetLeasePhase.FallbackKill : CombatOffsetLeasePhase.PullAggro;
			if (canRaise && TryAcquireCombatRaiseLease(nextPhase, surface, _diagPlayerPosition, _diagTargetPosition, _diagRange, "fail-target:" + reason))
			{
				return NavOutcome.Pending;
			}
		}
		else if (_combatLeaseTarget < 0f)
		{
			StepCombatRaiseShallower(surface, "fail-target-step:" + reason);
			return NavOutcome.Pending;
		}
		else
		{
			// 0m was actually tried and still failed: now release and fail target.
			ReleaseCombatRaise();
		}
		ulong id = _id;
		_failures++;
		record("clearing-target-deprioritized", new
		{
			targetId = id,
			reason = reason,
			hp = hp,
			failures = _failures,
			playerPos = Position(_diagPlayerPosition),
			targetPos = Position(_diagTargetPosition),
			currentYOffset = CombatPositionNavigation.CurrentYOffset,
			checkAttack = DescribeCheck(surface, _diagPlayerPosition, _diagTargetPosition, _diagRange),
			attackRegion = new
			{
				targetId = surface.AttackRegion.TargetId,
				unreachable = surface.AttackRegion.Unreachable,
				searching = surface.AttackRegion.Searching,
				holding = surface.AttackRegion.Holding,
				hasPath = surface.AttackRegion.Path != null
			}
		});
		if (BlockedAggroId == id)
		{
			BlockedAggroId = 0uL;
		}
		_pullRecovery.ForgetTarget(id);
        bool neutral=!targetAggroed && !context.Duty.IsBossFloor && !context.Duty.PassageOpen &&
            !context.Rescue.Active && !context.HasHoardBlocker && !CombatTargetingHelpers.CombatActive();
        int strikes=neutral ? context.FailedPulls.Fail(id,hp,_diagPlayerPosition,_diagTargetPosition,
            CombatPositionNavigation.CurrentYOffset,context.Configuration.FlexibleDynamicOffsetEnabled,DateTime.UtcNow) : 0;
        if (strikes==0) context.SuppressCombatTarget(id);
        if (strikes>=2) record("pull-no-progress",new { floor=context.Duty.Floor,targetId=id,hp,strikes,
            waitForClearShot=strikes>=3,blocked=context.FailedPulls.Blocked,reason });
		chase.ReleaseTarget(id);
		context.ClearingTargetId = null;
		CancelSurfaceNavigation(surface, id);
		_id = 0uL;
		_window.Interrupt();
		_attackNoProgress.Reset(id);
		setStatus("Switching target after combat position recovery failed");
		return NavOutcome.Pending;
	}

	private void ReleaseCombatRaise()
	{
		if (_combatRaiseLease)
		{
			CombatOffsetLeasePhase previousPhase = _combatRaisePhase;
			_combatRaiseLease = false;
			_combatLeaseTarget = 0f;
			_combatBaseOffset = 0f;
			_combatRaisePhase = CombatOffsetLeasePhase.None;
			_fallbackEnteredAtUtc = default;
			_fallbackEnteredPlayerPos = default;
			_fallbackEnteredTargetPos = default;
			_fallbackEnteredFromStall = false;
			FixedPartyOffsetBridge.Release(FixedPartyOffsetBridge.CombatRaiseLease);
			Service.Log?.Info($"[FixedParty] combat raise-offset lease released phase={previousPhase}");
		}
	}

	private bool IsFlexibleDynamicOffsetEnabled =>
		FlexibleDynamicOffsetPolicy.AllowsCombatDynamicOffset(context?.Configuration?.FlexibleDynamicOffsetEnabled ?? false);

	private bool HasOtherUntriedHostileOnFloor(ulong currentTargetId, DateTime now)
	{
		if (Service.GameObjects == null)
		{
			return false;
		}
		foreach (IGameObject gameObject in Service.GameObjects)
		{
			if (gameObject is not IBattleChara actor
				|| gameObject.ObjectKind != global::Dalamud.Game.ClientState.Objects.Enums.ObjectKind.BattleNpc
				|| gameObject.SubKind != 5
				|| !actor.IsTargetable
				|| actor.IsDead
				|| actor.CurrentHp == 0
				|| actor.GameObjectId == currentTargetId)
			{
				continue;
			}
			if (context != null && (!context.IsNewCombatTargetAllowed(actor) || context.IsCombatTargetSuppressed(actor.GameObjectId)))
			{
				continue;
			}
			if (_pullRecovery.IsTargetUnavailable(actor.GameObjectId, actor.Position, now))
			{
				continue;
			}
			return true;
		}
		return false;
	}

	private bool TryAcquireCombatRaiseLease(
		CombatOffsetLeasePhase phase,
		NavigationSurface surface,
		Vector3 player,
		Vector3 targetPosition,
		float range,
		string reason)
	{
		if (!CanRaiseCurrentTarget())
		{
			return false;
		}
		float currentOffset = CombatPositionNavigation.CurrentYOffset;
		if (currentOffset >= CombatOffsetRaisePolicy.RaiseOffset)
		{
			return false;
		}
		Vector3 probeOrigin = ComputeSightProbeOrigin(player, targetPosition, range);
		float? scanned = CombatOffsetRaisePolicy.FindStableOffset(
			currentOffset,
			offset => CombatPositionNavigation.CheckAttack(probeOrigin, targetPosition, range, offset, 0f, 0f).Allowed);
		if (!scanned.HasValue)
		{
			return false;
		}
		_combatBaseOffset = currentOffset;
		_combatRaiseLease = true;
		_combatLeaseTarget = scanned.Value;
		_combatRaisePhase = phase;
		if (phase == CombatOffsetLeasePhase.FallbackKill)
		{
			_fallbackEnteredAtUtc = DateTime.UtcNow;
			_fallbackEnteredPlayerPos = player;
			_fallbackEnteredTargetPos = targetPosition;
			_fallbackEnteredFromStall = reason.Contains("stall", StringComparison.OrdinalIgnoreCase)
				|| reason.Contains("fail-target", StringComparison.OrdinalIgnoreCase);
		}
		FixedPartyOffsetBridge.AcquireOnce(FixedPartyOffsetBridge.CombatRaiseLease, _combatLeaseTarget);
		Service.Log?.Info($"[FixedParty] combat raise-offset lease acquired phase={phase} reason={reason} target={_combatLeaseTarget:F1} from={_combatBaseOffset:F1}");
		CancelAttackPreservingLease(surface, _id);
		ResetAttackRecoveryTimers(_id);
		return true;
	}

	private void StepCombatRaiseShallower(NavigationSurface surface, string reason, bool fastStallStep = false)
	{
		if (!CanRaiseCurrentTarget())
		{
			ReleaseCombatRaise();
			return;
		}
		float previousOffset = _combatLeaseTarget;
		float next = fastStallStep
			? CombatOffsetRaisePolicy.NextStallStep(_combatLeaseTarget)
			: CombatOffsetRaisePolicy.NextShallower(_combatLeaseTarget);
		_combatLeaseTarget = next;
		FixedPartyOffsetBridge.AcquireOrUpdate(FixedPartyOffsetBridge.CombatRaiseLease, _combatLeaseTarget);
		Service.Log?.Info($"[FixedParty] combat raise-offset step phase={_combatRaisePhase} reason={reason} from={previousOffset:F1} target={_combatLeaseTarget:F1}");
		CancelAttackPreservingLease(surface, _id);
		ResetAttackRecoveryTimers(_id);
	}

	private void CancelAttackPreservingLease(NavigationSurface surface, ulong targetId)
	{
		bool previousLeaseSuppress = _suppressLeaseReleaseOnSuspend;
		bool previousPullSuppress = _pullRecovery.SuppressAttackSuspendedReset;
		_suppressLeaseReleaseOnSuspend = true;
		_pullRecovery.SuppressAttackSuspendedReset = true;
		try
		{
			surface.AttackRegion.ClearRejected();
			surface.CancelAttack(targetId);
		}
		finally
		{
			_suppressLeaseReleaseOnSuspend = previousLeaseSuppress;
			_pullRecovery.SuppressAttackSuspendedReset = previousPullSuppress;
		}
	}

	private bool TryEnterFallbackKillOnPullExhausted(
		NavigationSurface surface,
		IBattleChara target,
		Vector3 player,
		Vector3 targetPosition,
		float range,
		DateTime now,
		string reason)
	{
		if (!IsFlexibleDynamicOffsetEnabled)
		{
			return false;
		}
		if (HasAlternativeAggroTarget(target.GameObjectId, player, range, now))
		{
			return false;
		}
		bool targetAggroed = EnemyChaseHelper.IsAggroedToPlayer(_entityId);
		if (!CombatOffsetRaisePolicy.ShouldUseFallbackKillLease(targetAggroed, CombatPositionNavigation.CurrentYOffset, pullExhausted: true))
		{
			return false;
		}
		_pullRecovery.CancelMotionKeepCooldowns();
		CancelSurfaceNavigation(surface, target.GameObjectId);
		if (TryAcquireCombatRaiseLease(CombatOffsetLeasePhase.FallbackKill, surface, player, targetPosition, range, "pull-exhausted:" + reason))
		{
			BlockedAggroId = 0uL;
			return true;
		}
		return false;
	}

	private bool AdvanceOffsetOnStall(NavigationSurface surface, out bool otherUntried)
	{
		otherUntried = false;
		if (RaiseBlockReason() is { } reason)
		{
			_raiseDecision = reason;
			ReleaseCombatRaise();
			return false;
		}
		if (_combatRaiseLease)
		{
			if (_combatLeaseTarget >= 0f) { _raiseDecision = "lease-at-limit"; return false; }
			StepCombatRaiseShallower(surface, "attack-stall", fastStallStep: true);
			_raiseDecision = _combatRaiseLease ? "lease-stepped" : "lease-released";
			return _combatRaiseLease;
		}
		bool targetAggroed = EnemyChaseHelper.IsAggroedToPlayer(_entityId);
		if (!targetAggroed && !FlexibleDynamicOffsetPolicy.AllowsUnaggroedCombatRaise(IsFlexibleDynamicOffsetEnabled, !_allowImmediateUnaggroedRaise && HasOtherUntriedHostileOnFloor(_id, DateTime.UtcNow)))
		{
			otherUntried = true;
			_raiseDecision = "other-untried-hostile";
			return false;
		}
		CombatOffsetLeasePhase nextPhase = targetAggroed ? CombatOffsetLeasePhase.FallbackKill : CombatOffsetLeasePhase.PullAggro;
		bool acquired = TryAcquireCombatRaiseLease(nextPhase, surface, _diagPlayerPosition, _diagTargetPosition, _diagRange, "early-attack-stall");
		_raiseDecision = acquired ? "lease-acquired" : RaiseBlockReason() ??
			(CombatPositionNavigation.CurrentYOffset >= CombatOffsetRaisePolicy.RaiseOffset ? "offset-at-limit" : "no-stable-offset");
		return acquired;
	}

	internal static Vector3 ComputeSightProbeOrigin(Vector3 player, Vector3 target, float range)
	{
		if (CombatPositionPolicy.WithinRange(player, target, range, 0f, 0f))
		{
			return player;
		}
		float dx = player.X - target.X;
		float dz = player.Z - target.Z;
		float distSq = dx * dx + dz * dz;
		if (distSq < 0.0001f)
		{
			return player;
		}
		float probeDistance = MathF.Min(MathF.Max(2f, range - 3f), 10f);
		float scale = probeDistance / MathF.Sqrt(distSq);
		return new Vector3(target.X + dx * scale, target.Y, target.Z + dz * scale);
	}

	private void PrioritizeAnchorsAwayFromExcludedElites(List<CombatPullAnchor> anchors)
	{
		if (anchors.Count <= 1)
		{
			return;
		}
		List<Vector3>? excludedPositions = null;
		foreach (IGameObject gameObject in Service.GameObjects)
		{
			if (gameObject is IBattleChara actor
				&& gameObject.ObjectKind == global::Dalamud.Game.ClientState.Objects.Enums.ObjectKind.BattleNpc
				&& gameObject.SubKind == 5
				&& !actor.IsDead
				&& actor.CurrentHp > 0
				&& context.IsPullExcluded(actor)
				&& !EnemyChaseHelper.IsAggroedToPlayer(actor.GameObjectId))
			{
				excludedPositions ??= new List<Vector3>();
				excludedPositions.Add(actor.Position);
			}
		}
		if (excludedPositions == null || excludedPositions.Count == 0)
		{
			return;
		}
		const float safeClearanceSq = 17f * 17f;
		List<CombatPullAnchor> safe = new List<CombatPullAnchor>(anchors.Count);
		List<CombatPullAnchor> risky = new List<CombatPullAnchor>(anchors.Count);
		for (int i = 0; i < anchors.Count; i++)
		{
			CombatPullAnchor anchor = anchors[i];
			bool nearExcluded = false;
			for (int j = 0; j < excludedPositions.Count; j++)
			{
				float dx = anchor.Position.X - excludedPositions[j].X;
				float dz = anchor.Position.Z - excludedPositions[j].Z;
				if (dx * dx + dz * dz < safeClearanceSq)
				{
					nearExcluded = true;
					break;
				}
			}
			if (nearExcluded)
			{
				risky.Add(anchor);
			}
			else
			{
				safe.Add(anchor);
			}
		}
		if (safe.Count > 0 && risky.Count > 0)
		{
			anchors.Clear();
			anchors.AddRange(safe);
			anchors.AddRange(risky);
		}
	}

	private void ResetAttackRecoveryTimers(ulong targetId)
	{
		_window.Interrupt();
		_stalledMovementTime = default;
		_recovering = false;
		_attackNoProgress.Reset(targetId);
	}

	private static object DescribeCheck(NavigationSurface surface, Vector3 player, Vector3 target, float range)
	{
		CombatAttackCheck check = CombatPositionNavigation.CheckAttack(player, target, range);
		return new
		{
			inRange = check.InRange,
			sight = check.Sight.ToString(),
			offsetSight = check.OffsetSight.ToString(),
			hitPoint = Position(check.HitPoint),
			offsetHitPoint = Position(check.OffsetHitPoint),
			hasOffset = check.HasOffset
		};
	}
}
