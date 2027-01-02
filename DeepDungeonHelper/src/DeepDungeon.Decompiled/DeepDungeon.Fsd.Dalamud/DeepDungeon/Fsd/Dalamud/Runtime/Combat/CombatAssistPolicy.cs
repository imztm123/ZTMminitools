using System;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Encounter;
using DeepDungeon.Fsd.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Helpers;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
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
    private readonly BossStartWatch _startWatch = new();

    private (ulong Id, uint Hp, DateTime Frame, OutputRepair Repair) _outputRequest;

    internal void ApplyOutputRecovery(RunContext ctx, FsdRotationController rotation, in DeepDungeonStateSnapshot state, bool blocked)
    {
        var request = _outputRequest;
        _outputRequest = default;
        if (request.Id == 0 || blocked || request.Frame != Service.Framework.LastUpdateUTC ||
            request.Id != SelectedId || ctx.StatusIsError || ctx.DutyCompletionObserved || ctx.DutyFailureObserved ||
            ctx.Duty.DungeonId != state.DungeonId || ctx.Duty.Floor != state.Floor || ctx.Duty.IsTransitioning ||
            MechanicExecutionState.MovementBlocked || Service.Condition[ConditionFlag.Casting] ||
            Service.LocalPlayer is not { IsDead:false, IsCasting:false } ||
            Service.TargetManager.Target is not IBattleChara { IsDead:false, IsTargetable:true } target ||
            target.GameObjectId != request.Id || target.CurrentHp != request.Hp) return;
        // The same live target must still own the current frame. Never clear it
        // or pick a nearby unengaged enemy during recovery.
        Service.TargetManager.Target = target;
        if (Service.TargetManager.Target?.GameObjectId != request.Id) return;
        bool accepted = rotation.RecoverStalled(state,ctx.Configuration.Rotation.Provider,
            request.Repair == OutputRepair.Restart,blocked);
        ctx.RecordDiagnostic?.Invoke("combat-output-retry", new {
            floor=state.Floor, targetId=request.Id, repair=request.Repair.ToString(),accepted });
    }

    private void CheckOutput(RunContext ctx, FloorExplorationController floor, IPlayerCharacter player,
        IBattleChara target, bool hold, CombatReach reach)
    {
        bool ready = !hold && !ctx.DutyCompletionObserved && !ctx.DutyFailureObserved &&
            !ctx.Duty.IsTransitioning && !ctx.Duty.StateReadFailed && !ctx.StatusIsError &&
            !MechanicExecutionState.ActionsBlocked && !MechanicExecutionState.MovementBlocked &&
            ctx.Encounters is not EncounterMechanicHost { GazeTurn: not null } &&
            ctx.Encounters is not EncounterMechanicHost { WaitingForSerenity: true } &&
            !player.IsCasting && !Service.Condition[ConditionFlag.Casting] &&
            Service.Condition[ConditionFlag.InCombat] && CombatTargetingHelpers.IsFighting(target) &&
            target.IsTargetable && !target.IsDead && target.CurrentHp > 0 && reach.Adjusted <= reach.Range &&
            Service.TargetManager.Target?.GameObjectId == target.GameObjectId;
        var repair = floor.ObserveOutput(target,player.EntityId,ready,DateTime.UtcNow);
        if (repair == OutputRepair.None) return;
        foreach (var effect in player.StatusList)
            if (CombatPositionRecoveryController.IsTemporaryActionLock(effect.StatusId,effect.RemainingTime)) return;
        if (repair == OutputRepair.Alert)
        {
            Service.Chat.Print(L10n.Text($"[深宫引路人] 第 {ctx.Duty.Floor} 层持续没有对敌输出，请检查循环并手动接管。",
                $"[DDH] No enemy attacks on floor {ctx.Duty.Floor}. Check your rotation and take over."));
            return;
        }
        if (repair == OutputRepair.Reposition)
        {
            bool requested = reach.Range >= 15 && floor.RepositionForOutput(target.GameObjectId,player.Position);
            ctx.RecordDiagnostic?.Invoke("combat-output-reposition",new {floor=ctx.Duty.Floor, targetId=target.GameObjectId, requested});
            return;
        }
        _outputRequest = (target.GameObjectId,target.CurrentHp,Service.Framework.LastUpdateUTC,repair);
    }
    private (ulong Id, CombatReach Reach, DateTime Frame) _readyBoss;

    internal void CheckBossStart(RunContext ctx, bool blocked, Func<FsdRotationProvider,FsdRotationState> read)
    {
        var (id, reach, frame) = _readyBoss;
        if (blocked || ctx.DutyCompletionObserved || ctx.Duty.PassageOpen ||
            ctx.Configuration.Rotation.Provider != FsdRotationProvider.RotationSolverReborn ||
            id == 0 || frame != Service.Framework.LastUpdateUTC ||
            Service.TargetManager.Target is not IBattleChara { IsDead:false, IsTargetable:true, CurrentHp:>0 } mob ||
            mob.GameObjectId != id)
        {
            _startWatch.Reset();
            return;
        }
        long now = Environment.TickCount64;
        if (!_startWatch.SampleDue(id, now)) return;
        var rotation = read(FsdRotationProvider.RotationSolverReborn);
        if (!_startWatch.Retry(now, rotation)) return;
        var data = new { floor = ctx.Duty.Floor, targetId = id, distance = reach.Center,
            hitbox = reach.Hitbox, engageRange = reach.Range, adjustedDistance = reach.Adjusted,
            rotationState = rotation.ToString(), inCombat = false };
        ctx.RecordDiagnostic?.Invoke("combat-start-stalled", data);
        ctx.PrepareCombat(id, retry:true);
        ctx.RecordDiagnostic?.Invoke("combat-start-retry", data);
    }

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
        _readyBoss = default;
        _startWatch.Reset();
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
				if (request.Context.Rescue.Active && !request.InCombat)
                    return new CombatTargetChoice(null, "return-target-out-of-range", HoldFire: true);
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

    private CombatTargetChoice SelectEscapeTarget(in CombatTargetRequest request, Vector3 position)
    {
        string source = request.Context?.PartyRecovery==true ? "party-recovery-aggro" : "orthos-escape-aggro";
        var hints = request.Snapshot?.Hints;
        if (!request.InCombat || request.BossFloor || MechanicExecutionState.ActionsBlocked ||
            hints?.HoldFire == true || hints?.ForceCancelCast == true ||
            (hints?.Mode == BossMod.AIHints.SpecialMode.Pyretic && hints.ModeActive(DateTime.UtcNow)))
            return new(null, source, HoldFire: true);

        // Restrict even a target directive to a living enemy on our own enmity list.
        ulong? required = null;
        if (_encounter.TrySelect(in request, out var directive))
        {
            if (directive.HoldFire || directive.Target == null) return new(null, source, HoldFire: true);
            required = directive.Target.GameObjectId;
        }
        var mob = PriorityAggroTargeting.Pick(request.Context, out _,
            required.HasValue ? actor => actor.GameObjectId == required.Value : null,
            position, request.Range, includeOrdinary: true);
        return new(mob, source, HoldFire: mob == null);
    }

	// Never revive an excluded, obscured or abandoned target just to keep a pull stable.
    private static bool CanKeepFirst(RunContext ctx, IBattleChara first, Vector3 origin, float range) =>
        !ctx.HasHoardBlocker && first.IsTargetable && !first.IsDead && first.CurrentHp > 0 &&
        ctx.IsNewCombatTargetAllowed(first) && !ctx.IsCombatTargetSuppressed(first.GameObjectId) &&
        CombatPositionNavigation.CheckAttack(origin, first.Position, range).Allowed;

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

	private readonly Coord.BossOpening _opening = new();

	internal Coord.BossNavigationTarget? SelectForNavigation(RunContext ctx, EncounterPlanningSnapshot snapshot)
	{
		CombatTargetChoice decision = Select(new CombatTargetRequest(ctx, BossFloor: true, Service.Condition[ConditionFlag.InCombat], ctx.Duty.PassageOpen, GetEngageRange(), snapshot));
		Apply(in decision);
		IBattleChara target = decision.Target;
		bool primary = target != null && target.GameObjectId == snapshot.EncounterId && target.BaseId == snapshot.BossOID;
		bool eligible = primary && snapshot.EncounterId != 0 && Service.LocalPlayer is { IsDead: false } &&
			Service.TargetManager.Target?.GameObjectId == snapshot.EncounterId && target.IsTargetable &&
			!target.IsDead && target.CurrentHp > 0 && !decision.HoldFire &&
			!MechanicExecutionState.ActionsBlocked && !MechanicExecutionState.MovementBlocked;
		bool engaged = Service.Condition[ConditionFlag.InCombat] || ctx.Duty.PassageOpen ||
			ctx.DutyCompletionObserved || ctx.DutyFailureObserved || (primary && target.CurrentHp < target.MaxHp);
		bool prepared = eligible && ctx.PreparedCombatTarget == snapshot.EncounterId;
		var opening = _opening.Step(snapshot, Service.LocalPlayer?.Position ?? default, DateTime.UtcNow,
			prepared, engaged, eligible ? GetEngageRange() : 0);
		if (Coord.Pt99ArenaGuard.Active(snapshot) && _opening.Exhausted && prepared && !engaged)
		{
			ctx.StatusLine = L10n.Text("首领未进战，已停止接近，请检查输出并手动接管。", "Boss did not engage. Check rotation and take over.");
			ctx.RecordDiagnostic?.Invoke("boss-opening-exhausted", new { snapshot.EncounterId, snapshot.BossOID });
			ctx.StatusIsError = true;
		}
		if (target == null)
		{
			return null;
		}
		return new Coord.BossNavigationTarget(target.Position, target.HitboxRadius, opening);
	}

	public void Tick(RunContext context, bool isBossFloor, bool passageOpen, out string status, bool allowTreasureSupport = false, IBattleNpc? preventive = null,
        FloorExplorationController? floor = null, bool evadeOnly = false)
	{
		status = "Select: idle";
        _readyBoss = default;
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
            var snapshot = context.Encounters.Read(0uL).Encounter;
            if (snapshot != null && snapshot.Territory != (ushort)Service.ClientState.TerritoryType) snapshot = null;
            CombatTargetChoice decision = evadeOnly
                ? SelectEscapeTarget(new CombatTargetRequest(context, isBossFloor, flag, passageOpen, engageRange, snapshot), localPlayer.Position)
                : !flag && !passageOpen && !isBossFloor && preventive != null
                ? new CombatTargetChoice(preventive, preventive.NameId == 12227 ? "orthos-fitter-prevent" : "orthos-zaghnal-prevent")
                : SelectAttack(new CombatTargetRequest(context, isBossFloor, flag, passageOpen, engageRange, snapshot)
			{
				AllowTreasureSupport = allowTreasureSupport
			}, localPlayer.Position);
			IBattleChara target = decision.Target;
            // Arbitrate before giving the target to the item policy, ACR or auto-attack.
            var pulls = isBossFloor || evadeOnly ? null : floor?.Pulls;
            var now = DateTime.UtcNow;
            ulong candidateId = target?.GameObjectId ?? 0;
            var pull = pulls?.Decide(candidateId, now, flag) ?? PullDecision.Allow;
            // Do not immediately restart the same neutral pull while navigation is
            // replacing its failed firing point. Engaged targets still take priority.
            if (!flag && !isBossFloor && !passageOpen && !evadeOnly &&
                (context.PullResets.Holding(context.ClearingTargetId ?? 0,now) || target!=null && context.CoolingNewPull(target)) &&
                (target==null || !CombatTargetingHelpers.IsFighting(target)))
            {
                Suspend();
                status="pull-reset-reposition";
                return;
            }
            bool support = decision.Source == "summit-support" ||
                (pull != PullDecision.Allow && target != null && context.FarmingPlan?.IsTeam == true &&
                    DefaultTargetProvider.IsTeamAttacker(target, localPlayer.GameObjectId));
            if (support) pull = PullDecision.Allow;
            if (pull != PullDecision.Allow)
            {
                // Only retain our actual hard target. A lost target must not be re-acquired
                // through a wall or override a mechanic stop or a manual target change.
                if (pull == PullDecision.KeepFirst && target != null && !decision.HoldFire &&
                    decision.Source != "encounter" && previousTarget == pulls.Pending(now) &&
                    Service.TargetManager.Target is IBattleChara first && first.GameObjectId == previousTarget &&
                    CanKeepFirst(context, first, localPlayer.Position, engageRange))
                    decision = new CombatTargetChoice(first, "pull-pending");
                else
                {
                    if (pull == PullDecision.KeepFirst) pull = PullDecision.WaitForContact;
                    decision = new CombatTargetChoice(null,
                        pull == PullDecision.WaitForChest ? "chest-no-new-pull" : "pull-wait-contact");
                }
                _decision = decision;
                target = decision.Target;
                // Select() caches even a rejected candidate. Keep ownership accurate
                // if BeforeCombat suspends this tick to use a floor item.
                SelectedId = target?.GameObjectId ?? previousTarget;
            }
            // Test the actual winning candidate, never an arbitrary nearby mob or a stale clearing ID.
            if (!isBossFloor && !passageOpen && floor?.Items.MonitoringRanged == true &&
                floor.Items.BeforeCombat(target,localPlayer,engageRange,flag,decision.HoldFire,floor.Survey))
            {
                if (!flag) Suspend();
                status = "waiting-for-serenity";
                return;
            }
			SelectedId = target?.GameObjectId ?? 0;
            TargetingHoardBlocker = decision.Source == "hoard-blocker";
            Apply(in decision);
			if (target == null)
			{
				// Drop only our own stale target when a teammate's attacker disengages.
				if ((pull != PullDecision.Allow || decision.Source == "summit-support" || (!isBossFloor && (flag || passageOpen))) && previousTarget != 0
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
                var hints = snapshot?.Hints;
                bool hold = decision.HoldFire || hints?.HoldFire == true || hints?.ForceCancelCast == true ||
                    (hints?.Mode == BossMod.AIHints.SpecialMode.Pyretic && hints.ModeActive(DateTime.UtcNow));
                var reach = CombatReach.Measure(localPlayer.Position, target.Position, target.HitboxRadius, engageRange);
                if (!isBossFloor && !evadeOnly && floor != null && flag)
                    CheckOutput(context,floor,localPlayer,target,hold,reach);
                if (reach.CanPrepare(flag, passageOpen && (isBossFloor || decision.Source != "summit-support"),
                        hold, MechanicExecutionState.ActionsBlocked, isBossFloor && snapshot?.BossDead == true,
                        target.IsTargetable && !target.IsDead && target.CurrentHp > 0 &&
                        Service.TargetManager.Target?.GameObjectId == target.GameObjectId))
                {
                    context.PrepareCombat(target.GameObjectId);
                    // Holding a substitute must never extend the wait. A real candidate
                    // can refresh coverage while the rotation still has the target.
                    if (pull == PullDecision.Allow && !passageOpen && !support)
                        pulls?.Prepared(target.GameObjectId, now);
                    if (isBossFloor) _readyBoss = (target.GameObjectId, reach, Service.Framework.LastUpdateUTC);
                }
			}
			DateTime utcNow = DateTime.UtcNow;
			if (!evadeOnly && flag && target == null && decision.HoldFire && utcNow >= _nextHoldFireDiagnosticAt)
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
					clearingTargetId = context.ClearingTargetId,
                    candidateId, pendingPull = pulls?.Pending(now), pullDecision = pull.ToString()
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
