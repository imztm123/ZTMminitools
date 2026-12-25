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

	private bool _hadAttackOpportunity;

	private bool _wasDriving;

	private int _failures;

	private TimeSpan _attackTime;

	private bool _suspended;
	private bool _combatRaiseLease;
	private float _combatLeaseTarget;

	private DateTime _attackWindowStartedAt;

	private readonly CombatAttackNoProgressTracker _attackNoProgress = new CombatAttackNoProgressTracker();

	private readonly CombatPullRecoveryState _pullRecovery = new CombatPullRecoveryState();

	private DateTime _pullProgressLoggedAtUtc;

	private DateTime _availabilitySnapshotAt = DateTime.MinValue;

	private readonly Dictionary<ulong, (bool Alive, bool Targetable, uint Hp, Vector3 Position)> _availabilitySnapshot = new();

	internal ulong BlockedAggroId { get; private set; }

	internal void Suspend()
	{
		ReleaseCombatRaise();
		_suspended = true;
		_hadAttackOpportunity = (_wasDriving = false);
		_pullRecovery.HandleAttackSuspended();
	}

	internal void ResetPullRecovery(string reason = "manual")
	{
		bool hadState = _pullRecovery.HasTransientState;
		_pullRecovery.ClearAll();
		_availabilitySnapshotAt = DateTime.MinValue;
		_availabilitySnapshot.Clear();
		BlockedAggroId = 0uL;
		_recovering = false;
		_attackTime = default;
		_attackWindowStartedAt = default;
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
			_attackTime = default;
			_attackWindowStartedAt = default;
			return;
		}
		bool? flag = EnemyChaseHelper.ReadAggro(_entityId);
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
			IGameObject gameObject = Service.GameObjects.SearchById(_id);
			if (gameObject is IBattleChara battleChara && !gameObject.IsDead && battleChara.CurrentHp != 0)
			{
				FailTarget(surface, "target-disengaged", battleChara.CurrentHp);
			}
		}
	}

	internal NavOutcome Navigate(NavigationSurface surface, IBattleChara target, Vector3 player, Vector3 targetPosition, float range, DateTime now)
	{
		_diagPlayerPosition = player;
		_diagTargetPosition = targetPosition;
		_diagRange = range;
		ulong gameObjectId = target.GameObjectId;
		if (gameObjectId != _id)
		{
			ReleaseCombatRaise();
		}
		CombatAttackCheck initialCheck = CombatPositionNavigation.CheckAttack(player, targetPosition, range);
		if (CombatOffsetRaisePolicy.ShouldRaise(CombatPositionNavigation.CurrentYOffset, gameObjectId != 0uL, initialCheck.Sight == CombatSight.Clear, initialCheck.OffsetSight == CombatSight.Blocked))
		{
			float? stableOffset = CombatOffsetRaisePolicy.FindStableOffset(CombatPositionNavigation.CurrentYOffset, offset => CombatPositionNavigation.CheckAttack(player, targetPosition, range, offset, 0f, 0f).Allowed);
			if (stableOffset.HasValue && !_combatRaiseLease)
			{
				_combatRaiseLease = true;
				_combatLeaseTarget = stableOffset.Value;
				FixedPartyOffsetBridge.AcquireOnce(FixedPartyOffsetBridge.CombatRaiseLease, _combatLeaseTarget);
				Service.Log.Info($"[FixedParty] combat raise-offset lease acquired target={_combatLeaseTarget:F1} from={CombatPositionNavigation.CurrentYOffset:F1}");
			}
		}
		if (gameObjectId != _id)
		{
			_pullRecovery.CancelMotionKeepCooldowns();
			_id = gameObjectId;
			_entityId = target.EntityId;
			_hp = target.CurrentHp;
			_aggroObserved = EnemyChaseHelper.IsAggroedToPlayer(_entityId);
			_lastUpdate = now;
			_attackTime = (_stalledMovementTime = default);
			_recovering = (_hadAttackOpportunity = (_wasDriving = false));
			_lastPosition = player;
			_attackWindowStartedAt = default;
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
		if (_pullRecovery.Phase != CombatPullPhase.Idle && _pullRecovery.TargetId == gameObjectId)
		{
			_hp = target.CurrentHp;
			return UpdatePullRecovery(surface, target, player, targetPosition, range, now);
		}
		bool needsSafetyPlan = surface.NeedsSafetyPlan;
		NavigationState navigationState = surface.NavigateToAttack(gameObjectId, targetPosition, player, range);
		NavigationRegionGoal attackRegion = surface.AttackRegion;
		TimeSpan timeSpan = TimeSpan.FromSeconds(Math.Clamp((now - _lastUpdate).TotalSeconds, 0.0, 0.5));
		_lastUpdate = now;
		bool targetHpDropped = target.CurrentHp < _hp;
		bool inCombat = Service.Condition[ConditionFlag.InCombat];
		if (targetHpDropped)
		{
			_pullRecovery.OnTargetProgress(gameObjectId);
			if (BlockedAggroId == gameObjectId)
			{
				BlockedAggroId = 0uL;
			}
			_attackTime = default;
			_attackWindowStartedAt = default;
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
		if (attackRegion.Holding && target.IsTargetable && !needsSafetyPlan && !MechanicExecutionState.ActionsBlocked)
		{
			IGameObject? target2 = Service.TargetManager.Target;
			num = ((target2 != null && target2.GameObjectId == gameObjectId) ? 1 : 0);
		}
		else
		{
			num = 0;
		}
		bool flag = (byte)num != 0;
		if (flag)
		{
			if (_attackWindowStartedAt == default(DateTime))
			{
				_attackWindowStartedAt = now;
			}
			if (_hadAttackOpportunity)
			{
				_attackTime += timeSpan;
			}
		}
		_hadAttackOpportunity = flag;
		if (inCombat)
		{
			_attackNoProgress.Reset(gameObjectId);
		}
		TimeSpan timeSpan2 = (_recovering ? TimeSpan.FromSeconds(6L) : CombatPositionPolicy.UnknownNoProgressLimit);
		if (flag && _attackTime >= timeSpan2)
		{
			if (_recovering)
			{
				AdvanceOffsetOnStall();
				record("sight-recovery-position-rejected", new
				{
					targetId = gameObjectId,
					reason = "attack-no-progress"
				});
				if (_attackNoProgress.RecordRejection(gameObjectId, inCombat, targetHpDropped, targetChanged: false))
				{
					int rejectCount = _attackNoProgress.Rejections;
					record("combat-attack-no-progress-exhausted", new
					{
						targetId = gameObjectId,
						rejectCount,
						reason = "attack-no-progress-exhausted"
					});
					_attackNoProgress.Reset(gameObjectId);
					return FailTarget(surface, "attack-no-progress-exhausted", _hp);
				}
			}
			else
			{
				AdvanceOffsetOnStall();
				RecordStalledAttack(target, player, attackRegion.Holding, now);
				telemetry?.ObserveStalledEngageRecoveryStarted();
				record("sight-recovery-started", new
				{
					targetId = gameObjectId,
					reason = "no-target-progress",
					failures = _failures
				});
			}
			_recovering = true;
			_attackTime = default;
			_attackWindowStartedAt = default;
			_hadAttackOpportunity = false;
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

	private void RecordStalledAttack(IBattleChara target, Vector3 player, bool holding, DateTime now)
	{
		try
		{
			Vector3 position = target.Position;
			record("combat-attack-no-progress", new
			{
				floor = context.Duty.Floor,
				observedAtUtc = now,
				attackWindowStartedAtUtc = _attackWindowStartedAt,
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
				native = actionEvidence.Snapshot(_attackWindowStartedAt)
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
		if (anchors.Count == 0
			|| !_pullRecovery.TryBeginPull(targetId, targetPosition, anchors, now))
		{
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
			CoolAndRelease(surface, target, player, now, "anchor-navigation-exhausted", 0, markExhausted: true);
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
		CombatPullTickAction action = _pullRecovery.Tick(
			targetPosition,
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
			return CoolAndRelease(surface, target, player, now, "anchors-exhausted", anchorIndex, origin, markExhausted: true);
		case CombatPullTickAction.RotateAnchor:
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
				return CoolAndRelease(surface, target, player, now, "anchors-exhausted", anchorIndex, origin, markExhausted: true);
			}
			CombatPullNavigationAction navigationAction = DriveCurrentAnchor(surface, player, target, now);
			if (navigationAction == CombatPullNavigationAction.Exhausted)
			{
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
		_attackTime = default;
		_attackWindowStartedAt = default;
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
		_attackWindowStartedAt = default;
		_attackNoProgress.Reset(targetId);
		_recovering = false;
		_attackTime = default;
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

	private NavOutcome FailTarget(NavigationSurface surface, string reason, uint hp)
	{
		if (!_combatRaiseLease)
		{
			float? scanned = CombatOffsetRaisePolicy.FindStableOffset(CombatPositionNavigation.CurrentYOffset, offset => CombatPositionNavigation.CheckAttack(_diagPlayerPosition, _diagTargetPosition, _diagRange, offset, 0f, 0f).Allowed);
			if (scanned.HasValue)
			{
				_combatRaiseLease = true;
				_combatLeaseTarget = scanned.Value;
				FixedPartyOffsetBridge.AcquireOnce(FixedPartyOffsetBridge.CombatRaiseLease, _combatLeaseTarget);
				Service.Log.Info($"[FixedParty] combat sight-failure scan lease target={_combatLeaseTarget:F1}");
				ResetAttackRecoveryTimers(_id);
				return NavOutcome.Pending;
			}
		}
		else if (_combatLeaseTarget < 0f)
		{
			float next = CombatOffsetRaisePolicy.NextShallower(_combatLeaseTarget);
			_combatLeaseTarget = next;
			FixedPartyOffsetBridge.AcquireOrUpdate(FixedPartyOffsetBridge.CombatRaiseLease, _combatLeaseTarget);
			Service.Log.Info($"[FixedParty] combat sight-failure step lease target={_combatLeaseTarget:F1}");
			ResetAttackRecoveryTimers(_id);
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
		context.SuppressCombatTarget(id);
		chase.ReleaseTarget(id);
		context.ClearingTargetId = null;
		CancelSurfaceNavigation(surface, id);
		_id = 0uL;
		_attackWindowStartedAt = default;
		_attackNoProgress.Reset(id);
		setStatus("Switching target after combat position recovery failed");
		return NavOutcome.Pending;
	}

	private void ReleaseCombatRaise()
	{
		if (_combatRaiseLease)
		{
			_combatRaiseLease = false;
			_combatLeaseTarget = 0f;
			FixedPartyOffsetBridge.Release(FixedPartyOffsetBridge.CombatRaiseLease);
			Service.Log.Info("[FixedParty] combat raise-offset lease released");
		}
	}

	private void AdvanceOffsetOnStall()
	{
		if (_combatRaiseLease)
		{
			if (_combatLeaseTarget < 0f)
			{
				float previousOffset = _combatLeaseTarget;
				float next = CombatOffsetRaisePolicy.NextShallower(_combatLeaseTarget);
				_combatLeaseTarget = next;
				FixedPartyOffsetBridge.AcquireOrUpdate(FixedPartyOffsetBridge.CombatRaiseLease, _combatLeaseTarget);
				Service.Log.Info($"[FixedParty] early attack-stall offset step from={previousOffset:F1} target={_combatLeaseTarget:F1}");
			}
			return;
		}
		float? scanned = CombatOffsetRaisePolicy.FindStableOffset(CombatPositionNavigation.CurrentYOffset, offset => CombatPositionNavigation.CheckAttack(_diagPlayerPosition, _diagTargetPosition, _diagRange, offset, 0f, 0f).Allowed);
		if (scanned.HasValue)
		{
			_combatRaiseLease = true;
			_combatLeaseTarget = scanned.Value;
			FixedPartyOffsetBridge.AcquireOnce(FixedPartyOffsetBridge.CombatRaiseLease, _combatLeaseTarget);
			Service.Log.Info($"[FixedParty] early attack-stall scan lease target={_combatLeaseTarget:F1}");
		}
	}

	private void ResetAttackRecoveryTimers(ulong targetId)
	{
		_attackTime = default;
		_stalledMovementTime = default;
		_recovering = false;
		_hadAttackOpportunity = false;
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
