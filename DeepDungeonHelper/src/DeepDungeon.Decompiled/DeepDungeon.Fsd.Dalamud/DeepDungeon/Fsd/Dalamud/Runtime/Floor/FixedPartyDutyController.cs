#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Party;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Actions;
using DeepDungeon.Fsd.Dalamud.Coord;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;
using DeepDungeon.Fsd.Dalamud.Runtime.Helpers;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;
using DeepDungeon.Fsd.Runtime;
using FFXIVClientStructs.FFXIV.Client.Game;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using OmenTools.Extensions;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

/// <summary>
/// Fixed-party in-duty coordinator: offset leases for self death and raise,
/// native revive confirmation, Phoenix Down approach/use, and passage wait
/// callbacks. It never changes the user's configured offset itself; leases are
/// owned by YAxisAdjustController through FixedPartyOffsetBridge.
/// </summary>
internal sealed class FixedPartyDutyController : IDisposable
{
	private readonly FixedPartyRaiseTracker _raiseTracker = new();
	private NavigationHelper? _raiseNavigation;
	private readonly PartyRaiseApproach _approach = new();
	private RunContext? _owner;
	private DateTime _retryAt;
	private ulong _retryTarget;
	private bool _deathLease;
	private bool _raiseLease;
	private bool _raising;
	private FixedPartyRaiseCastState? _castState;
	private bool _loggedPhoenixCount;
	private bool _phoenixDownAvailable;
	private DateTime _nextPhoenixScanAtUtc = DateTime.MinValue;
	private ulong _raiseTargetId;
	private Vector3 _raiseTargetPosition;
	private DateTime _aliveStableSince;
	private DateTime _castStartedAt;
	private DateTime _leaseHeldSince;
	private int _lastFloor = int.MinValue;
	private bool _reviveClickLogged;
	private bool _reviveRejectedLogged;

	public bool IsDrivingRaiseMovement => _raising;
	public bool BlocksFloorExploration => _raising;

	public void Update(RunContext? context)
	{
		FarmingPlan? plan = context?.FarmingPlan;
		FixedPartyOffsetBridge.TeamActive = plan?.IsTeam == true && context?.Duty?.IsInDuty == true;
		if (plan == null || !plan.FixedParty.Enabled || context?.Duty == null || !context.Duty.IsInDuty)
		{
			FixedPartyRuntimeBridge.BlocksFloorExploration = false;
			ReleaseAll(context);
			// Emergency takeover may not have a fixed-party plan. Only observe
			// the party here; do not enable item permissions or raise automation.
			if (context?.Duty is { IsInDuty: true, IsBossFloor: false } && Service.PartyList.Length > 1)
			{
				FixedPartyRuntimeBridge.TeamSize = Service.PartyList.Length;
				FixedPartyRuntimeBridge.PassageWaitingForLivingPartyMembers = ShouldWaitForPassage;
			}
			return;
		}
		if (!ReferenceEquals(_owner, context))
		{
			ReleaseAll(null);
			_owner = context;
			_raiseTracker.Clear();
			_lastFloor = int.MinValue;
			FixedPartyOffsetBridge.TeamActive = plan.IsTeam;
		}
		if (context.Duty.Floor != _lastFloor)
		{
			_lastFloor = context.Duty.Floor;
			_raiseTracker.OnFloorChanged(_lastFloor);
			_retryTarget = 0;
			_retryAt = default;
			CancelRaise(context);
		}
		IPlayerCharacter? local = Service.LocalPlayer;
		if (local == null)
		{
			ReleaseAll(context);
			return;
		}
		FixedPartyOffsetBridge.TeamRanged = plan.IsTeam && TeamPolicy.Ranged(local.ClassJob.RowId);
		FixedPartyRuntimeBridge.LeaderWaitOutside = plan.IsTeam && !plan.TeamMember && !context.Duty.IsBossFloor;
		FixedPartyRuntimeBridge.TeamSize = plan.IsTeam && plan.MemberCount > 0 ? plan.MemberCount + 1 : Service.PartyList.Length;
		FixedPartyRuntimeBridge.PassageWaitingForLivingPartyMembers = ShouldWaitForPassage;
		if (!_loggedPhoenixCount)
		{
			_loggedPhoenixCount = true;
			bool found = DeepDungeonLootTracker.TryGetItemCount(FixedPartyRaisePolicy.PhoenixDownItemId, out int phoenixCount, out _);
			Service.Log.Info($"[FixedParty] phoenix-down itemId={FixedPartyRaisePolicy.PhoenixDownItemId} bagCount={(found ? phoenixCount : -1)}");
		}
		if (local.IsDead)
		{
			_aliveStableSince = DateTime.MinValue;
            context.Rescue.Reset();
            CancelRaise(context);
			if (!_deathLease)
			{
				_deathLease = true;
                _reviveClickLogged = _reviveRejectedLogged = false;
				FixedPartyOffsetBridge.AcquireOnce(FixedPartyOffsetBridge.SelfDeathLease);
				Service.Log.Info("[FixedParty] self-death offset lease acquired");
			}
			TryConfirmNativeRevive();
			return;
		}
		if (_deathLease)
		{
			if (_aliveStableSince == DateTime.MinValue)
			{
				_aliveStableSince = DateTime.UtcNow;
			}
			if (!Service.Condition[ConditionFlag.OccupiedInEvent]
				&& !Service.Condition[ConditionFlag.OccupiedInQuestEvent]
				&& !Service.Condition[ConditionFlag.OccupiedInCutSceneEvent]
				&& DateTime.UtcNow - _aliveStableSince >= TimeSpan.FromMilliseconds(500))
			{
				_deathLease = false;
				_aliveStableSince = DateTime.MinValue;
				FixedPartyOffsetBridge.Release(FixedPartyOffsetBridge.SelfDeathLease);
				Service.Log.Info("[FixedParty] self-death offset lease released after revive stabilize");
			}
		}
		var now=Environment.TickCount64;
        try { context.Rescue.Observe(context,plan,local,now); }
        catch(Exception ex)
        {
            context.Rescue.ApplyTurn(default,0,now);
            context.Rescue.Yield();
            context.Rescue.Report(context,"roster-unavailable",now,ex.GetType().Name);
            CancelRaise(context);
            return;
        }
        if (PartyReturnPolicy.Enabled(plan,context.Duty.DungeonId,context.Duty.Floor) &&
            (!context.Rescue.AllowFeather(now,context.Duty.ReturnProgress>=11) ||
             CombatTargetingHelpers.CombatActive() || MechanicExecutionState.ActionsBlocked ||
             MechanicExecutionState.MovementBlocked))
        {
            CancelRaise(context);
            return;
        }
        UpdateRaise(context, local, plan);
	}

	private unsafe void TryConfirmNativeRevive()
	{
		try
		{
			if (_reviveClickLogged || !DeepDungeonUi.TryGetVisibleAddon("SelectYesno", out AtkUnitBase* addon)
				|| addon == null || !addon->IsAddonAndNodesReady())
			{
				return;
			}
			if (!DeepDungeonUi.TryGetConfirmationPromptText(addon, out string prompt, out string readError,plainText:true)
                || !KnownRevivePrompt(prompt))
			{
				if (!_reviveRejectedLogged)
				{
					_reviveRejectedLogged = true;
					Service.Log.Info($"[FixedParty] SelectYesno not a revive prompt; refusing blind click: {readError}");
				}
				return;
			}
			var popup=(AddonSelectYesno*)addon;
            var yes=popup->YesButton;
            var check=popup->ConfirmCheckBox;
            if (check!=null && check->OwnerNode!=null && check->OwnerNode->IsVisible()) return;
            if (yes==null || yes==popup->NoButton || !yes->IsEnabled || yes->OwnerNode==null || !yes->OwnerNode->IsVisible() ||
                Service.LocalPlayer?.IsDead!=true || !DeepDungeonUi.TryGetVisibleAddon("SelectYesno",out var live) ||
                live!=addon || !DeepDungeonUi.TryGetConfirmationPromptText(live,out string second,out _,plainText:true) ||
                second!=prompt) return;
            _reviveClickLogged=true;
            bool sent=DeepDungeonUi.Fire(live,0);
            Service.Log.Info($"[FixedParty] revive SelectYesno confirmed once, sent={sent}");
		}
		catch (Exception ex)
		{
			Service.Log.Warning("[FixedParty] revive confirm failed: " + ex.Message);
		}
	}

	private static bool KnownRevivePrompt(string text)
    {
        if (FixedPartyRevivePromptPolicy.ShouldConfirm(text)) return true;
        var question=Service.DataManager.GetExcelSheet<Lumina.Excel.Sheets.Addon>().GetRowOrDefault(112);
        return !string.IsNullOrWhiteSpace(text) && question is { } row &&
            ExitWindowText.Clean(row.Text.ToString())==ExitWindowText.Clean(text);
    }

    private unsafe void UpdateRaise(RunContext context, IPlayerCharacter local, FarmingPlan plan)
	{
		DateTime now = DateTime.UtcNow;
		if (context.Duty.IsTransitioning || context.Duty.StateReadFailed ||
			Service.Condition[ConditionFlag.InCombat] || Service.Condition[ConditionFlag.BetweenAreas] ||
			Service.Condition[ConditionFlag.BetweenAreas51])
		{
			CancelRaise(context);
			return;
		}
		List<FixedPartyRaiseCandidate> party = BuildParty(local);
		foreach (var candidate in party)
		{
			if (candidate.IsSelf || !candidate.IsOnline || !candidate.IsAlive) continue;
			_raiseTracker.ResetTargetIfAlive(candidate.EntityId, true);
			if (_retryTarget == candidate.EntityId) _retryTarget = 0;
		}
		FixedPartyRaiseCandidate? target = party.Cast<FixedPartyRaiseCandidate?>().FirstOrDefault(c =>
			c!.Value.IsSelf == false && c.Value.IsOnline && c.Value.InDuty && !c.Value.IsAlive && !c.Value.HasPendingRaise);
		if (_raising && !PartyRaiseApproach.SameTarget(_raiseTargetId, target))
		{
			// A manual revive can replace the first dead candidate with a different person.
			var previous = party.FirstOrDefault(p => p.EntityId == _raiseTargetId);
			EndRaise(context, previous.IsAlive ? "revived" : "target-changed");
			return;
		}
		if (!target.HasValue || (_retryTarget == target.Value.EntityId && now < _retryAt))
			return;
		// Party revival also requests ground height. Defer it, releasing movement
		// to normal combat, while a mimic is close to either end of the approach.
		if (!context.Duty.IsBossFloor && context.Configuration.FlexibleDynamicOffsetEnabled
			&& PriorityAggroTargeting.MimicNearby(local.Position, ResolvePosition(target.Value.EntityId) ?? local.Position))
		{
			if (_raising || _raiseLease) CancelRaise(context);
			return;
		}
		if (now >= _nextPhoenixScanAtUtc)
		{
			_nextPhoenixScanAtUtc = now.AddSeconds(1.0);
			_phoenixDownAvailable = DeepDungeonLootTracker.TryGetItemCount(FixedPartyRaisePolicy.PhoenixDownItemId, out int cachedCount, out _) && cachedCount > 0;
			if (_phoenixDownAvailable) _loggedPhoenixCount = true;
			int selfIndex = party.FindIndex(c => c.IsSelf);
			if (selfIndex >= 0)
			{
				party[selfIndex] = party[selfIndex] with { HasPhoenixDown = _phoenixDownAvailable };
			}
		}
		int attempts = _raiseTracker.Attempts(target.Value.EntityId);
		bool deferred = _raiseTracker.IsDeferred(target.Value.EntityId);
		bool contextEligible = FixedPartyRaisePolicy.IsEligibleContext(true, context.Duty.IsInDuty, context.Duty.IsBossFloor, context.Duty.PassageOpen && !context.Rescue.Active, inCombat: false, localPlayerAlive: true);
		FixedPartyRaiseCandidate self = party.FirstOrDefault(c => c.IsSelf);
		FixedPartyRaiseCandidate targetCandidate = target.Value;
		if (context.Rescue.Active && _castStartedAt==default &&
            (ResolvePosition(targetCandidate.EntityId) is not Vector3 near ||
                Vector3.Distance(local.Position,near)>FixedPartyRaisePolicy.UseDistance ||
                !FloorExplorationController.ClearForGround(local.Position,near)))
        {
            CancelRaise(context);
            return;
        }
        if ((!context.Rescue.Active && !FixedPartyRaisePolicy.IsLowestEligibleActor(party, local.EntityId, contextEligible, _raiseTracker.Attempts, _raiseTracker.IsDeferred))
			|| !FixedPartyRaisePolicy.ShouldAttemptTarget(in self, in targetCandidate, contextEligible, attempts, deferred))
		{
			CancelRaise(context);
			return;
		}
		if (!_raising)
		{
			_raising = true;
			FixedPartyRuntimeBridge.BlocksFloorExploration = true;
			_raiseTargetId = target.Value.EntityId;
			_raiseTargetPosition = target.Value.IsTargetable ? ResolvePosition(target.Value.EntityId) ?? local.Position : local.Position;
			context.Navigator.CancelAll();
			_approach.Reset();
			RecordRaise(context, "begin");
		}
		IGameObject? targetObject = Service.GameObjects.SearchByEntityId((uint)_raiseTargetId);
		if (targetObject is not IPlayerCharacter pc || !pc.IsDead)
		{
			EndRaise(context, "no-longer-down");
			return;
		}
		_raiseTargetPosition = targetObject.Position;
		float distance = Vector3.Distance(local.Position, _raiseTargetPosition);
		if (!float.IsFinite(distance))
		{
			EndRaise(context, "invalid-position");
			return;
		}
		if (_castStartedAt == default && distance > FixedPartyRaisePolicy.UseDistance)
		{
			_raiseNavigation ??= new NavigationHelper(context.Navigator);
			var state = _raiseNavigation.Navigate(_raiseTargetPosition, local.Position, FixedPartyRaisePolicy.UseDistance);
			if (_approach.Exhausted(Environment.TickCount64, local.Position, distance, state))
			{
				bool gaveUp = _raiseTracker.RecordAttemptFailed(_raiseTargetId);
				_retryTarget = _raiseTargetId;
				_retryAt = now.AddSeconds(1);
				RecordRaise(context, gaveUp ? "deferred" : "retry", state, distance);
				CancelRaise(context);
			}
			return;
		}
		PartyRaiseApproach.Release(ref _raiseNavigation);
		_approach.Reset();
		if (!_raiseLease)
		{
			_raiseLease = true;
			_castStartedAt = default;
			_leaseHeldSince = now;
			FixedPartyOffsetBridge.AcquireOnce(FixedPartyOffsetBridge.PartyRaiseLease);
			Service.Log.Info("[FixedParty] raise offset lease acquired");
			return;
		}
		if (_castStartedAt == default)
        {
            if (!float.IsFinite(CombatPositionNavigation.ObservedOffset) || Math.Abs(CombatPositionNavigation.ObservedOffset)>.1f)
            {
                if ((now-_leaseHeldSince).TotalSeconds>3) { _retryTarget=target.Value.EntityId; _retryAt=now.AddSeconds(20); CancelRaise(context); }
                return;
            }
            if (now - _leaseHeldSince < TimeSpan.FromMilliseconds(FixedPartyRaisePolicy.StabilizeMilliseconds))
			{
				return;
			}
			_raiseTargetId = target.Value.EntityId;
			_raiseTargetPosition = targetObject.Position;
			bool ready = FsdItemExecutor.IsItemReady(FixedPartyRaisePolicy.PhoenixDownItemId);
			bool used = ready && FsdActionExecutor.TryUseAction(ActionType.Item, FixedPartyRaisePolicy.PhoenixDownItemId, targetObject.GameObjectId, requireReady: true);
			_castStartedAt = now;
			_castState = new FixedPartyRaiseCastState();
			Service.Log.Info($"[FixedParty] phoenix-down dispatch target={_raiseTargetId} ready={ready} accepted={used}");
			if (!used)
			{
				_raiseTracker.RecordAttemptFailed(_raiseTargetId);
				ReleaseRaiseLeaseOnly();
				CancelRaise(context);
			}
			return;
		}
		bool targetAlive = !pc.IsDead;
		bool isCasting = Service.Condition[ConditionFlag.Casting] || local.IsCasting;
		FixedPartyRaiseCastAction castAction = (_castState ??= new FixedPartyRaiseCastState()).Tick(isCasting, targetAlive, now - _castStartedAt);
		if (castAction != FixedPartyRaiseCastAction.Continue)
		{
			if (castAction != FixedPartyRaiseCastAction.Success)
			{
				_raiseTracker.RecordAttemptFailed(_raiseTargetId);
				Service.Log.Info($"[FixedParty] raise ended target={_raiseTargetId} action={castAction} isCasting={isCasting}");
			}
			else
			{
				_raiseTracker.ResetTargetIfAlive(_raiseTargetId, true);
			}
			CancelRaise(context);
		}
	}

	private List<FixedPartyRaiseCandidate> BuildParty(IPlayerCharacter local)
	{
		List<FixedPartyRaiseCandidate> list = new();
		for (int i = 0; i < Service.PartyList.Length; i++)
		{
			IPartyMember? member = Service.PartyList[i];
			if (member == null)
			{
				continue;
			}
			IGameObject? obj = Service.GameObjects.SearchByEntityId(member.EntityId);
			IPlayerCharacter? pc = obj as IPlayerCharacter;
			bool online = pc != null && obj != null;
			bool self = member.EntityId == local.EntityId;
			bool pending=false;
            if (pc?.IsDead==true)
                foreach (var status in member.Statuses)
                    if (status.StatusId is 148 or 1140) { pending=true; break; }
            list.Add(new FixedPartyRaiseCandidate(i, member.EntityId, self, pc != null && !pc.IsDead, online, true, self ? _phoenixDownAvailable : true, pending, obj != null));
		}
		return list;
	}

	private Vector3? ResolvePosition(ulong entityId)
	{
		return Service.GameObjects.SearchByEntityId((uint)entityId)?.Position;
	}

	private bool ShouldWaitForPassage(Vector3 target)
	{
		// Missing or temporarily untargetable players are not proof of arrival.
		// Offset users may be at different heights on the same trigger.
		IPlayerCharacter? local = Service.LocalPlayer;
		if (local == null || local.IsDead || _owner?.Rescue.Active==true ||
            Service.PartyList.Length != FixedPartyRuntimeBridge.TeamSize) return true;
		for (int i = 0; i < Service.PartyList.Length; i++)
		{
			IPartyMember? member = Service.PartyList[i];
			if (member == null || member.EntityId == 0) return true;
			if (member.EntityId == local.EntityId) continue;
			if (Service.GameObjects.SearchByEntityId(member.EntityId) is not IPlayerCharacter pc) return true;
			if (pc.IsDead || (pc.StatusFlags & global::Dalamud.Game.ClientState.Objects.Enums.StatusFlags.InCombat) != 0
                || !new NavigationRange(1.5f).Contains(pc.Position, target)) return true;
		}
		return false;
	}

	private void ReleaseRaiseLeaseOnly()
	{
		if (_raiseLease)
		{
			_raiseLease = false;
			FixedPartyOffsetBridge.Release(FixedPartyOffsetBridge.PartyRaiseLease);
			Service.Log.Info("[FixedParty] raise offset lease released");
		}
	}

	private void RecordRaise(RunContext context, string stage, NavigationState? state = null, float? distance = null)
	{
		context.RecordDiagnostic?.Invoke("party-raise", new { floor = context.Duty.Floor, stage,
			target = _raiseTargetId, attempts = _raiseTracker.Attempts(_raiseTargetId),
			path = state?.ToString(), distance, leased = _raiseLease, blocked = FixedPartyRuntimeBridge.BlocksFloorExploration });
	}

	private void CancelRaise(RunContext? context) => EndRaise(context, "released");

	private void EndRaise(RunContext? context, string reason)
	{
		var target = _raiseTargetId;
		PartyRaiseApproach.Release(ref _raiseNavigation);
		_approach.Reset();
		ReleaseRaiseLeaseOnly();
		if (_raising)
		{
			_raising = false;
			FixedPartyRuntimeBridge.BlocksFloorExploration = false;
			_raiseTargetId = 0uL;
			_castStartedAt = default;
			_castState = null;
			_leaseHeldSince = default;
			context?.RecordDiagnostic?.Invoke("party-raise", new { floor = context.Duty.Floor,
				stage = reason, target, leased = _raiseLease, blocked = FixedPartyRuntimeBridge.BlocksFloorExploration });
		}
	}

	private void ReleaseAll(RunContext? context)
    {
        _owner?.Rescue.Reset();
		CancelRaise(context);
		FixedPartyRuntimeBridge.BlocksFloorExploration = false;
		if (_deathLease)
		{
			_deathLease = false;
			_aliveStableSince = DateTime.MinValue;
			FixedPartyOffsetBridge.Release(FixedPartyOffsetBridge.SelfDeathLease);
			Service.Log.Info("[FixedParty] self-death offset lease released on leave/stop");
		}
		_reviveClickLogged = false;
		_reviveRejectedLogged = false;
		_loggedPhoenixCount = false;
		_phoenixDownAvailable = false;
		_nextPhoenixScanAtUtc = DateTime.MinValue;
		if (context?.Duty?.IsInDuty != true || context.FarmingPlan?.FixedParty.Enabled != true)
			_owner = null;
		FixedPartyOffsetBridge.TeamRanged = false;
		FixedPartyRuntimeBridge.LeaderWaitOutside = false;
		FixedPartyRuntimeBridge.TeamSize = 0;
		FixedPartyOffsetBridge.TeamActive = false;
		FixedPartyRuntimeBridge.PassageWaitingForLivingPartyMembers = null;
	}

	public void Dispose()
	{
		ReleaseAll(null);
		_raiseTracker.Clear();
		FixedPartyOffsetBridge.Release(FixedPartyOffsetBridge.SelfDeathLease);
		FixedPartyOffsetBridge.Release(FixedPartyOffsetBridge.PartyRaiseLease);
	}
}
