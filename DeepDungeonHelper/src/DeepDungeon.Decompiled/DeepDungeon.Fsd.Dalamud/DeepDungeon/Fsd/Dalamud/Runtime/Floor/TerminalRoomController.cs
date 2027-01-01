// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-23.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;
using DeepDungeon.Fsd.Dalamud.Runtime.Helpers;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
using FFXIVClientStructs.FFXIV.Client.Game.Object;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

internal sealed class TerminalRoomController
{
	private readonly RunContext _ctx;
    private readonly NativeDeepDungeonLogMessageSource _messages;
    private SummitRewardObserver _observation;

	private readonly NavigationHelper _navHelper;

	private readonly Action<string> _setStatus;

	private readonly Action<string, object> RecordReplayEvent;

	private readonly Action<byte, string> DestroyFloorRuntime;

	private readonly TerminalNavigation _routes;
    private const string GroundLease = "terminal:ground";
    private bool _ownsGround, _active;
    private DateTime _roomBusySince;
    private DateTime _altarAccessibleAt;
    private DateTime _altarDispatchedAt;

	private readonly HashSet<ulong> _resultOpened = new HashSet<ulong>();

	private (ulong Id, uint EntityId, uint BaseId)? _resultChest;

	private DateTime _resultNextTick;

	private DateTime _resultStarted;

	private DateTime _resultChestStarted;

	private DateTime _resultNextInteract;

	private DateTime _resultInteractedAt;

	private bool _resultEntered;
	private long _roomSequence;
	private ulong _boundAltar;
	private bool _altarEvidence;
	private readonly TerminalRewardReceipt _reward = new();
    private readonly AltarBagEvidence _altarBags = new();
    private DateTime _nextBagSample, _nextBagRecord;
    private bool _verifiedBySlots;

	private ulong _resultAltarInteractedId;

	private long _resultAltarCompletionBefore;

	private ulong _resultExitBefore;

	private bool _resultAltarComplete;

	private ulong _potdRewardId;

	private uint _potdRewardEntityId;

	private TerminalRewardProfile _potdRewardProfile;

	private Vector3 _potdRewardPosition;


	private long _potdRewardCompletionBefore;

	private DateTime _potdRewardBoundAt;

	private DateTime _potdRewardDispatchedAt;

	private DateTime _potdAtRewardRegion;

	private DateTime _terminalTransferStarted;
    private DateTime _ptPortalMissingSince;
    private DateTime _ptLandedAt;

	private DateTime _terminalTransferNextTick;

	private DateTime _terminalTransferNextInteract;

	private bool _terminalTransferLandingObserved;

	private DateTime _eoPassageMissingSince;
	private DateTime _eoTerminalTransferStarted;

	private DateTime _eoTerminalTransferNextTick;

	private DateTime _eoTerminalTransferArrivedAt;

	private bool _eoTerminalTransferArrivedLogged;

	private string Status
	{
		set
		{
			_setStatus(value);
		}
	}

	public TerminalRoomController(RunContext context, NavigationHelper navigation, Action<string> setStatus, Action<string, object> record, Action<byte, string> endFloor, NativeDeepDungeonLogMessageSource messages)
	{
		_ctx = context;
		_navHelper = navigation;
		_setStatus = setStatus;
		RecordReplayEvent = record;
		DestroyFloorRuntime = endFloor;
        _messages = messages;
		_routes = new TerminalNavigation(record, context);
	}

    internal void Suspend()
    {
        if (!_active) return;
        _active = false;
        _routes.Cancel();
        if (!_ownsGround) return;
        _ownsGround = false;
        FixedPartyOffsetBridge.Release(GroundLease);
    }

    private static TerminalTarget Target(TerminalLeg leg, IGameObject obj, uint expected,
        Vector3? fallback = null, uint? itemId = null) =>
        new(leg, obj?.BaseId ?? expected, obj?.Position ?? fallback, obj?.GameObjectId ?? 0,
            obj?.Name.TextValue, obj?.IsTargetable, itemId);

    private bool Arrived(TerminalTarget target, DateTime now, Vector3 player, string description, string wait = null)
    {
        _active = true;
        target = target with { DungeonId = _ctx.Duty.DungeonId, Floor = _ctx.Duty.Floor };
        float offset = CombatPositionNavigation.CurrentYOffset;
        if (wait == null && target.Position.HasValue && CombatPositionNavigation.HasYOffset(offset) && !_ownsGround)
        {
            // A manual offset may survive an otherwise zero-offset boss/result floor.
            // Do not change the user's settings. Require an observed zero on a later tick.
            FixedPartyOffsetBridge.Acquire(GroundLease);
            _ownsGround = true;
        }
        var step = _routes.Tick(target, now, player, offset, wait);
        if (step == TerminalStep.Expired)
        {
            // Once an interaction was dispatched, retain the independent evidence deadline.
            if ((target.Leg == TerminalLeg.Altar && _altarDispatchedAt != default) ||
                (target.Leg == TerminalLeg.Chest && _resultInteractedAt != default))
                return false;
            StopResultReview($"{_ctx.Duty.Floor}层：{description}导航持续失败（{_routes.State}）；已保留现场。", now);
            return false;
        }
        if (wait == null)
            Status = _ctx.StatusLine = _routes.Walking
                ? L10n.Text("正在沿已检查的地面分段接近奖励。", "Approaching the reward in checked steps.")
                : step == TerminalStep.Waiting
                ? $"{_ctx.Duty.Floor}层：等待{description}导航" : $"{_ctx.Duty.Floor}层：前往{description}";
        return step == TerminalStep.Arrived;
    }

	public unsafe void UpdateResultRoom(Action<uint, int> onSummitReached)
	{
		RunContext ctx = _ctx;
		if (ctx.PendingSummit!=null) return;
        // Refresh every frame, independently of the 500 ms object poll.
		_routes.RefreshWalk();
		if (_routes.Manual)
		{
			StopResultReview(L10n.Text("已手动接管，终局奖励未核验，请确认后自行退本。",
				"Manual control detected. Reward unverified. Check it before leaving."), DateTime.UtcNow);
			return;
		}
		IPlayerCharacter localPlayer = Service.LocalPlayer;
		if (localPlayer == null)
		{
			return;
		}
		DateTime utcNow = DateTime.UtcNow;
		if (utcNow < _resultNextTick)
		{
			return;
		}
		_resultNextTick = utcNow.AddMilliseconds(500.0);
		if (!_resultEntered)
		{
			DestroyFloorRuntime(ctx.Duty.Floor, "result-room");
			_resultEntered = true;
			ctx.TerminalRoomObserved = ctx.TerminalRewardsRequired = true;
			_resultStarted = utcNow;
            _roomSequence = ctx.DutyCompletionSequence;
            // One controller per run. Notify even when projection or reward handling never succeeds.
            onSummitReached?.Invoke(ctx.Duty.DungeonId, ctx.Duty.Floor);
			RecordReplayEvent("result-room-entered", new
			{
				floor = ctx.Duty.Floor,
				dungeonId = ctx.Duty.DungeonId,
				player = new
				{
					localPlayer.Position.X,
					localPlayer.Position.Y,
					localPlayer.Position.Z
				},
				objects = Service.GameObjects.Select((IGameObject obj) => new
				{
					GameObjectId = obj.GameObjectId,
					BaseId = obj.BaseId,
					kind = obj.ObjectKind.ToString(),
					IsTargetable = obj.IsTargetable,
					name = obj.Name.TextValue,
					position = new
					{
						obj.Position.X,
						obj.Position.Y,
						obj.Position.Z
					}
				}).ToArray()
			});
			Service.Log.Info("[ResultRoom] Native result floor entered; random-room graph, combat and passage disabled.");
		}
		FarmingPlan? farmingPlan = ctx.FarmingPlan;
		if ((object)farmingPlan != null && farmingPlan.StopsForTerminalReview)
		{
			_navHelper.Cancel();
			ctx.Navigator.CancelAll();
			ctx.TerminalReviewRequested = true;
			string statusLine = (Status = $"已到达{ctx.Duty.Floor}层；停止并保留终局房间，等待地图／奖励物件验收。");
			ctx.StatusLine = statusLine;
			RecordReplayEvent("result-room-diagnostic-stop", new
			{
				floor = ctx.Duty.Floor,
				opened = _resultOpened.Count
			});
			Service.Log.Info($"[ResultRoom] Diagnostic boundary reached: floor={ctx.Duty.Floor}; retained room before reward navigation/interaction.");
		}
		else
		{
            if (Service.Condition[ConditionFlag.InCombat] || localPlayer.IsCasting)
            {
                if (_roomBusySince == default) _roomBusySince = utcNow;
                Status = ctx.StatusLine = $"{ctx.Duty.Floor}层：等待战斗或读条结束";
                Arrived(new(TerminalLeg.Room, 0, null), utcNow, localPlayer.Position, "终局房间", "combat-or-cast");
                if (TerminalTiming.ApproachExpired(_roomBusySince, default, utcNow))
                    StopResultReview($"{ctx.Duty.Floor}层：终局房间持续处于战斗或读条状态；已保留现场。", utcNow);
                return;
            }
            _roomBusySince = default;
			if (Potd200RewardPolicy.IsTerminal(ctx.Duty.DungeonId, ctx.Duty.Floor))
			{
				UpdatePotd200(utcNow);
				return;
			}
			if (ResultAltarPolicy.TryGet(ctx.Duty.DungeonId, ctx.Duty.Floor, out var profile))
			{
				UpdateResultAltar(profile, utcNow);
				return;
			}
            IGameObject chest = null;
            if (_resultChest is { } bound)
            {
                bool expired = TerminalTiming.InteractionExpired(_resultChestStarted, default, _resultInteractedAt, utcNow);
                IGameObject gameObject = Service.GameObjects.FirstOrDefault(obj =>
                    obj.ObjectKind == global::Dalamud.Game.ClientState.Objects.Enums.ObjectKind.Treasure &&
                    obj.GameObjectId == bound.Id && obj.EntityId == bound.EntityId && obj.BaseId == bound.BaseId);
                if (gameObject == null || gameObject.Address == 0)
                {
                    Arrived(new(TerminalLeg.Chest, bound.BaseId, null, bound.Id), utcNow, localPlayer.Position, "奖励箱", "bound-chest-missing");
                    if (expired) StopResultReview("奖励箱在确认原生开启状态前消失；请验收100层物件与奖励。", utcNow);
                    return;
                }
                chest = gameObject;
				Treasure* address = (Treasure*)gameObject.Address;
				if (_resultInteractedAt != default(DateTime) && (int)address->State >= 2)
				{
					_resultOpened.Add(gameObject.GameObjectId);
					RecordReplayEvent("result-chest-opened", new
					{
						GameObjectId = gameObject.GameObjectId,
						BaseId = gameObject.BaseId,
						state = (byte)address->State,
						flags = (byte)address->Flags
					});
					Service.Log.Info($"[ResultRoom] Reward coffer opened id={gameObject.GameObjectId}, baseId={gameObject.BaseId}, state={address->State}; inventory receipt/exit still require live verification");
					_resultChest = null;
                    chest = null;
					_resultInteractedAt = default;
					_resultStarted = utcNow;
				}
				else if (expired)
				{
					StopResultReview("奖励箱导航／开启逾时；已保留100层现场。", utcNow);
					return;
				}
			}
			if (_resultChest == null)
			{
				float num = float.MaxValue;
				foreach (IGameObject gameObject2 in Service.GameObjects)
				{
					if (gameObject2.ObjectKind != global::Dalamud.Game.ClientState.Objects.Enums.ObjectKind.Treasure || gameObject2.Address == 0 || !gameObject2.IsTargetable || _resultOpened.Contains(gameObject2.GameObjectId))
					{
						continue;
					}
					Treasure* address2 = (Treasure*)gameObject2.Address;
					if (address2->State == Treasure.TreasureState.Unopened)
					{
						float num2 = Vector3.DistanceSquared(localPlayer.Position, gameObject2.Position);
						if (num2 < num)
						{
							num = num2;
							chest = gameObject2;
                            _resultChest = (chest.GameObjectId, chest.EntityId, chest.BaseId);
						}
					}
				}
				if (_resultChest == null)
				{
					Status = "100层：等待奖励箱物件";
                    Arrived(new(TerminalLeg.Chest, 0, null), utcNow, localPlayer.Position, "奖励箱", "waiting-chest");
                    if ((utcNow - _resultStarted).TotalSeconds >= TerminalTiming.ChestSpawnSeconds)
					{
						StopResultReview($"100层已确认开启 {_resultOpened.Count} 个奖励箱；请验收奖励与出口，探索已停止并保留现场。", utcNow);
					}
					return;
				}
				_resultChestStarted = utcNow;
			}
            if (chest == null || !Arrived(Target(TerminalLeg.Chest, chest, chest.BaseId), utcNow, localPlayer.Position,
                "奖励箱", !chest.IsTargetable ? "chest-not-targetable" : null) || utcNow < _resultNextInteract) return;
            _resultNextInteract = utcNow.Add(InteractionTiming.GetRetryInterval());
            GameInteraction.InteractWith(chest, 3f, force: false, out string failure, out bool dispatched);
            if (dispatched && _resultInteractedAt == default) _resultInteractedAt = utcNow;
            RecordReplayEvent("result-chest-interaction", new { chest.GameObjectId, chest.BaseId, dispatched, failure });
		}
	}

	private void UpdateResultAltar(ResultAltarProfile profile, DateTime now)
	{
		RunContext ctx = _ctx;
		IPlayerCharacter localPlayer = Service.LocalPlayer;
		if (localPlayer == null || _resultAltarComplete)
		{
			return;
		}
		IGameObject gameObject = Service.GameObjects.FirstOrDefault((IGameObject obj) => obj.ObjectKind == global::Dalamud.Game.ClientState.Objects.Enums.ObjectKind.EventObj && obj.BaseId == profile.BaseId);
		IGameObject gameObject2 = Service.GameObjects.FirstOrDefault((IGameObject obj) => obj.ObjectKind == global::Dalamud.Game.ClientState.Objects.Enums.ObjectKind.EventObj && obj.BaseId == ResultAltarPolicy.ExitBaseId && obj.IsTargetable);
		if (ctx.DutyFailureObserved)
		{
			StopResultReview("100层已收到失败事件，停止祭坛交互。", now);
			return;
		}
		if (ResultAltarPolicy.UnverifiedCompletion(profile.BaseId, _resultAltarInteractedId,
			_roomSequence, ctx.DutyCompletionSequence, ctx.DutyFailureObserved))
		{
			StopResultReview(L10n.Text("观察到外部完成事件，DDH 未核验祭坛奖励。已保留存档，请手动确认。",
				"External completion detected. Altar reward unverified. Save preserved for manual review."), now);
			return;
		}
		if (gameObject != null)
		{
			if (_boundAltar != 0 && _boundAltar != gameObject.GameObjectId)
			{
				StopResultReview("终局物件实例已变更，未核验奖励，请手动确认。", now);
				return;
			}
			_boundAltar = gameObject.GameObjectId;
			// Keep a witnessed transition if the object despawns before the inventory refresh.
			_altarEvidence |= ResultAltarPolicy.CanConfirm(in profile, _resultAltarInteractedId, _boundAltar,
				gameObject.IsTargetable, _resultAltarCompletionBefore, ctx.DutyCompletionSequence,
				_resultExitBefore, gameObject2?.GameObjectId ?? 0, ctx.DutyFailureObserved);
		}
		bool credited = _resultAltarInteractedId != 0 && CheckAltarInventory(profile,now,gameObject is { IsTargetable:false });
        if (ctx.PendingSummit!=null) return;
		if (_altarEvidence && credited)
		{
			_resultAltarComplete = true;
			bool flag = ctx.StayAtSummit;
			FinishResult(flag);
			RecordReplayEvent("result-altar-completed", new
			{
				GameObjectId = _resultAltarInteractedId,
				profile.BaseId, profile.RewardItem, countBefore = _reward.Before, countAfter = _reward.After, delta = _reward.Delta,
                bySlots = _verifiedBySlots, bagBefore = _altarBags.Before, bagAfter = _altarBags.Last,
				before = _resultAltarCompletionBefore,
				after = ctx.DutyCompletionSequence,
				evidence = profile.Evidence.ToString(),
				exitBefore = _resultExitBefore,
				exitNow = gameObject2?.GameObjectId
			});
			Service.Log.Info($"[ResultRoom] Dungeon {ctx.Duty.DungeonId} altar {profile.BaseId} item={profile.RewardItem} delta={_reward.Delta} confirmed by {profile.Evidence}; stayInDuty={flag}.");
		}
        else if (profile.BaseId==ResultAltarPolicy.OrthosAltarBaseId
            ? OrthosSummitApproach.Expired(_resultStarted, _altarAccessibleAt, _altarDispatchedAt, now)
            : TerminalTiming.InteractionExpired(_resultStarted, _altarAccessibleAt, _altarDispatchedAt, now))
        {
            StopResultReview(_altarEvidence && _resultAltarInteractedId!=0
                ? L10n.Text($"100层祭坛已完成，未确认本次奖励增加（{_reward.Before?.ToString()??"?"} → {_reward.After?.ToString()??"?"}）。已保留现场，请核对背包。",
                    $"F100 altar completed. Reward increase unverified ({_reward.Before?.ToString()??"?"} → {_reward.After?.ToString()??"?"}). Staying in the duty. Check your inventory.")
                : "100层祭坛导航／完成确认逾时；已保留现场。", now);
        }
		else if (gameObject==null && _boundAltar==0 && _resultAltarInteractedId==0 &&
            OrthosSummitApproach.TryWaypoint(ctx.Duty.DungeonId,ctx.Duty.Floor,Service.ClientState.TerritoryType,
                profile.BaseId,localPlayer.Position,ctx.DutyCompletionObserved,ctx.DutyFailureObserved,out var waypoint))
        {
            bool occupied=Service.Condition[ConditionFlag.OccupiedInEvent] ||
                Service.Condition[ConditionFlag.OccupiedInQuestEvent] ||
                Service.Condition[ConditionFlag.OccupiedInCutSceneEvent] ||
                Service.Condition[ConditionFlag.WatchingCutscene78] || DutyState.IsClientTransitioning;
            Arrived(waypoint,now,localPlayer.Position,L10n.Text("正统神典石所在区域","Orthos reward area"),
                occupied?"occupied":null);
            if(!ctx.StatusIsError)
                Status=ctx.StatusLine=occupied ? L10n.Text("等待终局过场结束","Waiting for the cutscene") :
                    L10n.Text("100层：沿坡道接近正统神典石，等待物件加载","F100 · Descending toward the Orthos reward");
        }
        else if (gameObject == null || !gameObject.IsTargetable || _resultAltarInteractedId != 0)
		{
			Status = ctx.StatusLine = _resultAltarInteractedId == 0 ? "100层：等待终局物件"
				: L10n.Text("等待奖励数量增加及完成凭据，未确认前不会退本。", "Waiting for the item increase and completion evidence. Staying in the duty.");
			Arrived(Target(TerminalLeg.Altar, gameObject, profile.BaseId), now, localPlayer.Position, "祭坛",
				_resultAltarInteractedId == 0 ? "waiting-altar" : "waiting-completion");
		}
		else
		{
            bool occupied = Service.Condition[ConditionFlag.OccupiedInEvent] || Service.Condition[ConditionFlag.OccupiedInQuestEvent] || Service.Condition[ConditionFlag.OccupiedInCutSceneEvent];
            if (!occupied && _altarAccessibleAt == default) _altarAccessibleAt = now;
            // Warm the baseline on approach, then sample again on the click tick.
            // Do not waste a brief in-range window waiting for the second bag sample.
            bool baseline = !occupied && PrepareReceipt(profile.RewardItem, gameObject.GameObjectId, now);
            string name = gameObject.Name.TextValue;
            if (Arrived(Target(TerminalLeg.Altar, gameObject, profile.BaseId), now, localPlayer.Position,
                string.IsNullOrWhiteSpace(name) ? "终局物件" : name, occupied ? "occupied" : null))
            {
				if (!baseline) { WaitingForInventory(); return; }
				if (now < _resultNextInteract) return;
				_resultNextInteract = now.Add(InteractionTiming.GetRetryInterval());
				long dutyCompletionSequence = ctx.DutyCompletionSequence;
				ulong resultExitBefore = gameObject2?.GameObjectId ?? 0;
                DispatchReward(gameObject,profile.BaseId,profile.RewardItem,out string failure,out bool dispatched);
				if (dispatched)
				{
					_resultAltarInteractedId = gameObject.GameObjectId;
					_altarDispatchedAt = now;
					_resultAltarCompletionBefore = dutyCompletionSequence;
					_resultExitBefore = resultExitBefore;
					_navHelper.Cancel();
				}
				else if (failure is "horizontal-range-rejected" or "native-interaction-range-rejected")
					_routes.RejectInteraction();
				RecordReplayEvent("result-altar-interaction", new
				{
					GameObjectId = gameObject.GameObjectId,
					BaseId = gameObject.BaseId,
					dispatched = dispatched,
					failure = failure,
					profile.RewardItem, countBefore = _reward.Before, bagBefore = _altarBags.Before, bonusBefore = ctx.Duty.SummitBonusItem,
					completionBefore = dutyCompletionSequence
				});
				Service.Log.Info($"[ResultRoom] Dungeon {ctx.Duty.DungeonId} altar interaction: id={gameObject.GameObjectId}, dispatched={dispatched}, reason={failure}; awaiting {profile.Evidence}.");
			}
		}
	}

	private bool PrepareReceipt(uint item, ulong actor, DateTime now)
    {
        var count=DeepDungeonLootTracker.LoadedRewardCount(item);
        if (_reward.Actor!=actor || _reward.Item!=item)
        {
            _nextBagSample=_nextBagRecord=default;
            _verifiedBySlots=false;
        }
        if (actor!=0 && _resultAltarInteractedId==0 && _potdRewardDispatchedAt==default)
            _altarBags.SampleBefore(item,actor,count,DeepDungeonLootTracker.PersonalBagCount(item),now);
        return _reward.Prepare(item,actor,count,now);
    }

    internal void EndObservation()
    {
        _observation?.Dispose();
        _observation=null;
    }

    private void DispatchReward(IGameObject target,uint baseId,uint item,out string failure,out bool dispatched)
    {
        EndObservation();
        if (_reward.Before is int before && _altarBags.Ready && _altarBags.Before==before &&
            _reward.Actor==target.GameObjectId && _reward.Item==item && !_ctx.DutyCompletionObserved)
            _observation=new SummitRewardObserver(_ctx,_messages,baseId,target.GameObjectId,item,before);
        dispatched=false;
        try { GameInteraction.InteractWith(target,3f,force:false,out failure,out dispatched); }
        finally { if (!dispatched) EndObservation(); }
    }

    private bool CheckAltarInventory(ResultAltarProfile profile, DateTime now,bool consumed) =>
        CheckRewardInventory(profile.BaseId,profile.RewardItem,_resultAltarInteractedId,
            _altarDispatchedAt,now,_boundAltar==_resultAltarInteractedId && _altarEvidence,consumed);

    // Keep the original total-count path. A lagging total may only be supplemented
    // by a stable delta in physical bags for this exact reward, after interaction.
    private bool CheckRewardInventory(uint objectBaseId,uint item,ulong actor,DateTime sent,DateTime now,bool witnessed,bool consumed)
    {
        var total=DeepDungeonLootTracker.LoadedRewardCount(item);
        bool failed=_ctx.DutyFailureObserved;
        if (_reward.Increased(item,actor,total,failed)) return true;
        uint dungeon=_ctx.Duty.DungeonId;
        int floor=_ctx.Duty.Floor;
        if (sent==default || now<sent || now<_nextBagSample || _ctx.Duty.IsTransitioning ||
            _ctx.Duty.StateReadFailed || !AltarBagEvidence.ValidTarget(dungeon,floor,objectBaseId,item)) return false;
        _nextBagSample=now.AddMilliseconds(125);
        var watch=_observation;
        var slots=DeepDungeonLootTracker.PersonalBagCount(item,watch?.StackLimit ?? 0,out bool room);
        var bonus=_ctx.Duty.SummitBonusItem;
        var signals=watch?.Signals ?? SummitSignal.None;
        var previous=_altarBags.Last;
        bool stable=_altarBags.Corroborated(item,actor,_reward.Before,total,slots,now,witnessed,failed);
        bool registered = watch!=null && !stable && watch.Receipt.Observe(Environment.TickCount64,
            dungeon,floor,consumed ? actor : 0,CreatedSaveProof.Current(),_ctx.DutyCompletionSequence,
            failed || _ctx.AttemptAborted,witnessed,bonus,signals,total,slots,room);
        if (registered || stable || now>=_nextBagRecord || previous!=slots)
        {
            _nextBagRecord=now.AddSeconds(10);
            RecordReplayEvent("terminal-altar-inventory",new {dungeon,floor,item,actor,objectBaseId,
                aggregateBefore=_reward.Before,aggregateNow=total,bagBefore=_altarBags.Before,bagNow=slots,
                elapsedMs=(long)(now-sent).TotalMilliseconds,completion=witnessed,stable,
                consumed,bonusBefore=watch?.Receipt.BonusBefore,bonus,signals=signals.ToString(),
                room=slots.HasValue ? (bool?)room : null,registered});
        }
        if (registered && _ctx.FarmingPlan is { } plan && plan.DungeonId==dungeon &&
            (plan.Mode==FarmingMode.DeepProgression || plan.Target!=null) &&
            !_ctx.StayAtSummit)
        {
            // Do not skip another still-available Palace reward.
            if (dungeon==1 && Service.GameObjects.Any(o=>o.IsTargetable && o.GameObjectId!=actor &&
                o.ObjectKind==global::Dalamud.Game.ClientState.Objects.Enums.ObjectKind.EventObj &&
                Potd200RewardPolicy.TryGet(o.BaseId,out _)))
            {
                StopResultReview(L10n.Text("仍有其他可领取奖励，已保留现场。",
                    "Another reward is still available. Staying in the duty."),now);
                return false;
            }
            _ctx.PendingSummit=watch.Receipt;
            EndObservation();
            Suspend();
            _navHelper.Cancel();
            _ctx.Navigator.CancelAll();
            Status=_ctx.StatusLine=L10n.Text("本轮奖励已登记，正常退本后将核对背包增量。",
                "Reward registered. Leaving normally to verify the inventory increase.");
            RecordReplayEvent("terminal-reward-registered",new { dungeon,floor,item,actor,
                objectBaseId,before=_reward.Before,bonus,evidence=_ctx.PendingSummit.Evidence.ToString() });
        }
        return _verifiedBySlots=stable && _reward.Increased(item,actor,slots,failed);
    }

    private void WaitingForInventory() =>
		Status = _ctx.StatusLine = L10n.Text("正在核对领奖前的背包数量。", "Checking inventory before claiming the reward.");

	private void FinishResult(bool stayInDuty)
	{
		if (_reward.Delta is not > 0 || _ctx.DutyFailureObserved)
		{
			StopResultReview("未确认本次奖励增加，保留现场。", DateTime.UtcNow);
			return;
		}
		EndObservation();
        _ctx.TerminalRewardVerified = true;
        Suspend();
		_navHelper.Cancel();
		_ctx.Navigator.CancelAll();
		_ctx.TerminalRewardsRequired = false;
		if (!_ctx.DutyCompletionObserved)
		{
			_ctx.MarkDutyCompleted();
		}
		// Only a validated terminal reward reaches this branch. Directed hoards
        // must also leave the last set to receive the sacks.
        stayInDuty &= _ctx.FarmingPlan?.Target==null;
        _ctx.TerminalStayRequested = stayInDuty;
		RunContext ctx = _ctx;
		string statusLine = (Status = (stayInDuty ? $"{_ctx.Duty.Floor} 层奖励已领取，探索结束。" : "终局奖励已确认，正常退本。"));
		ctx.StatusLine = statusLine;
	}

	private void StopResultReview(string message, DateTime now)
	{
        var watch=_observation;
        EndObservation();
        _routes.Final(message, now);
		RecordReplayEvent("terminal-reward-unverified", new { _reward.Actor, _reward.Item,
			_reward.Before, _reward.After, _reward.Delta, _altarEvidence, bagBefore=_altarBags.Before, bagAfter=_altarBags.Last,
            signals=watch?.Signals.ToString(),bonusBefore=watch?.Receipt.BonusBefore,
            bonus=_ctx.Duty.SummitBonusItem,space=watch?.Receipt.HasRoom,message });
        Suspend();
		_navHelper.Cancel();
		RunContext ctx = _ctx;
		string statusLine = (Status = message);
		ctx.StatusLine = statusLine;
		_ctx.StatusIsError = true;
		RecordReplayEvent("result-room-review-required", new
		{
			message = message,
			at = now,
			opened = _resultOpened.ToArray(),
			objects = Service.GameObjects.Select((IGameObject obj) => new
			{
				GameObjectId = obj.GameObjectId,
				BaseId = obj.BaseId,
				kind = obj.ObjectKind.ToString(),
				IsTargetable = obj.IsTargetable,
				name = obj.Name.TextValue,
				position = new
				{
					obj.Position.X,
					obj.Position.Y,
					obj.Position.Z
				}
			}).ToArray()
		});
		Service.Log.Info("[ResultRoom] " + message);
	}

	private void UpdatePotd200(DateTime now)
	{
		IPlayerCharacter localPlayer = Service.LocalPlayer;
		if (localPlayer == null)
		{
			return;
		}
		IGameObject gameObject = null;
		float num = float.MaxValue;
		foreach (IGameObject gameObject2 in Service.GameObjects)
		{
			if (gameObject2.ObjectKind != global::Dalamud.Game.ClientState.Objects.Enums.ObjectKind.EventObj || !Potd200RewardPolicy.TryGet(gameObject2.BaseId, out var _))
			{
				continue;
			}
			if (_potdRewardId != 0L)
			{
				if (gameObject2.GameObjectId == _potdRewardId && gameObject2.EntityId == _potdRewardEntityId && gameObject2.BaseId == _potdRewardProfile.BaseId)
				{
					gameObject = gameObject2;
				}
			}
			else if (gameObject2.IsTargetable && !_resultOpened.Contains(gameObject2.GameObjectId))
			{
				float num2 = Vector3.DistanceSquared(localPlayer.Position, gameObject2.Position);
				if (num2 < num)
				{
					num = num2;
					gameObject = gameObject2;
				}
			}
		}
        if (_potdRewardDispatchedAt != default)
        {
            Arrived(Target(TerminalLeg.PotdReward, gameObject, _potdRewardProfile.BaseId, _potdRewardPosition,
                _potdRewardProfile.ItemId), now, localPlayer.Position, "奖励", "waiting-reward-confirmation");
            bool consumed=gameObject is {IsTargetable:false};
            bool witness=AltarBagEvidence.WitnessedPotd(consumed,_potdRewardCompletionBefore,
                _ctx.DutyCompletionSequence,_ctx.DutyFailureObserved);
            bool increased=CheckRewardInventory(_potdRewardProfile.BaseId,_potdRewardProfile.ItemId,
                _potdRewardId,_potdRewardDispatchedAt,now,witness,consumed);
            if (_ctx.PendingSummit!=null) return;
            int? after=_reward.After;
            if (increased &&
				Potd200RewardPolicy.CanConfirm(_reward.Before, after, gameObject is { IsTargetable: false },
                _potdRewardCompletionBefore, _ctx.DutyCompletionSequence, _ctx.DutyFailureObserved))
            {
                EndObservation();
                _resultOpened.Add(_potdRewardId);
                RecordReplayEvent("result-reward-received", new
                {
                    actorId = _potdRewardId,
                    _potdRewardProfile.BaseId,
                    _potdRewardProfile.ItemId,
                    before = _reward.Before, delta = _reward.Delta,
                    after,
                    completionBefore = _potdRewardCompletionBefore,
                    completionNow = _ctx.DutyCompletionSequence,
                    evidence = _verifiedBySlots ? "inventory-slot-increase" : "inventory-increase",
                    bagBefore=_altarBags.Before, bagAfter=_altarBags.Last, consumed
                });
                _potdRewardId = 0;
                _potdRewardDispatchedAt = default;
            }
            else if ((now - _potdRewardDispatchedAt).TotalSeconds > TerminalTiming.ConfirmationSeconds)
            {
                StopResultReview("200层：尚未确认奖励领取；已保留现场。", now);
            }
            return;
        }
		if (_potdRewardId == 0L && gameObject != null)
		{
			_potdRewardId = gameObject.GameObjectId;
			_potdRewardEntityId = gameObject.EntityId;
			_potdRewardPosition = gameObject.Position;
			Potd200RewardPolicy.TryGet(gameObject.BaseId, out _potdRewardProfile);
			_potdRewardBoundAt = now;
			RecordReplayEvent("result-reward-bound", new
			{
				GameObjectId = gameObject.GameObjectId,
				EntityId = gameObject.EntityId,
				BaseId = gameObject.BaseId,
				ItemId = _potdRewardProfile.ItemId,
				position = new
				{
					gameObject.Position.X,
					gameObject.Position.Y,
					gameObject.Position.Z
				}
			});
		}
		if (_potdRewardId != 0L)
		{
			if ((now - _potdRewardBoundAt).TotalSeconds > TerminalTiming.RewardApproachSeconds)
			{
				StopResultReview("200层：奖励物件接近逾时；已保留现场。", now);
				return;
			}
			if (gameObject != null)
			{
				_potdRewardPosition = gameObject.Position;
			}
            bool occupied = Service.Condition[ConditionFlag.OccupiedInEvent] || Service.Condition[ConditionFlag.OccupiedInQuestEvent] || Service.Condition[ConditionFlag.OccupiedInCutSceneEvent];
            bool baseline = !occupied && gameObject is { IsTargetable: true } && PrepareReceipt(_potdRewardProfile.ItemId, _potdRewardId, now);
            if (!Arrived(Target(TerminalLeg.PotdReward, gameObject, _potdRewardProfile.BaseId, _potdRewardPosition,
                _potdRewardProfile.ItemId), now, localPlayer.Position, "奖励", occupied ? "occupied" : null)) return;
            if (gameObject != null && gameObject.IsTargetable && now >= _resultNextInteract && !occupied)
			{
				if (!baseline) { WaitingForInventory(); return; }
				int? num4 = _reward.Before;
				long dutyCompletionSequence = _ctx.DutyCompletionSequence;
				_resultNextInteract = now.Add(InteractionTiming.GetRetryInterval());
                DispatchReward(gameObject,_potdRewardProfile.BaseId,_potdRewardProfile.ItemId,out string failure,out bool dispatched);
				if (dispatched)
				{

					_potdRewardCompletionBefore = dutyCompletionSequence;
					_potdRewardDispatchedAt = now;
					_navHelper.Cancel();
					Status = (_ctx.StatusLine = "200层：等待领奖确认");
				}
				else if (failure is "horizontal-range-rejected" or "native-interaction-range-rejected")
					_routes.RejectInteraction();
				RecordReplayEvent("result-reward-interaction", new
				{
					GameObjectId = gameObject.GameObjectId,
					BaseId = gameObject.BaseId,
					ItemId = _potdRewardProfile.ItemId,
					before = num4, bagBefore = _altarBags.Before, bonusBefore = _ctx.Duty.SummitBonusItem,
					completionBefore = dutyCompletionSequence,
					sent = dispatched,
					failure = failure
				});
			}
			return;
		}
		if (_resultOpened.Count > 0)
		{
			FinishResult(_ctx.StayAtSummit);
			return;
		}
        if (_potdAtRewardRegion == default && (now - _resultStarted).TotalSeconds > TerminalTiming.StairsSeconds)
        {
            StopResultReview("200层：终局阶梯接近逾时；已保留现场。", now);
            return;
        }
        bool arrived = Arrived(new(TerminalLeg.PotdStairs, 0, Potd200RewardPolicy.Approach), now, localPlayer.Position,
            "终局阶梯奖励区", _potdAtRewardRegion != default ? "waiting-reward" : null);
        if (arrived && _potdAtRewardRegion == default) _potdAtRewardRegion = now;
        if (_potdAtRewardRegion != default)
        {
            Status = _ctx.StatusLine = "200层：已到奖励区，等待物件载入";
            if ((now - _potdAtRewardRegion).TotalSeconds > TerminalTiming.RewardSpawnSeconds)
                StopResultReview("200层：已到奖励区，仍未观察到可领取奖励；已保留现场。", now);
        }
	}

	public unsafe bool TryUpdatePt99ResultTransfer(InstanceContentDeepDungeon* dd)
	{
		if (!Pt99TransitionPolicy.CanApproach(dd->DeepDungeonId, dd->Floor, Service.Condition[ConditionFlag.InCombat], _ctx.Duty.PassageOpen))
		{
			return false;
		}
		DateTime utcNow = DateTime.UtcNow;
		if (utcNow < _terminalTransferNextTick)
		{
			return _terminalTransferStarted != default || _ptPortalMissingSince != default;
		}
		_terminalTransferNextTick = utcNow.AddMilliseconds(500.0);
		IGameObject gameObject = null;
		IGameObject gameObject2 = null;
		foreach (IGameObject gameObject3 in Service.GameObjects)
		{
			if (gameObject3.ObjectKind == global::Dalamud.Game.ClientState.Objects.Enums.ObjectKind.EventObj && gameObject3.BaseId == Pt99TransitionPolicy.ResultPortalBaseId && gameObject3.IsTargetable)
			{
				gameObject = gameObject3;
			}
			else if (gameObject3.ObjectKind == global::Dalamud.Game.ClientState.Objects.Enums.ObjectKind.EventObj && gameObject3.BaseId == Pt99TransitionPolicy.PassageBaseId)
			{
				gameObject2 = gameObject3;
			}
		}
		IPlayerCharacter localPlayer = Service.LocalPlayer;
		if (localPlayer == null)
		{
			return false;
		}
		if (_terminalTransferStarted == default(DateTime))
		{
            if (gameObject == null)
            {
                if (_ptPortalMissingSince == default) _ptPortalMissingSince = utcNow;
                Status = _ctx.StatusLine = "99层：等待终局房间传送物件";
                Arrived(Target(TerminalLeg.PtPortal, null, Pt99TransitionPolicy.ResultPortalBaseId),
                    utcNow, localPlayer.Position, "传送物件", "waiting-portal");
                if (TerminalTiming.ApproachExpired(_ptPortalMissingSince, default, utcNow))
                    StopResultReview("99层未找到终局传送物件；已保留副本。", utcNow);
                return true;
            }
			DestroyFloorRuntime(dd->Floor, "pt99-result-transfer");
			_terminalTransferStarted = utcNow;
			Service.Log.Info($"[PT99.Transfer] Post-boss portal observed: id={gameObject.GameObjectId}, baseId={gameObject.BaseId}, position={gameObject.Position}; awaiting native floor100 after interaction.");
			RecordReplayEvent("pt99-result-portal-observed", new
			{
				floor = dd->Floor,
				GameObjectId = gameObject.GameObjectId,
				BaseId = gameObject.BaseId,
				position = new
				{
					gameObject.Position.X,
					gameObject.Position.Y,
					gameObject.Position.Z
				}
			});
		}
		if (TerminalTiming.ApproachExpired(_terminalTransferStarted, _ptLandedAt, utcNow))
		{
			StopResultReview("99层通关后前往终局房间逾时；已保留副本，请检查传送物件。", utcNow);
			return true;
		}
		if (localPlayer.IsCasting || Service.Condition[ConditionFlag.OccupiedInCutSceneEvent] || Service.Condition[ConditionFlag.OccupiedInEvent] || Service.Condition[ConditionFlag.Jumping] || Service.Condition[ConditionFlag.Jumping61])
		{
            Arrived(_terminalTransferLandingObserved ? Target(TerminalLeg.PtPassage, gameObject2, Pt99TransitionPolicy.PassageBaseId)
                : Target(TerminalLeg.PtPortal, gameObject, Pt99TransitionPolicy.ResultPortalBaseId),
                utcNow, localPlayer.Position, "传送物件", "jump-or-event");
			return true;
		}
		if (gameObject2 != null && (_terminalTransferLandingObserved || Pt99TransitionPolicy.OnPassageSide((gameObject == null) ? float.PositiveInfinity : Vector3.Distance(localPlayer.Position, gameObject.Position), Vector3.Distance(localPlayer.Position, gameObject2.Position))))
		{
			if (!_terminalTransferLandingObserved)
			{
				_terminalTransferLandingObserved = true;
                _ptLandedAt = utcNow;
                _routes.Cancel();
				Service.Log.Info($"[PT99.Transfer] Jump landing observed at {localPlayer.Position}; approaching passage {gameObject2.GameObjectId} at {gameObject2.Position}.");
				RecordReplayEvent("pt99-result-jump-landing", new
				{
					GameObjectId = gameObject2.GameObjectId,
					BaseId = gameObject2.BaseId,
					player = new
					{
						localPlayer.Position.X,
						localPlayer.Position.Y,
						localPlayer.Position.Z
					},
					passage = new
					{
						gameObject2.Position.X,
						gameObject2.Position.Y,
						gameObject2.Position.Z
					}
				});
			}
            if (Arrived(Target(TerminalLeg.PtPassage, gameObject2, Pt99TransitionPolicy.PassageBaseId),
                utcNow, localPlayer.Position, "跨越峡谷后的传送装置"))
                Status = _ctx.StatusLine = "99层已通关：已到达传送装置，等待100层";
            return true;
        }
        if (_terminalTransferLandingObserved)
        {
            Arrived(Target(TerminalLeg.PtPassage, null, Pt99TransitionPolicy.PassageBaseId),
                utcNow, localPlayer.Position, "传送装置", "waiting-passage");
            return true;
        }
        if (Arrived(Target(TerminalLeg.PtPortal, gameObject, Pt99TransitionPolicy.ResultPortalBaseId),
            utcNow, localPlayer.Position, "终局房间传送物件") && gameObject != null)
        {
			if (!(utcNow < _terminalTransferNextInteract))
			{
				_terminalTransferNextInteract = utcNow.Add(InteractionTiming.GetRetryInterval());
				GameInteraction.InteractWith(gameObject, 3f, force: false, out string failure, out bool dispatched);
				if (dispatched)
				{
					_navHelper.Cancel();
				}
				Service.Log.Info($"[PT99.Transfer] Portal interaction: id={gameObject.GameObjectId}, dispatched={dispatched}, reason={failure}; waiting for native result floor.");
				RecordReplayEvent("pt99-result-portal-interaction", new { gameObject.GameObjectId, gameObject.BaseId, dispatched, failure });
				return true;
			}
		}
        return true;
	}

	public unsafe bool TryUpdateEo99ResultTransfer(InstanceContentDeepDungeon* dd)
	{
		if (!Eo99TransitionPolicy.CanApproach(dd->DeepDungeonId, dd->Floor, Service.Condition[ConditionFlag.InCombat], _ctx.Duty.PassageOpen))
		{
			_eoPassageMissingSince = default;
			return false;
		}
		DateTime utcNow = DateTime.UtcNow;
		if (utcNow < _eoTerminalTransferNextTick)
		{
			return _eoTerminalTransferStarted != default || _eoPassageMissingSince != default;
		}
		_eoTerminalTransferNextTick = utcNow.AddMilliseconds(500.0);
		IGameObject gameObject = null;
		foreach (IGameObject gameObject2 in Service.GameObjects)
		{
			if (gameObject2.ObjectKind == global::Dalamud.Game.ClientState.Objects.Enums.ObjectKind.EventObj && gameObject2.BaseId == Eo99TransitionPolicy.PassageBaseId)
			{
				gameObject = gameObject2;
				break;
			}
		}
		if (gameObject == null)
		{
			if (_eoPassageMissingSince == default)
			{
				_eoPassageMissingSince = utcNow;
				_navHelper.Cancel();
				RecordReplayEvent("eo99-result-passage-missing", new
				{
					expected = Eo99TransitionPolicy.PassageBaseId,
					objects = Service.GameObjects.Where(o => o.ObjectKind == global::Dalamud.Game.ClientState.Objects.Enums.ObjectKind.EventObj)
						.Select(o => new { o.BaseId, o.IsTargetable }).ToArray()
				});
			}
			Status = _ctx.StatusLine = "99层传送已开启，等待终局传送装置。";
            if (Service.LocalPlayer is { } player)
                Arrived(Target(TerminalLeg.EoPassage, null, Eo99TransitionPolicy.PassageBaseId),
                    utcNow, player.Position, "终局传送装置", "waiting-passage");
			if (Eo99TransitionPolicy.WaitExpired(_eoTerminalTransferStarted, _eoPassageMissingSince, utcNow))
				StopResultReview("99层未找到终局传送装置，已保留副本，请手动检查。", utcNow);
			return true;
		}
		_eoPassageMissingSince = default;
		IPlayerCharacter localPlayer = Service.LocalPlayer;
		if (localPlayer == null)
		{
			return true;
		}
		RunContext ctx = _ctx;
		if (_eoTerminalTransferStarted == default(DateTime))
		{
			DestroyFloorRuntime(dd->Floor, "eo99-result-transfer");
			_navHelper.Cancel();
			_eoTerminalTransferStarted = utcNow;
			_eoTerminalTransferArrivedAt = default(DateTime);
			_eoTerminalTransferArrivedLogged = false;
			Status = (ctx.StatusLine = "99层已通关：前往传送装置，等待100层");
			Service.Log.Info($"[EO] 99->100 passage observed: id={gameObject.GameObjectId}, baseId={gameObject.BaseId}, position={gameObject.Position}; awaiting native floor 100.");
			RecordReplayEvent("eo99-result-passage-observed", new
			{
				floor = dd->Floor,
				GameObjectId = gameObject.GameObjectId,
				BaseId = gameObject.BaseId,
				position = new
				{
					gameObject.Position.X,
					gameObject.Position.Y,
					gameObject.Position.Z
				}
			});
		}
		if (Eo99TransitionPolicy.WaitExpired(_eoTerminalTransferStarted, default, utcNow))
		{
			StopResultReview("99层通关后前往终局房间逾时；已保留副本，请检查传送装置。", utcNow);
			return true;
		}
		if (localPlayer.IsCasting || Service.Condition[ConditionFlag.OccupiedInCutSceneEvent] || Service.Condition[ConditionFlag.OccupiedInEvent] || Service.Condition[ConditionFlag.Jumping] || Service.Condition[ConditionFlag.Jumping61])
		{
            Arrived(Target(TerminalLeg.EoPassage, gameObject, Eo99TransitionPolicy.PassageBaseId),
                utcNow, localPlayer.Position, "终局传送装置", "jump-or-event");
            return true;
        }
        if (Arrived(Target(TerminalLeg.EoPassage, gameObject, Eo99TransitionPolicy.PassageBaseId),
            utcNow, localPlayer.Position, "传送装置"))
        {
            Status = ctx.StatusLine = "99层已通关：已到达传送装置，等待100层";
			if (_eoTerminalTransferArrivedAt == default(DateTime))
			{
				_eoTerminalTransferArrivedAt = utcNow;
			}
			if (!_eoTerminalTransferArrivedLogged)
			{
				_eoTerminalTransferArrivedLogged = true;
				Service.Log.Info($"[EO] 99->100 passage reached: id={gameObject.GameObjectId}, player={localPlayer.Position}; awaiting native floor 100.");
				RecordReplayEvent("eo99-result-passage-reached", new
				{
					GameObjectId = gameObject.GameObjectId,
					BaseId = gameObject.BaseId,
					player = new
					{
						localPlayer.Position.X,
						localPlayer.Position.Y,
						localPlayer.Position.Z
					}
				});
			}
		}
		return true;
	}
}
