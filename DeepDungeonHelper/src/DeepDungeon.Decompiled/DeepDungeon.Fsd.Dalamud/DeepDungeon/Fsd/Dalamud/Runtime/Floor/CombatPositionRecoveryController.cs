// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-22.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Types;
using DeepDungeon.Fsd.Core;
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

	private TimeSpan _stalledMovementTime;

	private bool _recovering;

	private bool _hadAttackOpportunity;

	private bool _wasDriving;

	private int _failures;

	private TimeSpan _attackTime;

	private bool _suspended;

	private DateTime _attackWindowStartedAt;

	private readonly CombatAttackNoProgressTracker _attackNoProgress = new CombatAttackNoProgressTracker();

	internal ulong BlockedAggroId { get; private set; }

	internal void Suspend()
	{
		_suspended = true;
		_hadAttackOpportunity = (_wasDriving = false);
	}

	internal void ObserveTargetEngagement(NavigationSurface surface)
	{
		if (_id == 0L || _suspended)
		{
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
		ulong gameObjectId = target.GameObjectId;
		if (gameObjectId != _id)
		{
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
		bool needsSafetyPlan = surface.NeedsSafetyPlan;
		NavigationState navigationState = surface.NavigateToAttack(gameObjectId, targetPosition, player, range);
		NavigationRegionGoal attackRegion = surface.AttackRegion;
		TimeSpan timeSpan = TimeSpan.FromSeconds(Math.Clamp((now - _lastUpdate).TotalSeconds, 0.0, 0.5));
		_lastUpdate = now;
		bool targetHpDropped = target.CurrentHp < _hp;
		bool inCombat = Service.Condition[ConditionFlag.InCombat];
		if (targetHpDropped)
		{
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

	private NavOutcome FailTarget(NavigationSurface surface, string reason, uint hp)
	{
		ulong id = _id;
		_failures++;
		record("clearing-target-deprioritized", new
		{
			targetId = id,
			reason = reason,
			hp = hp,
			failures = _failures
		});
		if (BlockedAggroId == id)
		{
			BlockedAggroId = 0uL;
		}
		context.SuppressCombatTarget(id);
		chase.ReleaseTarget(id);
		context.ClearingTargetId = null;
		surface.CancelAttack(id);
		_id = 0uL;
		_attackWindowStartedAt = default;
		_attackNoProgress.Reset(id);
		setStatus("Switching target after combat position recovery failed");
		return NavOutcome.Pending;
	}
}
