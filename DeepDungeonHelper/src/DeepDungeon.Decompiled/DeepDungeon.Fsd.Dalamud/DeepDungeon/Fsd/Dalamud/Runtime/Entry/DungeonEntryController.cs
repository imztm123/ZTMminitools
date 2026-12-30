// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-22.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;
using DeepDungeon.Fsd.Dalamud.moveHelper;
using DeepDungeon.Fsd.Runtime;
using FFXIVClientStructs.FFXIV.Client.Enums;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Entry;

internal sealed class DungeonEntryController : IDisposable
{
	private readonly DungeonData _dungeon;

	private readonly int _requestedFloor;

	private readonly int _preferredSlot;

	private readonly PreparedSaveBinding? _prepared;

	private readonly bool _verifyOnly;

	private EntranceWindowCleanup _cleanup = new EntranceWindowCleanup();

	private EntryDispatchGate _dispatch = new EntryDispatchGate();

	private RunContext? _context;

	private PtEntryText? _text;

	private NavigationHelper? _navigation;

	private readonly OutsideApproachController _approach = new OutsideApproachController();

	private SaveSlotSnapshot? _bound;

	private bool _verifiedSource;
	private bool _saveSelectionSent;

    private readonly SaveReadWait _saveWait=new(),_panelWait=new();
    private (ulong Actor,uint Job) _operator;
    private bool _entryAcknowledged;
    private bool _expectList;
    internal CreatedSaveProof Proof { get; set; }
    internal bool HasSelectionReceipt => _saveSelectionSent;
    internal bool SaveBlocked { get; private set; }

	private long _nextReadAt;

	private long _lastNativeRequestAt = long.MinValue;
    private long _nextNpcTrace;

	private long _panelsAbsentSince;

	private string _lastStatus = "";

	public bool IsPrepared => _context != null;

	public EntryResult Result { get; private set; } = new EntryResult(EntryOutcome.Pending, -1, 0, "");

	public int SourceFloor
	{
		get
		{
			SaveSlotSnapshot? bound = _bound;
			if (bound.HasValue)
			{
				SaveSlotSnapshot valueOrDefault = bound.GetValueOrDefault();
				if (!valueOrDefault.Empty)
				{
					return valueOrDefault.StartFloor;
				}
			}
			return _requestedFloor;
		}
	}

	public int SourceSlot => _bound?.Index ?? (-1);

	public DungeonEntryController(DungeonData dungeon, int floor, int preferredSlot = 0, PreparedSaveBinding? prepared = null, bool verifyOnly = false)
	{
		_dungeon = dungeon;
		_requestedFloor = floor;
		_preferredSlot = preferredSlot;
		_prepared = prepared;
		_verifyOnly = verifyOnly;
	}

	public void Prepare(RunContext context)
	{
		_context = context;
        if (SaveEventCompat.Strict)
        {
            SaveEventCompat.ResetRead();
            _operator=CreatedSaveProof.Current();
        }
		if (!_verifyOnly)
		{
			context.EntryReadyForDuty = false;
		}
		_navigation = new NavigationHelper(context.Navigator);
		try
		{
			_text = PtEntryText.ForDungeon(_dungeon.DutyDungeonId);
			if (_prepared == null)
			{
				_text.FloorLabel(_requestedFloor);
			}
			_cleanup = new EntranceWindowCleanup();
			_dispatch = new EntryDispatchGate();
			_panelsAbsentSince = 0L;
			SetStatus("等待可识别的入口 UI。");
		}
		catch (Exception ex)
		{
			Fail("无法初始化入场控制器：" + ex.Message);
		}
	}

	public unsafe EntryResult Update()
	{
		RunContext context = _context;
		if (context == null || _text == null || Result.Outcome != EntryOutcome.Pending)
		{
			_approach.Reset();
			return Result;
		}
		if (DutyState.IsClientTransitioning || context.Duty.IsTransitioning)
		{
			_approach.Reset();
			_navigation?.Cancel();
			SetStatus("等待过图与角色载入。");
			return Result;
		}
		_approach.RefreshDirectMovement();
		long tickCount = Environment.TickCount64;
		if (tickCount < _nextReadAt)
		{
			return Result;
		}
		_nextReadAt = tickCount + 100;
		if (!context.Duty.IsInDuty && !_cleanup.Ready(context))
		{
            if (SaveEventCompat.Strict && DeepDungeonUi.IsAddonVisible("DeepDungeonSaveData") &&
                _saveWait.Expired(tickCount))
            {
                SaveBlocked=true;
                TwTrace.Emit("tw-save-read",new {reason="previous-list-timeout"});
                return Fail("上次存檔視窗仍在等待回應，已停止。請匯出日誌。");
            }
			return Result;
		}
		EntryUiObservation entryUiObservation = EntryUiReader.Read(_text, SourceFloor);
        bool retryEligible = EntranceNpcRetry.Eligible(entryUiObservation.Kind, entryUiObservation.QueuePending,
            _verifyOnly, _bound.HasValue, _expectList || _saveSelectionSent, _dispatch.Pending.HasValue);
        if (!retryEligible && context.Entrance.NpcRetry.Attempts > 0)
        {
            context.RecordDiagnostic?.Invoke("entrance-interaction", new {
                area = _dungeon.DutyDungeonId, floor = SourceFloor, stage = "ui-observed",
                ui = entryUiObservation.Kind.ToString(), queued = entryUiObservation.QueuePending,
                attempts = context.Entrance.NpcRetry.Attempts
            });
            context.Entrance.NpcRetry.ClearAttempts();
        }
        if (SaveEventCompat.Strict)
        {
            var actor=CreatedSaveProof.Current();
            if (actor.Actor==0 || actor.Job==0)
            {
                if (_saveWait.Expired(tickCount)) {SaveBlocked=true; return Fail("角色資料未就緒，保留存檔。");}
                return Result;
            }
            if (_operator.Actor==0 || _operator.Job==0) _operator=actor;
            if (actor!=_operator) return Fail("角色或職業已變更，停止操作存檔。",true);
            if (_saveSelectionSent && entryUiObservation.QueuePending && entryUiObservation.QueueMatches)
                _entryAcknowledged=true;
            bool atList=entryUiObservation.Addon=="DeepDungeonSaveData";
            bool queueConfirmed=entryUiObservation.QueuePending && entryUiObservation.QueueMatches;
            bool pendingResponse=_saveSelectionSent && !_entryAcknowledged &&
                entryUiObservation.Kind is EntryUiKind.Unknown or EntryUiKind.Incomplete or EntryUiKind.None;
            if (!context.Duty.IsInDuty && !queueConfirmed && (atList || _expectList || pendingResponse))
            {
                if (_saveWait.Expired(tickCount))
                {
                    TwTrace.Emit("tw-save-read",new {reason="entry-timeout",step=entryUiObservation.Kind.ToString(),_saveSelectionSent});
                    SaveBlocked=true;
                    return Fail("等待存檔列表或選槽結果逾時。請匯出日誌，原存檔已保留。");
                }
            }
            else _saveWait.Clear();
            if (SaveReadWait.HoldList(context.Duty.IsInDuty,atList,_saveSelectionSent,
                    entryUiObservation.QueuePending,entryUiObservation.QueueMatches))
            {
                SetStatus("已送出選槽，等待入場回應。");
                return Result;
            }
        }
		EntryDispatchReceipt? pending = _dispatch.Pending;
		if (pending.HasValue && pending.GetValueOrDefault().Action == "Commence")
		{
			if (context.Duty.IsInDuty)
			{
				goto IL_0148;
			}
			if (!entryUiObservation.QueuePending)
			{
				EntryUiKind kind = entryUiObservation.Kind;
				if (kind == EntryUiKind.EntranceMenu || kind == EntryUiKind.ReadSaves || (entryUiObservation.Kind == EntryUiKind.None && entryUiObservation.QueueState == ContentsFinderQueueState.None && _dispatch.ResultStillUnconfirmed(tickCount)))
				{
					goto IL_0148;
				}
			}
		}
		goto IL_0153;
		IL_0153:
		pending = _dispatch.Pending;
		bool flag = pending.HasValue && pending.GetValueOrDefault().Action == "Commence";
		if (flag && entryUiObservation.Kind == EntryUiKind.None && !entryUiObservation.QueuePending)
		{
			SetStatus("已送出入场确认，等待可识别的任务状态或过图。");
			return Result;
		}
		if (entryUiObservation.ConfirmDisabled)
		{
			_dispatch.ObserveDisabledControl(entryUiObservation.Revision);
		}
		else
		{
			EntryUiKind kind = entryUiObservation.Kind;
			if (kind != EntryUiKind.Incomplete && kind != EntryUiKind.Unknown)
			{
				_dispatch.Observe(entryUiObservation.Revision, tickCount, flag);
			}
		}
		if (entryUiObservation.Kind != EntryUiKind.None)
		{
			_navigation?.Cancel();
		}
		if (!context.Duty.IsInDuty && entryUiObservation.QueuePending && entryUiObservation.QueueMatches)
		{
			DeepDungeonUi.CloseSaveAndMenuIfNoModal();
		}
		if (_verifyOnly)
		{
			if (context.Duty.IsInDuty)
			{
				return Fail("存档验证期间不应入场。");
			}
			if (_verifiedSource)
			{
				EntryUiKind kind = entryUiObservation.Kind;
				if (kind == EntryUiKind.EntranceMenu || kind == EntryUiKind.ReadSaves)
				{
					DeepDungeonUi.TryCloseAddon(entryUiObservation.Addon);
					return Result;
				}
				if (entryUiObservation.Kind == EntryUiKind.None)
				{
					Result = new EntryResult(EntryOutcome.SourceVerified, SourceSlot, SourceFloor, "已验证来源存档。");
					return Result;
				}
			}
		}
		// Reading a row alone is not authorization to accept a queue pop.
		bool selected = _bound.HasValue && ((!SaveEventCompat.Strict && context.FarmingPlan?.IsSavedClimb != true) || _saveSelectionSent);
		EntryDecision entryDecision = EntryUiPolicy.Decide(new EntryFacts(Transitioning: false, context.Duty.IsInDuty, context.Duty.DungeonId, context.Duty.Floor, entryUiObservation.Kind, selected, entryUiObservation.QueuePending, entryUiObservation.QueueMatches, Service.PartyList.Length <= 1), _dungeon.DutyDungeonId, SourceFloor, _prepared == null);
		if (entryDecision.Action == EntryAction.Conflict)
		{
			return Fail(entryDecision.Reason);
		}
		if (entryDecision.Action == EntryAction.Complete)
		{
			if (!DeepDungeonUi.WaitAndCloseSaveAndMenuAfterEntry(ref _panelsAbsentSince))
			{
                if (SaveEventCompat.Strict && _panelWait.Expired(tickCount))
                {
                    SaveBlocked=true;
                    TwTrace.Emit("tw-save-read",new {reason="lingering-window-after-entry"});
                    return Fail("已進本但入口視窗未關閉，請手動接管並匯出日誌。");
                }
				SetStatus("已入场，正在关闭残留入口视窗。");
				return Result;
			}
			if (SaveEventCompat.Strict && Proof!=null &&
                !Proof.ConfirmDuty(context.Duty.DungeonId,context.Duty.Floor,CreatedSaveProof.Current(),_entryAcknowledged))
                return Fail("無法確認本次存檔來源，請手動接管。",true);
            TwTrace.Emit("tw-duty-transition",new {step="entered",dungeon=context.Duty.DungeonId,floor=context.Duty.Floor,
                selected=_saveSelectionSent, observed=_entryAcknowledged, created=Proof!=null});
            Result = new EntryResult(EntryOutcome.Entered, SourceSlot, SourceFloor, entryDecision.Reason);
			context.EntryReadyForDuty = true;
			SetStatus(entryDecision.Reason);
			return Result;
		}
		if (entryDecision.Action == EntryAction.Wait)
		{
			SetStatus(SaveEventCompat.Strict && (entryUiObservation.Kind==EntryUiKind.Unknown ||
                entryUiObservation.Kind==EntryUiKind.Incomplete && entryUiObservation.Addon!="DeepDungeonSaveData")
                ? "等待可識別的入口視窗，未操作。" : entryDecision.Reason + ((entryUiObservation.Detail.Length > 0) ? $" [{entryUiObservation.Addon}: {entryUiObservation.Detail}]" : ""));
			return Result;
		}
		if (flag && entryDecision.Action != EntryAction.Commence)
		{
			SetStatus("已送出入场确认，等待原任务的结果。");
			return Result;
		}
		EntryAction action = entryDecision.Action;
		if ((action == EntryAction.OpenSaves || action == EntryAction.SelectSave) && _lastNativeRequestAt != long.MinValue && tickCount - _lastNativeRequestAt < 1200)
		{
			return Result;
		}
		if (entryDecision.Action == EntryAction.SelectSave)
		{
			if (entryUiObservation.Slots == null || !_dispatch.IsStable(tickCount))
			{
				return Result;
			}
			if (_prepared != null)
			{
				if (!BindPrepared(entryUiObservation.Slots, out string error))
				{
					return Fail(error, sourceConflict: true);
				}
				if (_verifyOnly)
				{
                    if(SaveEventCompat.Strict && Proof!=null &&
                        !Proof.Continue(SourceFloor,entryUiObservation.Slots,_operator,false))
                        return Fail("暫停前存檔來源不一致。已保留存檔。",true);
					_verifiedSource = true;
					return Result;
				}
			}
			else if (!_bound.HasValue)
			{
				context.RecordDiagnostic?.Invoke("entry-create-slots", new
				{
					preferred = _preferredSlot,
					slots = entryUiObservation.Slots.Select(s => new { s.Index, s.Empty, s.Enterable, s.StartFloor }).ToArray()
				});
				SaveSlotSnapshot[] array = entryUiObservation.Slots.Where((SaveSlotSnapshot slot) => slot.Empty && slot.Enterable).ToArray();
				if (array.Length == 0)
				{
					TwTrace.Emit("tw-save-cleanup", new { step="no-free-slot", dungeon=_dungeon.DutyDungeonId,
                        requested=_requestedFloor, slots=entryUiObservation.Slots.Select(s=>new {s.Index,s.Empty,s.Enterable,s.StartFloor}).ToArray() });
                    return Fail(NoFreeSlotReason(context.FarmingPlan, _requestedFloor, entryUiObservation.Slots));
				}
				_bound = array.FirstOrDefault((SaveSlotSnapshot slot) => slot.Index == _preferredSlot, array[0]);
			}
			if (!entryUiObservation.Slots.Any((SaveSlotSnapshot slot) =>
			{
				if (SameSource(_bound.Value, in slot) && slot.Enterable)
				{
					PreparedSaveBinding? prepared = _prepared;
					if (SaveEventCompat.Strict || prepared != null && prepared.RequireCheckpointMatch)
					{
						return slot == _bound.Value;
					}
					return true;
				}
				return false;
			}))
			{
				return Fail("绑定的来源存档已变更，无法确认入场来源。", sourceConflict: true);
			}
		}
        if (!_verifyOnly && !context.Duty.IsInDuty && !context.Entrance.ConfirmGroup(context))
        {
            SetStatus(L10n.Text("等待固定队重新集合","Waiting for party to regroup"));
            return Result;
        }
		if (entryDecision.Action == EntryAction.InteractNpc)
		{
			if (_lastNativeRequestAt != long.MinValue && tickCount - _lastNativeRequestAt < InteractionTiming.GetRetryMilliseconds())
			{
				return Result;
			}
			ApproachNpc(tickCount, retryEligible);
			return Result;
		}
		_approach.Reset();
		bool flag2;
		switch (entryDecision.Action)
		{
		case EntryAction.SelectSave:
		case EntryAction.SelectFixedParty:
		case EntryAction.Confirm:
		case EntryAction.AdvanceExplanation:
		case EntryAction.SelectFloor:
			flag2 = !entryUiObservation.ConfirmDisabled && !entryUiObservation.QueuePending && entryUiObservation.QueueState == ContentsFinderQueueState.None;
			break;
		case EntryAction.Commence:
			flag2 = !entryUiObservation.ConfirmDisabled && entryUiObservation.QueueState == ContentsFinderQueueState.Ready;
			break;
		default:
			flag2 = false;
			break;
		}
		bool sameActionStillOffered = flag2;
		if (!_dispatch.CanDispatch(tickCount, sameActionStillOffered))
		{
			pending = _dispatch.Pending;
			if (pending.HasValue)
			{
				EntryDispatchReceipt valueOrDefault = pending.GetValueOrDefault();
				SetStatus(_dispatch.ResultStillUnconfirmed(tickCount) ? $"已送出 {valueOrDefault.Action}，尚未观测到{valueOrDefault.Expected}，目前画面未提供可重送的证据。" : $"已送出 {valueOrDefault.Action}，等待{valueOrDefault.Expected}。");
			}
			return Result;
		}
		EntryUiObservation entryUiObservation2 = EntryUiReader.Read(_text, SourceFloor);
		if (entryUiObservation2.Kind != entryUiObservation.Kind || entryUiObservation2.Revision != entryUiObservation.Revision || entryUiObservation2.ConfirmDisabled || entryUiObservation2.QueueState != entryUiObservation.QueueState || entryUiObservation2.QueuePending != entryUiObservation.QueuePending || entryUiObservation2.QueueMatches != entryUiObservation.QueueMatches)
		{
			return Result;
		}
		switch (entryDecision.Action)
		{
		case EntryAction.OpenSaves:
			flag2 = EntryUiReader.ActivateChoice((AtkUnitBase*)entryUiObservation2.Address, _text["START_MENU_ENTER"]);
			break;
		case EntryAction.SelectSave:
		{
			SaveSlotSnapshot? bound = _bound;
			if (SaveEventCompat.Strict && Proof!=null && (entryUiObservation2.Slots==null ||
                !Proof.Continue(SourceFloor,entryUiObservation2.Slots,_operator,false)))
                return Fail("續跑來源與新建存檔不一致，保留存檔。",true);
            flag2 = bound.HasValue && DeepDungeonUi.ClickSaveSlotForEntry(bound.GetValueOrDefault().Index,
                SaveEventCompat.Strict || context.FarmingPlan?.IsSavedClimb==true ? bound : null,
                _dungeon.DutyDungeonId,entryUiObservation2.Slots);
            if(SaveEventCompat.Strict && flag2 && Proof!=null &&
                !Proof.Continue(SourceFloor,entryUiObservation2.Slots!,_operator,true))return Fail("存檔來源確認失敗。",true);
            if(SaveEventCompat.Strict && flag2 && _prepared==null)
            {
                Proof=CreatedSaveProof.AfterSelection(_dungeon.DutyDungeonId,SourceSlot,SourceFloor,
                    _operator.Actor,_operator.Job,entryUiObservation2.Slots,true);
                if (Proof==null)return Fail("新建存檔的空槽證據不完整，請手動檢查。",true);
            }
			_saveSelectionSent |= flag2;
			break;
		}
		case EntryAction.SelectFixedParty:
			flag2 = EntryUiReader.ActivateSelectStringChoice((AtkUnitBase*)entryUiObservation2.Address, _text["ENTER_MENU_FIXED"]);
			break;
		case EntryAction.SelectFloor:
			flag2 = EntryUiReader.ActivateSelectStringChoice((AtkUnitBase*)entryUiObservation2.Address, _text.FloorLabel(SourceFloor));
			break;
		case EntryAction.Confirm:
			flag2 = DeepDungeonUi.Fire((AtkUnitBase*)entryUiObservation2.Address, 0);
			break;
		case EntryAction.AdvanceExplanation:
			flag2 = DeepDungeonUi.Fire((AtkUnitBase*)entryUiObservation2.Address);
			break;
		case EntryAction.Commence:
			flag2 = DeepDungeonUi.ClickCommenceButton();
            if(flag2)context.Entrance.Commenced();
			break;
		default:
			flag2 = false;
			break;
		}
		bool flag3 = flag2;
        if(SaveEventCompat.Strict && flag3)
        {
            if(entryDecision.Action==EntryAction.OpenSaves)_expectList=true;
            if(entryDecision.Action==EntryAction.SelectSave){_expectList=false;_saveWait.Clear();}
            if(_saveSelectionSent && entryDecision.Action is EntryAction.Confirm or EntryAction.Commence or EntryAction.SelectFloor or EntryAction.SelectFixedParty)
                _entryAcknowledged=true;
        }
        TwTrace.Emit("tw-duty-transition",new {step=entryDecision.Action.ToString(),sourceSlot=SourceSlot,
            dungeon=_dungeon.DutyDungeonId,floor=SourceFloor,sent=flag3},"entry",entryDecision.Action.ToString()+flag3);
		string expected = entryDecision.Action switch
		{
			EntryAction.OpenSaves => "读取存档列表", 
			EntryAction.SelectSave => "入场对话或任务申请", 
			EntryAction.Commence => "任务入场结果", 
			_ => "下一个入场画面或任务申请", 
		};
		_dispatch.RecordDispatch(tickCount, (flag3 && entryDecision.Action != EntryAction.OpenSaves) ? new EntryDispatchReceipt?(new EntryDispatchReceipt(entryDecision.Action.ToString(), expected)) : ((EntryDispatchReceipt?)null));
		if (flag3)
		{
			_lastNativeRequestAt = tickCount;
		}
		SetStatus(flag3 ? entryDecision.Reason : "原生操作未送出；等待重试。");
		context.RecordDiagnostic?.Invoke("entry-action", new
		{
			action = entryDecision.Action.ToString(),
			Kind = entryUiObservation.Kind,
			Addon = entryUiObservation.Addon,
			AddonId = entryUiObservation.AddonId,
			sourceSlot = SourceSlot,
			floor = SourceFloor,
			sent = flag3
		});
		Service.Log.Info($"[DungeonEntry] action={entryDecision.Action}, ui={entryUiObservation.Kind}, slot={SourceSlot}, floor={SourceFloor}, sent={flag3}");
		return Result;
		IL_0148:
		_dispatch.ClearReceipt();
		goto IL_0153;
	}

	private bool BindPrepared(IReadOnlyList<SaveSlotSnapshot> slots, out string error)
	{
		if (!_prepared.Observe(slots, out var source, out error))
		{
			return false;
		}
		_bound = source;
		if (_context != null)
		{
			_context.PreparedSaveDescription = _prepared.Description;
		}
		return true;
	}

	private static bool SameSource(in SaveSlotSnapshot expected, in SaveSlotSnapshot actual)
	{
		if (expected.Index == actual.Index && expected.Empty == actual.Empty && expected.StartFloor == actual.StartFloor && expected.Progress == actual.Progress)
		{
			return expected.Identity == actual.Identity;
		}
		return false;
	}

	private void ApproachNpc(long now, bool retryEligible)
	{
		IGameObject gameObject = NpcInteractionGuard.FindByBaseId(_dungeon.NpcDataId);
		IPlayerCharacter localPlayer = Service.LocalPlayer;
        var entrance = _context!.Entrance;
        var retry = entrance.NpcRetry;
        if (!_verifyOnly && (gameObject == null || localPlayer == null ||
            !EntranceRoute.AtInteractionDistance(localPlayer.Position,gameObject.Position)) &&
            entrance.RecheckApproach())
        {
            _approach.Reset();
            TraceNpc(now, "recheck", gameObject == null || localPlayer == null ? null :
                NpcInteractionGuard.InteractionRange.Distance(localPlayer.Position, gameObject.Position), false, 0);
            SetStatus(L10n.Text("重新确认入口位置","Checking the entrance again"));
            return;
        }
		if (gameObject == null || localPlayer == null)
		{
			_approach.Reset();
			SetStatus("等待入口 NPC 与角色。");
			return;
		}
		if (!NpcInteractionGuard.InteractionRange.HasArrived(localPlayer.Position, gameObject.Position))
		{
			OutsideApproachDecision approachDecision = _approach.Update(
				gameObject.Position,
				localPlayer.Position,
				NpcInteractionGuard.InteractionRange.Radius,
				Service.Condition[ConditionFlag.InCombat],
				localPlayer.IsDead,
				DutyState.IsClientTransitioning || (_context?.Duty.IsTransitioning ?? false),
				VNav.NavmeshReady(),
				DateTime.UtcNow,
				out string approachStatus);
			switch (approachDecision)
			{
			case OutsideApproachDecision.UseVNav:
				{
					NavigationState value = _navigation.Navigate(gameObject.Position, localPlayer.Position, NpcInteractionGuard.InteractionRange);
					SetStatus($"前往入口 NPC：{value}");
					return;
				}
			case OutsideApproachDecision.WaitingForVNav:
				SetStatus("等待入口 NPC 导航：" + approachStatus);
				return;
			case OutsideApproachDecision.MovingDirect:
				SetStatus("原生直线前往入口 NPC：" + approachStatus);
				return;
			case OutsideApproachDecision.Stopped:
			case OutsideApproachDecision.Failed:
				SetStatus(approachStatus);
				return;
			case OutsideApproachDecision.Arrived:
				break;
			}
		}
		_navigation?.Cancel();
		if (!_dispatch.CanDispatch(now))
		{
			EntryDispatchReceipt? pending = _dispatch.Pending;
			if (pending.HasValue)
			{
				SetStatus("已与入口 NPC 互动，等待" + pending.GetValueOrDefault().Expected + "。");
			}
			return;
		}
		float distance = NpcInteractionGuard.InteractionRange.Distance(localPlayer.Position, gameObject.Position);
        bool canWalk = retryEligible && entrance.CanWalkCloser && _context.Configuration.AutoTravelToEntrance;
        if (retry.Begin(gameObject.GameObjectId, now, distance, canWalk))
        {
            TraceNpc(now, "walk-start", distance, false, retry.Attempts);
            return;
        }
        bool flag = NpcInteractionGuard.TryInteract(_dungeon.NpcDataId, "PT entry", out string status,
            out ulong interacted, gameObject.GameObjectId);
		_dispatch.RecordDispatch(now);
		if (flag)
		{
			_lastNativeRequestAt = now;
            if (canWalk) retry.Sent(interacted, now);
		}
        TraceNpc(now, "interact", distance, flag, retry.Attempts);
		SetStatus(status);
	}

	private void TraceNpc(long now, string stage, float? distance, bool sent, int attempts)
    {
        if (now < _nextNpcTrace && stage != "walk-start" && !(sent && attempts == 2)) return;
        if (distance is { } meters && !float.IsFinite(meters)) distance = null;
        _nextNpcTrace = now + 5000;
        _context?.RecordDiagnostic?.Invoke("entrance-interaction", new {
            area = _dungeon.DutyDungeonId, floor = SourceFloor, stage, distance, sent, attempts,
            arrival = NpcInteractionGuard.InteractionRange.StoppingRadius,
            interaction = NpcInteractionGuard.MaxInteractDistance
        });
    }

    // Guidance only. A matching floor never proves that this run owns a save.
	internal static string NoFreeSlotReason(FarmingPlan plan, int requestedFloor, IReadOnlyList<SaveSlotSnapshot> slots)
	{
		if (plan is { Mode: FarmingMode.DeepProgression, IsTeam: false, EmergencyTakeover: false })
		{
			var available = slots.Where(s => !s.Empty && s.Enterable).ToArray();
			if (available.Length == 1 && available[0].StartFloor > requestedFloor && available[0].StartFloor < plan.MaxFloor)
			{
				int floor = available[0].StartFloor;
				return L10n.Text($"没有空槽，无法从第 {requestedFloor} 层新建。原存档已保留。如需继续，请点「从指定层接手登顶」，选择第 {floor} 层。",
					$"No free slot for a new run from floor {requestedFloor}. Saves preserved. Choose Climb from save and select floor {floor}.");
			}
		}
		if (SaveEventCompat.Strict && plan is { Mode: FarmingMode.Hoard, SaveUse: SaveUse.Create })
            return L10n.Traditional ? "沒有可新建的空槽。只會自動清理本輪建立的存檔，請核對並手動留出空槽後再開始。" :
                L10n.Text("没有可新建的空槽。只会自动清理本轮建立的存档，请核对并手动留出空槽后再开始。",
                    "No free slot. Only saves created in this run can be cleared automatically. Check your saves and free a slot before starting.");
        return L10n.Text("存档列表没有可用空槽，无法新建。", "No free slot for a new save.");
	}

	private EntryResult Fail(string reason, bool sourceConflict = false)
	{
		if (SaveEventCompat.Strict && (sourceConflict || _expectList || _saveSelectionSent)) SaveBlocked=true;
        TwTrace.Emit("tw-duty-transition",new {step="entry-failed",sourceConflict,sourceSlot=SourceSlot,selected=_saveSelectionSent});
        Result = new EntryResult(sourceConflict ? EntryOutcome.SourceConflict : EntryOutcome.Conflict, SourceSlot, SourceFloor, reason);
		if (_context != null)
		{
			_context.StatusIsError = true;
		}
		SetStatus(reason);
		_navigation?.Cancel();
		return Result;
	}

	private void SetStatus(string status)
	{
		if (_context != null)
		{
			_context.StatusLine = status;
		}
		if (!(_lastStatus == status))
		{
			_lastStatus = status;
			Service.Log.Info("[DungeonEntry] " + status);
		}
	}

	public void Dispose()
	{
		_approach.Dispose();
		_navigation?.Cancel();
		_context = null;
	}
}
