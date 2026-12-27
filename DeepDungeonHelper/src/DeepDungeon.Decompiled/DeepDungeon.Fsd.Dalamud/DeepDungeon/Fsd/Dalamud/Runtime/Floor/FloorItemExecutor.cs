#nullable enable
#nullable disable warnings
// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-24.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Runtime.Helpers;
using DeepDungeon.Fsd.Runtime;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

internal sealed class FloorItemExecutor : IDisposable
{
	private readonly RunContext _ctx;

	private readonly PomanderManager _pomanderManager;

	private readonly ChatWatchers? _chatWatchers;

	private readonly Func<FloorPhase> _getPhase;

	private readonly Action<string, bool> _recordNative;

	private readonly Action<string, object> RecordReplayEvent;

	private bool _disposed;

	private FloorPhase _phase => _getPhase();

	public FloorItemUseSession Session { get; } = new FloorItemUseSession();

	public PendingIntuitionState PendingIntuition { get; } = new PendingIntuitionState();

	public FloorItemExecutor(RunContext context, PomanderManager pomanders, ChatWatchers? watchers, Func<FloorPhase> getPhase, Action<string, bool> recordNative, Action<string, object> record)
	{
		_ctx = context;
		_pomanderManager = pomanders;
		_chatWatchers = watchers;
		_getPhase = getPhase;
		_recordNative = recordNative;
		RecordReplayEvent = record;
	}

	private void RecordNativeIntuitionState(string checkpoint, bool force)
	{
		_recordNative(checkpoint, force);
	}

	public void Dispose()
	{
		_disposed = true;
		Session.Cancel();
	}

	public bool CanAttemptPomanderUse()
	{
		return CanAttemptPomanderUse(this);
	}

	public static bool CanAttemptPomanderUse(FloorItemExecutor? executor)
	{
		if (executor?.Session.Pending == null && !Service.Condition[ConditionFlag.Casting])
		{
			IPlayerCharacter? localPlayer = Service.LocalPlayer;
			if ((localPlayer == null || !localPlayer.IsCasting) && PomanderManager.CanDispatchItemRequest() && !Service.Condition[ConditionFlag.BetweenAreas] && !Service.Condition[ConditionFlag.BetweenAreas51])
			{
				DateTime utcNow = DateTime.UtcNow;
				DateTime? dateTime = executor?.Session.NextUseAtUtc;
				if (utcNow < dateTime)
				{
					return false;
				}
				return true;
			}
		}
		return false;
	}

	public bool IsPomanderAvailableForFloorUse(uint slotIndex)
	{
		if (!IsPomanderBlockedForFloor(slotIndex))
		{
			return _pomanderManager.IsUsable(slotIndex);
		}
		return false;
	}

	internal static bool PassageBlocks(uint slot, bool open) => open && slot is 0 or 1;

	public bool IsPomanderBlockedForFloor(uint slotIndex)
	{
		return PassageBlocks(slotIndex, _ctx?.Duty.PassageOpen == true)
			|| Session.IsBlocked(new FloorItemUseKey(FloorItemUseKind.Pomander, slotIndex), DateTime.UtcNow);
	}

	public bool IsStoneBlockedForFloor(byte stoneId)
	{
		return Session.IsBlocked(new FloorItemUseKey(FloorItemUseKind.Stone, stoneId), DateTime.UtcNow);
	}

	public int GetStoneCountAvailableForFloorUse(byte stoneId)
	{
		if (!IsStoneBlockedForFloor(stoneId))
		{
			return _pomanderManager.GetStoneCount(stoneId);
		}
		return 0;
	}

	internal unsafe bool CanDispatchPomander(uint slot, InstanceContentDeepDungeon* dd, FarmingMode? mode,
		FloorItemUsePurpose purpose, bool bossFloor, FixedPartyOptions party, long nowMs, Func<int> countAggroed)
	{
		if (_disposed || dd == null || !FixedPartyItemPolicy.AllowsAutomaticFloorItems(party)) return false;
		if (purpose != FloorItemUsePurpose.EurekaOrthosStormsEmergency)
		{
			return CanUsePomanderOnFloor(slot, dd, mode);
		}

		// Only a dedicated emergency request may bypass the ordinary EO whitelist.
		if (slot != EurekaOrthosPolicy.StormsPomanderSlotIndex || slot >= dd->Items.Length
			|| !EurekaOrthosPolicy.IsEurekaOrthos(dd->DeepDungeonId)
			|| DeepDungeonFloorClassifier.Classify(dd->DeepDungeonId, dd->Floor) != DeepDungeonFloorKind.Mob)
		{
			return false;
		}
		var item = dd->Items[(int)slot];
		bool cooldown = _pomanderManager.StormsOnCooldown(nowMs);
		bool pending = Session.Pending != null;
		// Skip the object table scan while we cannot use Storms.
		int aggroed = !cooldown && !pending && item.Count > 0 && item.IsUsable && !item.IsActive ? countAggroed() : 0;
		return EurekaOrthosStormsPolicy.ShouldUse(dd->DeepDungeonId, mode, bossFloor, aggroed,
			item.Count, item.IsUsable, item.IsActive, cooldown, pending, dd->DeepDungeonBanId, party);
	}

	internal static unsafe bool CanUsePomanderOnFloor(uint slot, InstanceContentDeepDungeon* dd, FarmingMode? mode = null)
	{
		if (dd == null) return false;
		return !PassageBlocks(slot, DeepDungeonHelper.IsPassageOpen(dd))
			&& EurekaOrthosPolicy.AllowsAutomaticPomanderSlot(dd->DeepDungeonId, slot, mode)
			&& DeepDungeonFloorItemUsePolicy.CanUsePomanders(dd->DeepDungeonBanId)
			&& DeepDungeonFloorItemUsePolicy.AllowsNextFloorEffect(slot, !DeepDungeonHelper.IsBossFloor(dd->DeepDungeonId, (byte)(dd->Floor + 1)));
	}

	internal static EurekaOrthosStonePurpose ToOrthosStonePurpose(FloorItemUsePurpose purpose)
	{
		return purpose switch
		{
			FloorItemUsePurpose.BossDemiclone => EurekaOrthosStonePurpose.BossDemiclone, 
			FloorItemUsePurpose.SilverChestOvercap => EurekaOrthosStonePurpose.SilverChestOvercap, 
			FloorItemUsePurpose.SpeedLevelingDemiclone => EurekaOrthosStonePurpose.SpeedLevelingDemiclone, 
			_ => EurekaOrthosStonePurpose.None
		};
	}

	internal static bool IsFriendlyDemiclonePresent()
	{
		try
		{
			foreach (IGameObject gameObject in Service.GameObjects)
			{
				if (gameObject is IBattleChara battleChara && !battleChara.IsDead && EurekaOrthosPolicy.IsDemicloneFriendlyNameId(battleChara.NameId))
				{
					return true;
				}
			}
		}
		catch
		{
		}
		return false;
	}

	public unsafe bool TryUsePomander(uint slotIndex, InstanceContentDeepDungeon* dd, string reason, FloorItemUsePurpose purpose = FloorItemUsePurpose.Automatic)
	{
		var plan = _ctx?.FarmingPlan;
		if (!CanDispatchPomander(slotIndex, dd, plan?.Mode, purpose, _ctx?.Duty.IsBossFloor ?? false,
				plan?.FixedParty ?? FixedPartyOptions.Disabled, Environment.TickCount64, EnemyChaseHelper.CountAggroedHostiles)
			|| !CanAttemptPomanderUse() || !IsPomanderAvailableForFloorUse(slotIndex))
		{
			return false;
		}
		int count = _pomanderManager.GetCount(slotIndex);
		long sightLogSequenceBeforeDispatch = _chatWatchers?.SightLogSequence ?? 0;
		long mazerootLogSequenceBeforeDispatch = _chatWatchers?.MazerootLogSequence ?? 0;
		if (slotIndex == 13)
		{
			RecordNativeIntuitionState("before-intuition-use:" + reason, force: true);
		}
		long num = 0L;
		_ = DateTime.MinValue;
		if (slotIndex == 13)
		{
			DateTime utcNow = DateTime.UtcNow;
			num = _chatWatchers?.ExpectIntuitionResult(dd->Floor) ?? 0;
			PendingIntuition.MarkUsed(dd->Floor, utcNow, num);
		}
		if (_pomanderManager.Use(slotIndex))
		{
			DateTime utcNow2 = DateTime.UtcNow;
			bool blocksFloorSetup = _phase == FloorPhase.FloorSetup && (slotIndex == 1 || slotIndex == 13);
			PendingFloorItemUse pendingFloorItemUse = Session.Begin(new FloorItemUseKey(FloorItemUseKind.Pomander, slotIndex), purpose, count, utcNow2, reason, blocksFloorSetup, sightLogSequenceBeforeDispatch, mazerootLogSequenceBeforeDispatch, num);
			Service.Log.Info($"[FloorPhase] Dispatched pomander slot {slotIndex} request ({reason}) on floor {dd->Floor}; awaiting confirmation");
			RecordReplayEvent("floor-item-use-dispatched", new
			{
				floor = dd->Floor,
				kind = pendingFloorItemUse.Key.Kind.ToString(),
				itemId = pendingFloorItemUse.Key.ItemId,
				purpose = pendingFloorItemUse.Purpose.ToString(),
				attempt = pendingFloorItemUse.AttemptNumber,
				reason = reason,
				countBeforeDispatch = count,
				intuitionAttemptId = num
			});
			if (slotIndex == 13)
			{
				RecordNativeIntuitionState("after-intuition-use:" + reason + ":dispatched", force: true);
			}
			return true;
		}
		if (slotIndex == 13)
		{
			PendingIntuition.CancelAttempt(num);
			_chatWatchers?.CancelExpectedIntuitionResult(num);
			RecordNativeIntuitionState("after-intuition-use:" + reason + ":failed", force: true);
		}
		Session.DelayRejectedRequest(DateTime.UtcNow);
		return false;
	}

	public unsafe bool TryDispatchFloorStone(byte stoneId, InstanceContentDeepDungeon* dd, string reason, FloorItemUsePurpose purpose)
	{
		if (IsFixedPartyMember())
		{
			return false;
		}
		if (dd == null || !EurekaOrthosPolicy.AllowsAutomaticStone(dd->DeepDungeonId, stoneId, ToOrthosStonePurpose(purpose), _ctx?.FarmingPlan?.Mode))
		{
			return false;
		}
		if (_disposed || !CanAttemptPomanderUse() || !DeepDungeonFloorItemUsePolicy.CanUseStones(dd->DeepDungeonId, dd->DeepDungeonBanId) || GetStoneCountAvailableForFloorUse(stoneId) <= 0)
		{
			return false;
		}
		int stoneCount = _pomanderManager.GetStoneCount(stoneId);
		long sightLogSequenceBeforeDispatch = _chatWatchers?.SightLogSequence ?? 0;
		long mazerootLogSequenceBeforeDispatch = _chatWatchers?.MazerootLogSequence ?? 0;
		if (!_pomanderManager.UseStone(stoneId))
		{
			return false;
		}
		DateTime utcNow = DateTime.UtcNow;
		PendingFloorItemUse pendingFloorItemUse = Session.Begin(new FloorItemUseKey(FloorItemUseKind.Stone, stoneId), purpose, stoneCount, utcNow, reason, _phase == FloorPhase.FloorSetup && purpose == FloorItemUsePurpose.NaturalReveal, sightLogSequenceBeforeDispatch, mazerootLogSequenceBeforeDispatch, 0L);
		Service.Log.Info($"[FloorPhase] Dispatched stone {stoneId} request ({reason}) in dungeon {dd->DeepDungeonId} floor {dd->Floor}; awaiting confirmation");
		RecordReplayEvent("floor-item-use-dispatched", new
		{
			floor = dd->Floor,
			kind = pendingFloorItemUse.Key.Kind.ToString(),
			itemId = pendingFloorItemUse.Key.ItemId,
			purpose = pendingFloorItemUse.Purpose.ToString(),
			attempt = pendingFloorItemUse.AttemptNumber,
			reason = reason,
			countBeforeDispatch = stoneCount
		});
		return true;
	}

	public unsafe FloorItemUseResolution? ResolvePending(InstanceContentDeepDungeon* dd)
	{
		return ResolvePendingCore(dd);
	}

	private bool IsFixedPartyMember()
	{
		FarmingPlan? plan = _ctx?.FarmingPlan;
		return plan != null && plan.FixedParty.Enabled && plan.FixedParty.Role == FixedPartyRole.Member;
	}

	private unsafe FloorItemUseResolution? ResolvePendingCore(InstanceContentDeepDungeon* dd)
	{
		PendingFloorItemUse pending = Session.Pending;
		if (pending == null)
		{
			return null;
		}
		int currentCount = ((pending.Key.Kind == FloorItemUseKind.Pomander) ? _pomanderManager.GetCount(pending.Key.ItemId) : _pomanderManager.GetStoneCount((byte)pending.Key.ItemId));
		int num;
		if (!pending.AuthoritativeConfirmationObserved)
		{
			FloorItemUseKey key = pending.Key;
			if (key.Kind != FloorItemUseKind.Pomander || key.ItemId != 1 || (_chatWatchers?.SightLogSequence ?? 0) <= pending.SightLogSequenceBeforeDispatch)
			{
				if (dd->DeepDungeonId == 4)
				{
					key = pending.Key;
					if (key.Kind == FloorItemUseKind.Stone && key.ItemId == 2)
					{
						num = (((_chatWatchers?.MazerootLogSequence ?? 0) > pending.MazerootLogSequenceBeforeDispatch) ? 1 : 0);
						goto IL_00e7;
					}
				}
				num = 0;
				goto IL_00e7;
			}
		}
		num = 1;
		goto IL_00e7;
		IL_00e7:
		bool authoritativeConfirmation = (byte)num != 0;
		FloorItemUseConfirmationDecisionKind floorItemUseConfirmationDecisionKind = Session.Observe(currentCount, authoritativeConfirmation, DateTime.UtcNow);
		switch (floorItemUseConfirmationDecisionKind)
		{
		case FloorItemUseConfirmationDecisionKind.PendingConfirmation:
			return null;
		case FloorItemUseConfirmationDecisionKind.Confirmed:
			ConfirmPending(pending, Environment.TickCount64);
			return new FloorItemUseResolution(pending, floorItemUseConfirmationDecisionKind, currentCount);
		case FloorItemUseConfirmationDecisionKind.WaitingToRetry:
			RecordUnconfirmedFloorItemUse(dd, pending, currentCount, exhausted: false);
			return null;
		case FloorItemUseConfirmationDecisionKind.RetryReady:
			RecordUnconfirmedFloorItemUse(dd, pending, currentCount, exhausted: false);
			CancelPendingIntuitionAttempt(pending);
			Session.ReleaseForRetry(pending);
			return null;
		case FloorItemUseConfirmationDecisionKind.Exhausted:
			RecordUnconfirmedFloorItemUse(dd, pending, currentCount, exhausted: true);
			CancelPendingIntuitionAttempt(pending);
			Session.Exhaust(pending, DateTime.UtcNow);
			return new FloorItemUseResolution(pending, floorItemUseConfirmationDecisionKind, currentCount);
		default:
			return null;
		}
	}

	internal void ConfirmPending(PendingFloorItemUse pending, long nowMs)
	{
		if (Session.Pending != pending) return;
		Session.Confirm(pending);
		if (pending.Purpose == FloorItemUsePurpose.EurekaOrthosStormsEmergency
			&& pending.Key == new FloorItemUseKey(FloorItemUseKind.Pomander, EurekaOrthosPolicy.StormsPomanderSlotIndex))
		{
			_pomanderManager.ConfirmStorms(nowMs);
		}
	}

	public void CancelPendingIntuitionAttempt(PendingFloorItemUse pending)
	{
		FloorItemUseKey key = pending.Key;
		if (key.Kind == FloorItemUseKind.Pomander && key.ItemId == 13)
		{
			PendingIntuition.CancelAttempt(pending.IntuitionAttemptId);
			_chatWatchers?.CancelExpectedIntuitionResult(pending.IntuitionAttemptId);
		}
	}

	private unsafe void RecordUnconfirmedFloorItemUse(InstanceContentDeepDungeon* dd, PendingFloorItemUse pending, int currentCount, bool exhausted)
	{
		if (pending.TryRecordUnconfirmed())
		{
			Service.Log.Warning($"[FloorPhase] Floor item request was not confirmed: {pending.Key.Kind} {pending.Key.ItemId}, attempt {pending.AttemptNumber}, reason={pending.Reason}, exhausted={exhausted}");
			RecordReplayEvent("floor-item-use-unconfirmed", new
			{
				floor = dd->Floor,
				kind = pending.Key.Kind.ToString(),
				itemId = pending.Key.ItemId,
				purpose = pending.Purpose.ToString(),
				attempt = pending.AttemptNumber,
				countBeforeDispatch = pending.CountBeforeDispatch,
				currentCount = currentCount,
				exhausted = exhausted,
				reason = pending.Reason
			});
		}
	}
}
