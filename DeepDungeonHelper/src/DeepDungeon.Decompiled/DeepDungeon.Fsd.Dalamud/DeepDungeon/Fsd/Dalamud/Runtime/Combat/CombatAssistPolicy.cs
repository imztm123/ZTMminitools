using System;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Runtime.Helpers;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Combat;

internal sealed class CombatAssistPolicy
{
	private readonly ICombatTargetProvider _encounter = new EncounterTargetProvider();

	private readonly ICombatTargetProvider _default = new DefaultTargetProvider();

	private CombatTargetChoice _decision;

	private DateTime _decisionFrame;

	private uint _rangeJob;

	private float _engageRange;

	private DateTime _nextDiagnosticAt;

	private DateTime _nextHoldFireDiagnosticAt;

	private string _lastDiagnosticStatus = string.Empty;

	private ulong _lastDiagnosticTarget;

	private bool _holdFireHasInitialTarget;

	private ulong _holdFireInitialTargetId;

	private Vector3 _holdFireInitialTargetPosition;

	internal string? TargetSource => _decision.Source;

	internal ulong SelectedId { get; private set; }
    internal bool TargetingHoardBlocker { get; private set; }

	internal void Suspend()
	{
		if (SelectedId != 0L && Service.TargetManager.Target?.GameObjectId == SelectedId)
		{
			Service.TargetManager.Target = null;
		}
		SelectedId = 0uL;
        TargetingHoardBlocker = false;
        _decision = default;
		_decisionFrame = default;
	}

	private CombatTargetChoice Select(in CombatTargetRequest request)
	{
		DateTime lastUpdateUTC = Service.Framework.LastUpdateUTC;
		if (_decisionFrame == lastUpdateUTC)
		{
			return _decision;
		}
		_decisionFrame = lastUpdateUTC;
		_decision = Choose(in request);
		SelectedId = _decision.Target?.GameObjectId ?? 0;
		return _decision;
	}

	private CombatTargetChoice Choose(in CombatTargetRequest request)
	{
		if (!_encounter.TrySelect(in request, out var choice) && !_default.TrySelect(in request, out choice))
		{
			return default;
		}
		return choice;
	}

	private CombatTargetChoice SelectAttack(in CombatTargetRequest request, Vector3 position)
	{
		_holdFireHasInitialTarget = false;
		_holdFireInitialTargetId = 0uL;
		_holdFireInitialTargetPosition = default(Vector3);
		if (!request.BossFloor)
		{
			// Re-evaluate before the sticky clearing target and highest-HP fallback.
			if (request.InCombat && PriorityAggroTargeting.Pick(request.Context, out var threat,
				attackFrom: position, range: request.Range) is { } priority)
			{
				if (_encounter.TrySelect(in request, out var directive)) return directive;
				return new CombatTargetChoice(priority, threat switch
				{
					AggroThreat.Lethal => "lethal-aggro",
					AggroThreat.Mimic => "mimic-aggro",
					_ => "ranged-aggro"
				});
			}
			ulong? num = request.Context?.ClearingTargetId;
			if (num.HasValue)
			{
				ulong valueOrDefault = num.GetValueOrDefault();
				if (Service.GameObjects.SearchById(valueOrDefault) is IBattleChara battleChara)
				{
					_holdFireHasInitialTarget = true;
					_holdFireInitialTargetId = battleChara.GameObjectId;
					_holdFireInitialTargetPosition = battleChara.Position;
					if (request.Context.MayAttackClearingTarget(battleChara, request.InCombat, request.PassageOpen)
						&& CombatPositionNavigation.CheckAttack(position, battleChara.Position, request.Range).Allowed)
					{
						return new CombatTargetChoice(battleChara, request.Context.HasHoardBlocker && !request.InCombat ? "hoard-blocker" : "clearing-target");
					}
				}
				if (request.Context.HasHoardBlocker && !request.InCombat)
                    return new CombatTargetChoice(null, "hoard-blocker-out-of-range", HoldFire: true);
                CombatTargetChoice combatTargetChoice = Choose(request with
				{
					SightOrigin = position
				});
				if (combatTargetChoice.Target != null)
				{
					return combatTargetChoice;
				}
				return combatTargetChoice with
				{
					HoldFire = true
				};
			}
		}
		CombatTargetChoice result = Select(in request);
		IBattleChara target = result.Target;
		if (target != null)
		{
			_holdFireHasInitialTarget = true;
			_holdFireInitialTargetId = target.GameObjectId;
			_holdFireInitialTargetPosition = target.Position;
		}
		if (target == null || !CombatTargetRequest.IsSightBlocked(position, target.Position))
		{
			return result;
		}
		result = Choose(request with
		{
			SightOrigin = position
		});
		if (result.Target != null)
		{
			return result;
		}
		return result with
		{
			HoldFire = true
		};
	}

	private static void Apply(in CombatTargetChoice decision)
	{
		IBattleChara target = decision.Target;
		if (target != null && !target.IsDead && target.IsTargetable)
		{
			if (Service.TargetManager.Target?.GameObjectId != target.GameObjectId)
			{
				Service.TargetManager.Target = target;
			}
		}
		else if (decision.HoldFire && Service.TargetManager.Target is IBattleNpc)
		{
			Service.TargetManager.Target = null;
		}
	}

	internal (Vector3 Position, float Radius)? SelectForNavigation(RunContext ctx, EncounterPlanningSnapshot snapshot)
	{
		CombatTargetChoice decision = Select(new CombatTargetRequest(ctx, BossFloor: true, Service.Condition[ConditionFlag.InCombat], ctx.Duty.PassageOpen, GetEngageRange(), snapshot));
		Apply(in decision);
		IBattleChara target = decision.Target;
		if (target == null)
		{
			return null;
		}
		return (target.Position, target.HitboxRadius);
	}

	public void Tick(RunContext context, bool isBossFloor, bool passageOpen, out string status, bool allowTreasureSupport = false, IBattleNpc? preventive = null)
	{
		status = "Select: idle";
		try
		{
			IPlayerCharacter localPlayer = Service.LocalPlayer;
			if (localPlayer == null || localPlayer.IsDead)
			{
				return;
			}
			bool flag = isBossFloor ? Service.Condition[ConditionFlag.InCombat] : CombatTargetingHelpers.CombatActive();
			float engageRange = GetEngageRange();
			ulong previousTarget = SelectedId;
			CombatTargetChoice decision = !flag && !passageOpen && !isBossFloor && preventive != null
                ? new CombatTargetChoice(preventive, preventive.NameId == 12227 ? "orthos-fitter-prevent" : "orthos-zaghnal-prevent")
                : SelectAttack(new CombatTargetRequest(context, isBossFloor, flag, passageOpen, engageRange, context.Encounters.Read(0uL).Encounter)
			{
				AllowTreasureSupport = allowTreasureSupport
			}, localPlayer.Position);
			IBattleChara target = decision.Target;
			SelectedId = target?.GameObjectId ?? 0;
            TargetingHoardBlocker = decision.Source == "hoard-blocker";
            Apply(in decision);
			if (target == null)
			{
				// Drop only our own stale target when a teammate's attacker disengages.
				if ((decision.Source == "summit-support" || (!isBossFloor && (flag || passageOpen))) && previousTarget != 0
					&& Service.TargetManager.Target?.GameObjectId == previousTarget)
					Service.TargetManager.Target = null;
				if (!flag && !passageOpen && Service.TargetManager.Target is IBattleChara battleChara && (!context.IsNewCombatTargetAllowed(battleChara) || context.IsCombatTargetSuppressed(battleChara.GameObjectId)))
				{
					Service.TargetManager.Target = null;
				}
				status = decision.Source + ": " + (decision.HoldFire ? "hold fire" : "no target");
			}
			else
			{
				status = decision.Source + " →" + target.Name.TextValue;
				if (!flag && (!passageOpen || decision.Source == "summit-support") && Vector2.DistanceSquared(new Vector2(localPlayer.Position.X, localPlayer.Position.Z), new Vector2(target.Position.X, target.Position.Z)) <= engageRange * engageRange)
				{
					context.PrepareCombat(target.GameObjectId);
				}
			}
			DateTime utcNow = DateTime.UtcNow;
			if (flag && target == null && decision.HoldFire && utcNow >= _nextHoldFireDiagnosticAt)
			{
				_nextHoldFireDiagnosticAt = utcNow.AddSeconds(5.0);
				CombatSightSample sight = _holdFireHasInitialTarget
					? CombatPositionNavigation.SampleSight(localPlayer.Position, _holdFireInitialTargetPosition)
					: default(CombatSightSample);
				float initialDistance = _holdFireHasInitialTarget
					? Vector3.Distance(localPlayer.Position, _holdFireInitialTargetPosition)
					: 0f;
				string clearingTargetId = context.ClearingTargetId.HasValue
					? context.ClearingTargetId.Value.ToString()
					: "null";
				Service.Log.Debug(
					$"[CombatAssist] hold-fire floor={context.Duty.Floor} clearingTargetId={clearingTargetId} initialTargetId={_holdFireInitialTargetId} initialDistance={initialDistance:0.0} sightNormal={sight.Normal} sightOffset={sight.Offset} sightHit=({sight.NormalHit.X:0.0},{sight.NormalHit.Y:0.0},{sight.NormalHit.Z:0.0}) offsetHit=({sight.OffsetHit.X:0.0},{sight.OffsetHit.Y:0.0},{sight.OffsetHit.Z:0.0})");
			}
			if (!(utcNow < _nextDiagnosticAt) || !(status == _lastDiagnosticStatus) || SelectedId != _lastDiagnosticTarget)
			{
				_nextDiagnosticAt = utcNow.AddSeconds(5.0);
				_lastDiagnosticStatus = status;
				_lastDiagnosticTarget = SelectedId;
				context.RecordDiagnostic?.Invoke("combat-assist-state", new
				{
					floor = context.Duty.Floor,
					status = status,
					autoSelect = true,
					inCombat = flag,
					passageOpen = passageOpen,
					engageRange = engageRange,
					currentTargetId = Service.TargetManager.Target?.GameObjectId,
					selectedTargetId = SelectedId,
					targetHp = target?.CurrentHp,
					clearingTargetId = context.ClearingTargetId
				});
			}
		}
		catch (Exception ex)
		{
			status = "Select: error";
			context.RecordDiagnostic?.Invoke("combat-assist-error", new
			{
				error = ex.ToString()
			});
			Service.Log.Error($"[CombatAssistPolicy] Tick error: {ex}");
		}
	}

	internal float GetEngageRange()
	{
		RowRef<ClassJob>? rowRef = Service.LocalPlayer?.ClassJob;
		uint num = rowRef?.RowId ?? 0;
		bool flag;
		if (num != _rangeJob || _engageRange == 0f)
		{
			_rangeJob = num;
			byte? b = rowRef?.Value.Role;
			if (b.HasValue)
			{
				byte valueOrDefault = b.GetValueOrDefault();
				if ((uint)(valueOrDefault - 3) <= 2u)
				{
					flag = true;
					goto IL_00ad;
				}
			}
			flag = false;
			goto IL_00ad;
		}
		goto IL_00c3;
		IL_00ad:
		_engageRange = (flag ? 25f : 3f);
		goto IL_00c3;
		IL_00c3:
		return _engageRange;
	}
}
