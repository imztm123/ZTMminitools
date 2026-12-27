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
		if (context.Duty.Floor != _lastFloor)
		{
			_lastFloor = context.Duty.Floor;
			_raiseTracker.OnFloorChanged(_lastFloor);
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
			CancelRaise(context);
			if (!_deathLease)
			{
				_deathLease = true;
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
		UpdateRaise(context, local, plan);
	}

	private unsafe void TryConfirmNativeRevive()
	{
		try
		{
			if (!DeepDungeonUi.TryGetAddon("SelectYesno", out AtkUnitBase* addon)
				|| addon == null || !addon->IsAddonAndNodesReady())
			{
				return;
			}
			if (!DeepDungeonUi.TryGetConfirmationPromptText(addon, out string prompt, out string readError)
				|| !FixedPartyRevivePromptPolicy.ShouldConfirm(prompt))
			{
				if (!_reviveRejectedLogged)
				{
					_reviveRejectedLogged = true;
					Service.Log.Info($"[FixedParty] SelectYesno not a revive prompt; refusing blind click: {readError}");
				}
				return;
			}
			if (!_reviveClickLogged)
			{
				_reviveClickLogged = true;
				Service.Log.Info("[FixedParty] revive SelectYesno prompt matched; clicking yes");
			}
			DeepDungeonUi.Fire(addon, 1);
		}
		catch (Exception ex)
		{
			Service.Log.Warning("[FixedParty] revive confirm failed: " + ex.Message);
		}
	}

	private unsafe void UpdateRaise(RunContext context, IPlayerCharacter local, FarmingPlan plan)
	{
		DateTime now = DateTime.UtcNow;
		if (Service.Condition[ConditionFlag.InCombat] || Service.Condition[ConditionFlag.BetweenAreas])
		{
			CancelRaise(context);
			return;
		}
		List<FixedPartyRaiseCandidate> party = BuildParty(local);
		FixedPartyRaiseCandidate? target = party.Cast<FixedPartyRaiseCandidate?>().FirstOrDefault(c =>
			c!.Value.IsSelf == false && c.Value.IsOnline && c.Value.InDuty && !c.Value.IsAlive && !c.Value.HasPendingRaise);
		if (target == null)
		{
			CancelRaise(context);
			return;
		}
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
		bool contextEligible = FixedPartyRaisePolicy.IsEligibleContext(true, context.Duty.IsInDuty, context.Duty.IsBossFloor, context.Duty.PassageOpen, inCombat: false, localPlayerAlive: true);
		FixedPartyRaiseCandidate self = party.FirstOrDefault(c => c.IsSelf);
		FixedPartyRaiseCandidate targetCandidate = target.Value;
		if (!FixedPartyRaisePolicy.IsLowestEligibleActor(party, local.EntityId, contextEligible, _raiseTracker.Attempts, _raiseTracker.IsDeferred)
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
			_raiseNavigation ??= new NavigationHelper(context.Navigator);
		}
		IGameObject? targetObject = Service.GameObjects.SearchByEntityId((uint)_raiseTargetId);
		if (targetObject == null)
		{
			CancelRaise(context);
			return;
		}
		_raiseTargetPosition = targetObject.Position;
		float distance = Vector3.Distance(local.Position, _raiseTargetPosition);
		if (distance > FixedPartyRaisePolicy.UseDistance)
		{
			_raiseNavigation!.Navigate(_raiseTargetPosition, local.Position, FixedPartyRaisePolicy.UseDistance);
			return;
		}
		_raiseNavigation?.Cancel();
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
		bool targetAlive = targetObject is IPlayerCharacter character && !character.IsDead;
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
			list.Add(new FixedPartyRaiseCandidate(i, member.EntityId, self, pc != null && !pc.IsDead, online, true, self ? _phoenixDownAvailable : true, false, obj != null));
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
		if (local == null || Service.PartyList.Length != FixedPartyRuntimeBridge.TeamSize) return true;
		for (int i = 0; i < Service.PartyList.Length; i++)
		{
			IPartyMember? member = Service.PartyList[i];
			if (member == null || member.EntityId == 0) return true;
			if (member.EntityId == local.EntityId) continue;
			if (Service.GameObjects.SearchByEntityId(member.EntityId) is not IPlayerCharacter pc) return true;
			if (!pc.IsDead && ((pc.StatusFlags & global::Dalamud.Game.ClientState.Objects.Enums.StatusFlags.InCombat) != 0
				|| !new NavigationRange(1.5f).Contains(pc.Position, target))) return true;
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

	private void CancelRaise(RunContext? context)
	{
		_raiseNavigation?.Cancel();
		ReleaseRaiseLeaseOnly();
		if (_raising)
		{
			_raising = false;
			FixedPartyRuntimeBridge.BlocksFloorExploration = false;
			_raiseTargetId = 0uL;
			_castStartedAt = default;
			_castState = null;
		}
	}

	private void ReleaseAll(RunContext? context)
	{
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
		FixedPartyOffsetBridge.TeamRanged = false;
		FixedPartyRuntimeBridge.LeaderWaitOutside = false;
		FixedPartyRuntimeBridge.TeamSize = 0;
		FixedPartyOffsetBridge.TeamActive = false;
		FixedPartyRuntimeBridge.PassageWaitingForLivingPartyMembers = null;
	}

	public void Dispose()
	{
		_raiseNavigation?.Cancel();
		_raiseNavigation = null;
		ReleaseAll(null);
		_raiseTracker.Clear();
		FixedPartyOffsetBridge.Release(FixedPartyOffsetBridge.SelfDeathLease);
		FixedPartyOffsetBridge.Release(FixedPartyOffsetBridge.PartyRaiseLease);
	}
}
