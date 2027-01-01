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
using DeepDungeon.Fsd.Dalamud.Movement;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;
using DeepDungeon.Fsd.Dalamud.moveHelper;
using DeepDungeon.Fsd.Runtime;
using FFXIVClientStructs.FFXIV.Client.Enums;
using FFXIVClientStructs.FFXIV.Component.GUI;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Entry;

internal sealed partial class DungeonEntryController : IDisposable
{
	private readonly DungeonData _dungeon;

	private int _requestedFloor;
    internal int AllowedEntrances { get; init; }
    private bool _floorSent;
    private bool RequireProof => SaveEventCompat.Strict || _context?.FarmingPlan?.Target!=null ||
        _context?.FarmingPlan?.FreshSeries==true;
    private int NewEntryMask => _saveSelectionSent && _prepared==null && !_floorSent ? AllowedEntrances : 0;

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
	private EntryResponseGuard _response = new();
    private bool _saveSelectionSent => _response.SelectionSent;
    private bool _dispatching;
    private int _attempt;
    private string _lastWait = "";
    private long _nextWaitTrace;

    private readonly SaveReadWait _saveWait=new(),_panelWait=new();
    private (ulong Actor,uint Job) _operator;
    private bool _entryAcknowledged;
    private bool _expectList;
    internal CreatedSaveProof Proof { get; set; }
    internal bool HasSelectionReceipt => _saveSelectionSent;
    internal void PauseForRegroup() => _response.PauseForParty();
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
        if (RequireProof)
        {
            if(SaveEventCompat.Strict) SaveEventCompat.ResetRead();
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
            _response = new EntryResponseGuard();
#if DDH_TW
            _readSource=null;
            _readConsent=new();
            _readStage="";
#endif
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
		if (_dispatching) return Result;
		RunContext context = _context;
		if (context == null || _text == null || Result.Outcome != EntryOutcome.Pending)
		{
			_approach.Reset();
			return Result;
		}
		if (DutyState.IsClientTransitioning || context.Duty.IsTransitioning)
		{
			_response.Interrupt();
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
		EntryUiObservation entryUiObservation = EntryUiReader.Read(_text, SourceFloor,NewEntryMask);
        if (NewEntryMask!=0 && entryUiObservation.ChosenFloor>0 && entryUiObservation.ChosenFloor!=SourceFloor)
        {
            var candidate=entryUiObservation.ChosenFloor;
            if (Proof==null || !Proof.SelectNewFloor(candidate,NewEntryMask))
                return Fail(L10n.Text("新档入口无法验证，已保留存档。","Cannot verify the entrance. Save kept."),true);
            context.RecordDiagnostic?.Invoke("target-hoard-entrance",new { previous=SourceFloor, candidate, allowed=NewEntryMask });
            _requestedFloor=candidate;
        }
        bool retryEligible = EntranceNpcRetry.Eligible(entryUiObservation.Kind, entryUiObservation.QueuePending,
            _verifyOnly, _bound.HasValue, _expectList || _saveSelectionSent, _response.Started);
        if (!retryEligible && context.Entrance.NpcRetry.Npc != 0)
        {
            context.RecordDiagnostic?.Invoke("entrance-interaction", new {
                area = _dungeon.DutyDungeonId, floor = SourceFloor, stage = "ui-observed",
                ui = entryUiObservation.Kind.ToString(), queued = entryUiObservation.QueuePending,
                attempts = context.Entrance.NpcRetry.TotalAttempts
            });
            context.EntryView.Clear();
            context.Entrance.NpcRetry.ClearAttempts();
        }
        if (RequireProof)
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
            if (!_response.Started && !context.Duty.IsInDuty && entryUiObservation.Addon=="DeepDungeonSaveData")
            {
                if (_saveWait.Expired(tickCount))
                {
                    SaveBlocked=true;
                    return Fail("等待存檔列表逾時，請匯出日誌，原存檔已保留。");
                }
            }
            else _saveWait.Clear();
        }
        if (entryUiObservation.Kind is not (EntryUiKind.Incomplete or EntryUiKind.Unknown))
            _dispatch.Observe(entryUiObservation.Revision, tickCount);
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
        #if DDH_TW
        if (ReviewReadConsent(entryUiObservation,tickCount)) return Result;
#endif
        EntryProgress progress = _response.Observe(entryUiObservation, context.Duty.IsInDuty, tickCount);
        if (progress != EntryProgress.Continue)
        {
            TraceWait(entryUiObservation, tickCount, _response.Reason);
            if (progress == EntryProgress.Timeout)
                return StopUncertain(L10n.Text("等待入场回应超时。已保留存档，未重发指令。请检查入口窗口并导出日志。",
                    "Entry response timed out. Save kept. Check the entrance dialog and export the log."));
            SetStatus(progress == EntryProgress.Stabilizing
                ? L10n.Text("正在确认入口窗口。","Checking the entrance dialog.")
                : L10n.Text("已送出入场操作，等待游戏回应。","Entry action sent. Waiting for the game."));
            return Result;
        }
        if (_response.Started)
        {
            if (context.Duty.IsInDuty) TraceWait(entryUiObservation,tickCount,"in-duty");
            else if (entryUiObservation.QueuePending && entryUiObservation.QueueMatches)
                TraceWait(entryUiObservation,tickCount,"matched-queue");
        }
        // Merely reading an empty slot is never evidence of its selection.
        bool selected = _bound.HasValue && _saveSelectionSent;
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
			if (RequireProof && Proof!=null &&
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
                    if(RequireProof && Proof!=null &&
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
                if (context.FarmingPlan is { PreservedClimbSlot:not null } series &&
                    (array.Length!=1 || !series.MayCreateIn(array[0].Index,entryUiObservation.Slots)))
                    return Fail(L10n.Text("未能核对保留的原档与另一空槽，已停止。",
                        "Cannot verify the original save and a different free slot. Stopped."),true);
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
            _response.PauseForParty();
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
		if (!_dispatch.CanDispatch(tickCount)) return Result;
        if (context.Token.IsCancellationRequested || context.StatusIsError || context.Duty.StateReadFailed)
        {
            _response.Interrupt();
            return Result;
        }

        _dispatching = true;
        try { return DispatchEntry(context, action, entryUiObservation, tickCount); }
        finally { _dispatching = false; }
	}

    private unsafe EntryResult DispatchEntry(RunContext context, EntryAction action, EntryUiObservation observed, long now)
    {
        int attempt = ++_attempt;
        long stableMs = _response.StableMs(now);
        // The run recorder flushes this before we re-read the live window. No raw
        // dialog strings, fingerprints, actor IDs or native pointers in the log.
        context.RecordDiagnostic?.Invoke("entry-action-begin", new
        {
            attempt, action=action.ToString(), dungeon=_dungeon.DutyDungeonId, floor=SourceFloor,
            sourceSlot=SourceSlot, creating=_prepared==null, ui=observed.Kind.ToString(),
            observed.Addon, observed.AddonId, choice=observed.Choice, stableMs,
            previous=_response.LastSent.ToString(), elapsedMs=_response.WaitingMs(now),
            observed.QueuePending, observed.QueueMatches, queue=observed.QueueState?.ToString(),
            selectionSent=_saveSelectionSent
        });

        bool sent = false;
        bool uncertain = false;
        bool sourceConflict = false;
        string reason = "not-sent";
        EntryUiObservation current = EntryUiReader.Read(_text, SourceFloor,NewEntryMask);
        bool same = EntryResponseGuard.SameWindow(observed, current) && current.ChosenFloor==observed.ChosenFloor;
        if (!same || context.Duty.IsInDuty || context.Duty.IsTransitioning || DutyState.IsClientTransitioning ||
            context.Duty.StateReadFailed || context.Token.IsCancellationRequested)
        {
            reason = same ? "transition" : "window-changed";
        }
        else
        {
            try
            {
                switch (action)
                {
                    case EntryAction.OpenSaves:
                        sent = EntryUiReader.ActivateChoice((AtkUnitBase*)current.Address, _text["START_MENU_ENTER"]);
                        break;
                    case EntryAction.SelectSave:
                        if (_prepared==null && context.FarmingPlan?.MayCreateIn(SourceSlot,current.Slots)==false)
                        {
                            sourceConflict=true;
                            reason="reserved-slot-changed";
                            break;
                        }
                        if (RequireProof && Proof != null && (current.Slots == null ||
                            !Proof.Continue(SourceFloor, current.Slots, _operator, false)))
                        {
                            sourceConflict = true;
                            reason = "source-conflict";
                            break;
                        }
                        sent = _bound.HasValue && DeepDungeonUi.ClickSaveSlotForEntry(SourceSlot, _bound,
                            _dungeon.DutyDungeonId, current.Slots, out uncertain);
                        break;
                    case EntryAction.SelectFixedParty:
                        sent = EntryUiReader.ActivateSelectStringChoice(current, _text["ENTER_MENU_FIXED"]);
                        break;
                    case EntryAction.SelectFloor:
                        sent = EntryUiReader.ActivateSelectStringChoice(current, _text.FloorLabel(SourceFloor));
                        break;
                    case EntryAction.Confirm:
                        sent = DeepDungeonUi.Fire((AtkUnitBase*)current.Address, 0);
                        uncertain = !sent;
                        break;
                    case EntryAction.AdvanceExplanation:
                        sent = DeepDungeonUi.Fire((AtkUnitBase*)current.Address);
                        uncertain = !sent;
                        break;
                    case EntryAction.Commence:
                        sent = DeepDungeonUi.ClickCommenceButton();
                        if (sent) context.Entrance.Commenced();
                        else uncertain = true;
                        break;
                }
                if (uncertain) reason = "native-result-unknown";
                else if (sent) reason = "dispatched";
            }
            catch (Exception ex)
            {
                uncertain = true;
                reason = ex.GetType().Name;
            }
        }

        long finished = Environment.TickCount64;
        _dispatch.RecordDispatch(finished);
        if (sent)
        {
            _response.Submitted(current.Kind, finished);
            _lastNativeRequestAt = finished;
        }
        else _response.Interrupt();

        context.RecordDiagnostic?.Invoke("entry-action", new
        {
            attempt, action=action.ToString(), observed.Kind, observed.Addon, observed.AddonId,
            sourceSlot=SourceSlot, floor=SourceFloor, sent, uncertain, reason,
            elapsedMs=finished-now, currentKind=current.Kind.ToString(), currentId=current.AddonId
        });
        if (sourceConflict) return Fail("續跑來源與新建存檔不一致，保留存檔。",true);
        if (uncertain)
            return StopUncertain(L10n.Text("无法确认入场指令结果，已停止且保留存档。请导出日志。",
                "Entry result unknown. Stopped with save preserved. Export the log."));

        if (sent && action==EntryAction.SelectFloor) _floorSent=true;
        if (RequireProof && sent)
        {
            if (action == EntryAction.OpenSaves) _expectList = true;
            if (action == EntryAction.SelectSave)
            {
                _expectList = false;
#if DDH_TW
                if (_prepared!=null && !_verifyOnly) _readSource=current;
#endif
                _saveWait.Clear();
                if (Proof != null && !Proof.Continue(SourceFloor,current.Slots!,_operator,true))
                    return Fail("存檔來源確認失敗，已保留存檔。",true);
                if (_prepared == null)
                {
                    Proof = AllowedEntrances!=0 || _context?.FarmingPlan?.FreshSeries==true
                        ? CreatedSaveProof.ForTarget(_dungeon.DutyDungeonId,SourceSlot,SourceFloor,
                            _operator.Actor,_operator.Job,current.Slots,true,SaveEventCompat.Strict)
                        : CreatedSaveProof.AfterSelection(_dungeon.DutyDungeonId,SourceSlot,SourceFloor,
                        _operator.Actor,_operator.Job,current.Slots,true);
                    if (Proof == null) return Fail("新建存檔的空槽證據不完整，請手動檢查。",true);
                }
            }
            if (_saveSelectionSent && action is EntryAction.Confirm or EntryAction.Commence or
                EntryAction.SelectFloor or EntryAction.SelectFixedParty) _entryAcknowledged = true;
        }
        TwTrace.Emit("tw-duty-transition",new {step=action.ToString(),sourceSlot=SourceSlot,
            dungeon=_dungeon.DutyDungeonId,floor=SourceFloor,sent},"entry",action.ToString()+sent);
        SetStatus(sent ? L10n.Text("入场操作已送出，等待游戏回应。","Entry action sent. Waiting for the game.")
            : L10n.Text("窗口尚未就绪，正在重新确认。","Checking the entry dialog again."));
        Service.Log.Info($"[DungeonEntry] action={action}, ui={observed.Kind}, slot={SourceSlot}, floor={SourceFloor}, sent={sent}");
        return Result;
    }

    private void TraceWait(EntryUiObservation ui, long now, string reason)
    {
        string detail = ui.Detail is "popup-changing" or "item-unavailable" or "list-not-ready" or
            "not-ready" or "menu-not-exclusive-or-ready" ? ui.Detail : "";
        string key = $"{_response.LastSent}/{ui.Kind}/{reason}/{detail}";
        if (key == _lastWait && now < _nextWaitTrace) return;
        _lastWait = key;
        _nextWaitTrace = now + 5000;
        _context?.RecordDiagnostic?.Invoke("entry-response", new
        {
            attempt=_attempt, dungeon=_dungeon.DutyDungeonId, floor=SourceFloor, sourceSlot=SourceSlot,
            previous=_response.LastSent.ToString(), current=ui.Kind.ToString(), ui.Addon, ui.AddonId,
            reason, detail, waitingMs=_response.WaitingMs(now), stableMs=_response.StableMs(now),
            ui.QueuePending, ui.QueueMatches, ui.ConfirmDisabled, selectionSent=_saveSelectionSent
        });
    }

    private EntryResult StopUncertain(string reason)
    {
        // A fixed-party leader may retry lobby errors, never an uncertain save transaction.
        SaveBlocked = true;
        return Fail(reason);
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
		if (!_dispatch.CanDispatch(now)) return;
		float distance = NpcInteractionGuard.InteractionRange.Distance(localPlayer.Position, gameObject.Position);
        if (!retryEligible)
        {
            // Verification and transactions use their original single-dispatch path.
            if (!_context.EntryView.Prepare(_context,gameObject,_dungeon.NpcDataId,_dungeon.TerritoryIdOutside,
                _verifyOnly ? "verify" : "bound")) return;
            bool ok = NpcInteractionGuard.TryEnter(_dungeon.NpcDataId,gameObject.GameObjectId,out string message,out _);
            _dispatch.RecordDispatch(now);
            if (ok) _lastNativeRequestAt = now;
            TraceNpc(now, "interact", distance, ok, 0);
            SetStatus(message);
            return;
        }

        var ctx = _context;
        if (ctx.Token.IsCancellationRequested || ctx.StatusIsError || ctx.Duty.IsInDuty ||
            ctx.Duty.StateReadFailed || localPlayer.IsDead || EntranceTravel.BlockReason() != null ||
            EntryUiReader.HasWindowOrQueue() || UserMovementInput.IsActive ||
            CameraInputCompat.GetCameraInputSource()!=0) return;
        if (!EntranceRoute.TryGet(_dungeon.DutyDungeonId, out var route) ||
            Service.ClientState.TerritoryType != route.Zone || !route.MatchesNpc(gameObject.BaseId, gameObject.Position) ||
            !EntranceRoute.AtInteractionDistance(localPlayer.Position, gameObject.Position))
        {
            TraceNpc(now, "invalid-entry-position", distance, false, retry.TotalAttempts);
            SetStatus(L10n.Text("等待确认入口 NPC 位置","Checking the entrance NPC position"));
            return;
        }

        ulong actor = gameObject.GameObjectId;
        bool selected = NpcInteractionGuard.Selected(gameObject);
        uint? previous = Service.TargetManager.Target?.BaseId;
        float? angle = EntranceNpcRetry.Angle(localPlayer.Position, gameObject.Position, localPlayer.Rotation);
        bool canWalk = entrance.CanWalkCloser && ctx.Configuration.AutoTravelToEntrance &&
            ctx.FarmingPlan?.TeamMember != true && !Service.Condition[ConditionFlag.Mounted] &&
            !Service.Condition[ConditionFlag.InFlight];
        var visible = NpcViewTarget.OnScreen(gameObject.Position);
        var step = retry.Next(actor, now, distance, selected, angle, canWalk, visible);
        switch (step)
        {
            case EntranceContact.Wait: return;
            case EntranceContact.Align:
                ctx.EntryView.Aim(actor, gameObject.BaseId, route.Zone, now);
                bool turned = NpcInteractionGuard.PrepareEntrance(gameObject, !EntranceNpcRetry.Facing(angle));
                TraceNpc(now, "orient", distance, false, retry.TotalAttempts, previous, angle, turned, onScreen: visible);
                SetStatus(L10n.Text("正在选中并面向入口 NPC","Facing the entrance NPC"));
                return;
            case EntranceContact.Walk:
                TraceNpc(now, "walk-start", distance, false, retry.TotalAttempts, previous, angle);
                return;
            case EntranceContact.Exhausted:
                TraceNpc(now, "unanswered", distance, false, retry.TotalAttempts, previous, angle);
                StopUncertain(L10n.Text("入口 NPC 多次未响应。已停止交互并保留存档，请移至 NPC 正面后重试。",
                    "No response from the entrance NPC. Save preserved. Move in front of the NPC and retry."));
                return;
        }

        string status = L10n.Text("等待选中入口 NPC","Waiting for the entrance NPC to be selected");
        ulong? nativeResult = null;
        if (step==EntranceContact.FacingMiss) status=L10n.Text("等待角色面向入口 NPC","Waiting to face the entrance NPC");
        bool sent = step == EntranceContact.Interact &&
            NpcInteractionGuard.TryEnter(_dungeon.NpcDataId, actor, out status, out nativeResult);
        _dispatch.RecordDispatch(now);
        if (sent) _lastNativeRequestAt = now;
        retry.Sent(actor, now);
        TraceNpc(now, sent ? "interact" : step==EntranceContact.FacingMiss ? "facing-missed" : "selection-missed", distance, sent, retry.TotalAttempts,
            previous, angle, null, nativeResult, visible);
        SetStatus(status);
    }

	private void TraceNpc(long now, string stage, float? distance, bool sent, int attempts,
        uint? selectedBaseId = null, float? angle = null, bool? autoFace = null, ulong? nativeResult = null, bool? onScreen = null)
    {
        if (now < _nextNpcTrace && selectedBaseId == null && !angle.HasValue && stage is not ("walk-start" or "unanswered")) return;
        if (distance is { } meters && !float.IsFinite(meters)) distance = null;
        _nextNpcTrace = now + 5000;
        _context?.RecordDiagnostic?.Invoke("entrance-interaction", new {
            area = _dungeon.DutyDungeonId, floor = SourceFloor, stage, distance, sent, attempts,
            expectedBaseId = _dungeon.NpcDataId, selectedBaseId, facingErrorDegrees = angle, autoFace, nativeResult, onScreen,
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
		if (sourceConflict || _saveSelectionSent || SaveEventCompat.Strict && _expectList) SaveBlocked=true;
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
