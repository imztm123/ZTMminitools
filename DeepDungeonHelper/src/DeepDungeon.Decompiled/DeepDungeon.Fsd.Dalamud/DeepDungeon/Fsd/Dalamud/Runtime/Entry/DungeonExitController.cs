// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-22.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;
using System.Collections.Generic;
using System.Numerics;
using Dalamud.Game;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Game.ClientState.Objects.Enums;
using Dalamud.Game.ClientState.Objects.SubKinds;
using Dalamud.Game.ClientState.Objects.Types;
using Dalamud.Utility;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime.Helpers;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;
using DeepDungeon.Fsd.Dalamud.moveHelper;
using FFXIVClientStructs.FFXIV.Client.Game.Control;
using FFXIVClientStructs.FFXIV.Client.Game.Object;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using OmenTools.Extensions;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Entry;

internal sealed class DungeonExitController(bool returnToEntrance, uint entranceNpcBaseId = 0u) : IDisposable
{
	private readonly record struct ExitUiObservation(ExitUiKind Kind, nint Address, string Revision, bool ConfirmDisabled = false, string? Prompt = null, string Detail = "", uint ButtonNode = 0);

	private const uint PtRestExitDataId = 2014757u;

	private const uint PotdRestExitDataId = 2006016u;

	private const uint HohRestExitDataId = 2009523u;

	private const uint EoRestExitDataId = 2013290u;

	private readonly uint _entranceNpcBaseId = entranceNpcBaseId;

	private static readonly NavigationRange RestExitRange = new NavigationRange(2f, NavigationDistanceMetric.Spatial);

	private static readonly string[] BlockingWindows = new string[4] { "SelectString", "Talk", "EventTalk", "ContentsFinderConfirm" };

	private static readonly uint[] RestWarpRowIds = new uint[4] { 131612u, 131236u, 131298u, 131517u };

	private RunContext? _context;

	private NavigationHelper? _navigation;

	private readonly OutsideApproachController _approach = new OutsideApproachController();

	private EntryDispatchGate _dispatch = new EntryDispatchGate();

    private ExitWindowText _words = new();
    private bool _handoff;

    private string _status = "";

    private void ReadLabels(bool alternatives)
    {
        var words = new ExitWindowText();
        void Load(ClientLanguage language)
        {
            try
            {
                var sheet = Service.DataManager.GetExcelSheet<Addon>(language);
                string Row(uint id) => sheet.GetRowOrDefault(id)?.Text.ExtractText() ?? "";
                words.Add(Row(2545), Row(10438), Row(10444));
            }
            catch (Exception ex)
            {
                _context?.RecordDiagnostic?.Invoke("exit-label-unavailable", new { language, error = ex.GetType().Name });
            }
        }
        var current = Service.DataManager.Language;
        Load(current);
        if (alternatives && current is ClientLanguage.English or ClientLanguage.Japanese or ClientLanguage.French or ClientLanguage.German)
        {
            foreach (var language in new[] { ClientLanguage.English, ClientLanguage.Japanese, ClientLanguage.French, ClientLanguage.German })
                if (language != current) Load(language);
        }
        var warps = Service.DataManager.GetExcelSheet<Warp>();
        foreach (uint id in RestWarpRowIds)
            words.AddRest(warps.GetRowOrDefault(id)?.Question.ExtractText());
        _words = words;
    }

	private CompletedDutyExitGuard _guard = new();

    // Telemetry only. Occupancy is also seen on normal scoring screens,
    // so it must not block the first request, retries or result handling.
    private static object ExitOccupancy()
    {
        try { return new {
        occupied=Service.Condition[ConditionFlag.Occupied33],
        cutscene=Service.Condition[ConditionFlag.OccupiedInCutSceneEvent],
        watching=Service.Condition[ConditionFlag.WatchingCutscene78]
        }; }
        catch { return new { unknown=true }; }
    }

	private long _nextRead;

	private long _lastRequest = long.MinValue;

	public bool IsPrepared => _context != null;

	public ExitOutcome Outcome { get; private set; }

	public void Prepare(RunContext context)
	{
		_context = context;
		_navigation = new NavigationHelper(context.Navigator);
		_dispatch = new EntryDispatchGate();
		_guard = new();
		_nextRead = 0L;
		_lastRequest = long.MinValue;
		Outcome = ExitOutcome.Pending;
        _handoff = false;
        ReadLabels(false);
		SetStatus("等待目前副本与出口 UI。");
	}

	internal static bool AwaitMemberTransfer(FarmingPlan plan, ExitAction action, EntryDispatchReceipt receipt,
		string scope, long sinceDispatch) =>
		plan is { TeamMember: true, Mode: FarmingMode.DeepProgression } &&
		receipt.Scope == scope && receipt.Action == nameof(ExitAction.ConfirmRestExit) &&
		action == ExitAction.ApproachRestExit && sinceDispatch is >= 0 and < 2500;

	public unsafe ExitOutcome Update()
	{
		RunContext context = _context;
		if (context == null || _handoff || Outcome == ExitOutcome.Completed)
		{
			_approach.Reset();
			return Outcome;
		}
		if (DutyState.IsClientTransitioning || context.Duty.IsTransitioning || context.Duty.StateReadFailed)
		{
			_approach.Reset();
			_guard.Pause(Environment.TickCount64);
			_navigation?.Cancel();
			SetStatus("等待退本过图完成。");
			return Outcome;
		}
		_approach.RefreshDirectMovement();
		long tickCount = Environment.TickCount64;
		if (tickCount < _nextRead)
		{
			return Outcome;
		}
		_nextRead = tickCount + 100;
		IGameObject gameObject = (context.Duty.IsInDuty ? FindResultExit(context) : FindNearestRestExit());
		bool atEntrance = IsAtEntrance();
		ExitUiObservation exitUiObservation = ReadUi(context.Duty.IsInDuty);
		ExitFacts facts = new ExitFacts(Transitioning: false, context.Duty.IsInDuty, atEntrance, !context.Duty.IsInDuty && gameObject != null, Service.Condition[ConditionFlag.InCombat], exitUiObservation.Kind, context.Duty.IsInDuty && gameObject != null);
		ExitAction exitAction = ExitUiPolicy.Decide(in facts, returnToEntrance);
		string text = $"{Service.ClientState.TerritoryType}:{facts.InDuty}";
		string text2 = exitAction.ToString();
		string revision = ((exitAction == ExitAction.ApproachRestExit || exitAction == ExitAction.ApproachDutyExit) ? $"{exitAction}:{gameObject?.GameObjectId}" : $"{exitAction}:{exitUiObservation.Revision}");
		if (exitAction == ExitAction.Complete)
		{
			_dispatch.ClearReceipt();
			_navigation?.Cancel();
			Outcome = ExitOutcome.Completed;
			SetStatus(returnToEntrance ? "已回到入口 NPC。" : "已离开副本。");
			return Outcome;
		}
		bool guarded = !returnToEntrance && facts.InDuty && context.DutyCompletionObserved
			&& !context.DutyFailureObserved && context.Duty.IsBossFloor && !context.TerminalRoomObserved;
		if (guarded)
		{
            if (!facts.InCombat && _guard.Expired(tickCount))
            {
                _handoff = true;
                _navigation?.Cancel();
                _approach.Reset();
                context.StatusLine = L10n.Text("已通关，但 30 秒内未能确认退本。请手动退出并检查存档，已停止自动操作。",
                    "Set cleared. Exit not confirmed after 30 seconds. Automation stopped. Leave manually and check your save.");
                context.StatusIsError = true;
                context.RecordDiagnostic?.Invoke("exit-manual-required", new {
                    floor = context.Duty.Floor, ui = facts.Ui.ToString(), exitUiObservation.Detail,
                    language = Service.DataManager.Language.ToString(),
                    requests = _guard.Count(ExitAction.RequestDutyExit), confirmations = _guard.Count(ExitAction.ConfirmDutyExit),
                    results = _guard.Count(ExitAction.LeaveResult), pending = _dispatch.Pending?.Action,
                    occupancy=ExitOccupancy()
                });
                Service.Chat.Print("[DDH] " + context.StatusLine);
                return Outcome;
            }
            if (facts.Ui is ExitUiKind.Unknown or ExitUiKind.Incomplete)
                _dispatch.Observe(revision, tickCount, preservePending: true);
            if (!facts.InCombat && _guard.ShouldRefresh(tickCount, facts.Ui))
            {
                ReadLabels(true);
                context.RecordDiagnostic?.Invoke("exit-reprobe",new {floor=context.Duty.Floor, ui=facts.Ui.ToString(), exitUiObservation.Detail});
                return Outcome;
            }
			string reason = _guard.WaitReason(facts, exitAction, tickCount);
			if (reason.Length > 0)
			{
				_navigation?.Cancel();
				SetStatus(reason);
				if (_guard.ShouldLog(tickCount))
				{
					context.RecordDiagnostic?.Invoke("exit-wait", new
					{
						floor = context.Duty.Floor, reason, ui = facts.Ui.ToString(), facts.InCombat,
						action = text2, attempts = _guard.Count(exitAction), pending = _dispatch.Pending?.Action,
                        occupancy=ExitOccupancy(),
                        language = Service.DataManager.Language.ToString(), exitUiObservation.Detail,
                        requests = _guard.Count(ExitAction.RequestDutyExit), confirmations = _guard.Count(ExitAction.ConfirmDutyExit),
                        results = _guard.Count(ExitAction.LeaveResult)
					});
				}
				return Outcome;
			}
		}
		bool flag = false;
		EntryDispatchReceipt? pending = _dispatch.Pending;
		if (pending.HasValue)
		{
			EntryDispatchReceipt valueOrDefault = pending.GetValueOrDefault();
			// The rest exit can become targetable again before the zone transition starts.
			// A confirmed arrival above still completes immediately.
			if (returnToEntrance && AwaitMemberTransfer(context.FarmingPlan, exitAction, valueOrDefault, text, tickCount - _lastRequest))
			{
				_navigation?.Cancel();
				SetStatus(L10n.Text("已确认离开休息区，等待过图。", "Rest area exit confirmed. Waiting for transfer."));
				return Outcome;
			}
			if (valueOrDefault.Scope != text || (guarded && CompletedDutyExitGuard.AdvancesToResult(valueOrDefault.Action, exitAction)) || (valueOrDefault.Action == "LeaveResult" && (exitAction == ExitAction.ConfirmDutyExit || exitAction == ExitAction.ConfirmRestExit)) || (exitUiObservation.Kind == ExitUiKind.None && _dispatch.ResultStillUnconfirmed(tickCount) && (exitAction == ExitAction.RequestDutyExit || exitAction == ExitAction.ApproachRestExit || exitAction == ExitAction.ApproachDutyExit)))
			{
				_dispatch.ClearReceipt();
			}
			else
			{
				if (!(valueOrDefault.Action == text2) || !(valueOrDefault.Prompt == exitUiObservation.Prompt) || exitUiObservation.ConfirmDisabled)
				{
					if (exitUiObservation.ConfirmDisabled && valueOrDefault.Prompt == exitUiObservation.Prompt)
					{
						_dispatch.ObserveDisabledControl(valueOrDefault.Action + ":" + exitUiObservation.Revision);
					}
					_navigation?.Cancel();
					SetStatus(_dispatch.ResultStillUnconfirmed(tickCount) ? $"已送出 {valueOrDefault.Action}，尚未观测到过图或可重试的出口。目前 UI：{exitUiObservation.Kind}。" : "已送出退本确认，等待过图。");
					return Outcome;
				}
				flag = true;
			}
		}
		if (exitAction == ExitAction.Wait)
		{
			_navigation?.Cancel();
			ExitUiKind kind = exitUiObservation.Kind;
			SetStatus((kind == ExitUiKind.Incomplete || kind == ExitUiKind.Unknown) ? ("等待可识别的退本 UI：" + exitUiObservation.Revision) : "等待出口或可退本状态。");
			return Outcome;
		}
		_dispatch.Observe(revision, tickCount, flag);
		if (!_dispatch.CanDispatch(tickCount, flag))
		{
			pending = _dispatch.Pending;
			if (pending.HasValue)
			{
				EntryDispatchReceipt valueOrDefault2 = pending.GetValueOrDefault();
				SetStatus($"已送出退本操作 {valueOrDefault2.Action}，等待{valueOrDefault2.Expected}。");
			}
			return Outcome;
		}
		if ((exitAction == ExitAction.RequestDutyExit || exitAction == ExitAction.ApproachRestExit || exitAction == ExitAction.ApproachDutyExit) && _lastRequest != long.MinValue && tickCount - _lastRequest < InteractionTiming.GetRetryMilliseconds())
		{
			return Outcome;
		}
		if (exitAction == ExitAction.ApproachRestExit || exitAction == ExitAction.ApproachDutyExit)
		{
			IPlayerCharacter localPlayer = Service.LocalPlayer;
			if (localPlayer == null || gameObject == null || !gameObject.IsTargetable)
			{
				return Outcome;
			}
			if (!RestExitRange.HasArrived(localPlayer.Position, gameObject.Position))
			{
				if (!context.Duty.IsInDuty)
				{
					OutsideApproachDecision approachDecision = _approach.Update(
						gameObject.Position,
						localPlayer.Position,
						RestExitRange.Radius,
						Service.Condition[ConditionFlag.InCombat],
						localPlayer.IsDead,
						DutyState.IsClientTransitioning || context.Duty.IsTransitioning,
						VNav.NavmeshReady(),
						DateTime.UtcNow,
						out string approachStatus);
					switch (approachDecision)
					{
					case OutsideApproachDecision.UseVNav:
						break;
					case OutsideApproachDecision.WaitingForVNav:
						SetStatus("等待休息区出口导航：" + approachStatus);
						return Outcome;
					case OutsideApproachDecision.MovingDirect:
						SetStatus("原生直线前往休息区出口：" + approachStatus);
						return Outcome;
					case OutsideApproachDecision.Stopped:
					case OutsideApproachDecision.Failed:
						SetStatus(approachStatus);
						return Outcome;
					}
				}
				NavigationState value = _navigation.Navigate(gameObject.Position, localPlayer.Position, RestExitRange);
				SetStatus($"前往{(context.Duty.IsInDuty ? "终局" : "休息区")}出口：{value}");
				return Outcome;
			}
		}
		_approach.Reset();
		_navigation?.Cancel();
		ExitUiObservation exitUiObservation2 = ReadUi(context.Duty.IsInDuty);
		if (exitUiObservation2.Revision != exitUiObservation.Revision || exitUiObservation2.Kind != exitUiObservation.Kind || exitUiObservation2.ConfirmDisabled ||
            exitUiObservation2.Address != exitUiObservation.Address || exitUiObservation2.ButtonNode != exitUiObservation.ButtonNode)
		{
			return Outcome;
		}
		if (guarded)
		{
			if (Service.Condition[ConditionFlag.InCombat] || DutyState.IsClientTransitioning || context.Duty.IsTransitioning)
			{
				_guard.Pause(Environment.TickCount64);
				return Outcome;
			}
			_guard.Attempted(exitAction, tickCount);
		}
		bool flag2 = false;
		switch (exitAction)
		{
		case ExitAction.LeaveResult:
		{
			AtkUnitBase* address = (AtkUnitBase*)exitUiObservation2.Address;
            if (exitUiObservation2.ButtonNode == 0) break;
			AtkResNode* ptr2 = address->UldManager.SearchNodeById(exitUiObservation2.ButtonNode);
			if (ptr2 == null)
			{
				break;
			}
			AtkEvent* ptr3 = ptr2->AtkEventManager.Event;
			int num = 0;
			while (ptr3 != null && num < 64)
			{
				if (ptr3->State.EventType == AtkEventType.ButtonClick)
				{
					address->ReceiveEvent(ptr3->State.EventType, (int)ptr3->Param, ptr3, null);
					flag2 = true;
					break;
				}
				num++;
				ptr3 = ptr3->NextEvent;
			}
			break;
		}
		case ExitAction.RequestDutyExit:
			flag2 = LeaveDutyHelper.TryRequestLeaveDuty();
			break;
		case ExitAction.ConfirmDutyExit:
		case ExitAction.ConfirmRestExit:
			flag2 = DeepDungeonUi.Fire((AtkUnitBase*)exitUiObservation2.Address, 0);
			break;
		case ExitAction.ApproachRestExit:
		case ExitAction.ApproachDutyExit:
		{
			TargetSystem* ptr = TargetSystem.Instance();
			if (ptr != null && gameObject != null && gameObject.IsTargetable)
			{
				ptr->InteractWithObject(ptr->Target = (GameObject*)gameObject.Address);
				flag2 = true;
			}
			break;
		}
		}
		bool flag3 = exitAction == ExitAction.ConfirmDutyExit || exitAction == ExitAction.ConfirmRestExit || exitAction == ExitAction.LeaveResult;
		_dispatch.RecordDispatch(tickCount, (flag2 & flag3) ? new EntryDispatchReceipt?(new EntryDispatchReceipt(text2, "退本过图及目的地", text, exitUiObservation.Prompt)) : ((EntryDispatchReceipt?)null));
		if (flag2)
		{
			_lastRequest = tickCount;
		}
		SetStatus($"退本操作 {exitAction}：{(flag2 ? "已送出，等待结果" : "未送出")}");
		context.RecordDiagnostic?.Invoke("exit-action", new
		{
			action = exitAction.ToString(),
			Kind = exitUiObservation.Kind,
			Revision = exitUiObservation.Revision,
			sent = flag2,
			attempt = _guard.Count(exitAction),
            occupancy=ExitOccupancy(),
            floor = context.Duty.Floor
		});
		return Outcome;
	}

	private unsafe ExitUiObservation ReadUi(bool inDuty)
	{
		if (DeepDungeonUi.TryGetVisibleAddon("SelectYesno", out var addon))
		{
			string text = $"SelectYesno:{addon->Id}:{(nint)addon:X}";
			if (!addon->IsAddonAndNodesReady() || !DeepDungeonUi.TryGetConfirmationPromptText(addon, out string prompt, out string _, plainText: true))
			{
				return new ExitUiObservation(ExitUiKind.Incomplete, (nint)addon, text, Detail: "SelectYesno:loading");
			}
            string text2 = ExitWindowText.Clean(prompt);
            AtkComponentButton* yesButton = ((AddonSelectYesno*)addon)->YesButton;
            ExitUiKind kind = _words.Prompt(text2);
            bool disabled = yesButton == null || !yesButton->IsEnabled ||
                yesButton->OwnerNode == null || !yesButton->OwnerNode->IsVisible();
            // Don't record unrelated confirmation text in diagnostic logs.
            string detail = $"SelectYesno:{kind}:length={text2.Length}:disabled={disabled}";
            return new ExitUiObservation(disabled ? ExitUiKind.Incomplete : kind, (nint)addon,
                kind == ExitUiKind.Unknown ? text + ":unknown" : text + ":" + text2, disabled, text2, detail);
        }
		if (!inDuty)
		{
			string[] blockingWindows = BlockingWindows;
			foreach (string text3 in blockingWindows)
			{
				if (DeepDungeonUi.TryGetAddon(text3, out var addon2))
				{
					return new ExitUiObservation(ExitUiKind.Unknown, (nint)addon2, $"{text3}:{addon2->Id}:{(nint)addon2:X}");
				}
			}
		}
		if (DeepDungeonUi.TryGetVisibleAddon("DeepDungeonResult", out var addon3))
		{
			string text4 = $"DeepDungeonResult:{addon3->Id}:{(nint)addon3:X}";
			if (!addon3->IsAddonAndNodesReady())
			{
				return new ExitUiObservation(ExitUiKind.Incomplete, (nint)addon3, text4, Detail: "DeepDungeonResult:loading");
			}
            return ReadResult(addon3, text4);
        }
		return new ExitUiObservation(ExitUiKind.None, 0, "none");
	}

    private unsafe ExitUiObservation ReadResult(AtkUnitBase* addon, string revision)
    {
        var titleNode = addon->UldManager.SearchNodeById(2);
        var titleText = titleNode == null ? null : titleNode->GetAsAtkTextNode();
        string title = titleText == null ? "" : ExitWindowText.Clean(titleText->NodeText.ExtractText());
        var node = addon->UldManager.SearchNodeById(25);
        var button = node == null ? null : node->GetAsAtkComponentButton();
        string label = button == null || button->ButtonTextNode == null ? "" :
            ExitWindowText.Clean(button->ButtonTextNode->NodeText.ExtractText());
        bool standard = _words.Result(title,label);
        if (!standard)
        {
            // Only consider visible nodes of DeepDungeonResult, never another addon.
            // Require one recognized title AND one matching enabled exit button.
            int count = addon->UldManager.NodeListCount;
            var nodes = addon->UldManager.NodeList;
            if (nodes == null || count is <= 0 or > 512)
                return new(ExitUiKind.Incomplete, (nint)addon, revision, Detail:"DeepDungeonResult:layout");
            int titles = 0, buttons = 0;
            for (int i=0; i<count; i++)
            {
                var n=nodes[i];
                if (n == null || !n->IsVisible()) continue;
                if (n->Type == NodeType.Text)
                {
                    var value = ExitWindowText.Clean(((AtkTextNode*)n)->NodeText.ExtractText());
                    if (_words.HasTitle(value)) { title=value; titles++; }
                }
                else if ((ushort)n->Type >= 1000)
                {
                    var candidate = n->GetAsAtkComponentButton();
                    if (candidate == null || candidate->ButtonTextNode == null) continue;
                    var value = ExitWindowText.Clean(candidate->ButtonTextNode->NodeText.ExtractText());
                    if (!_words.HasButton(value)) continue;
                    label=value; node=n; button=candidate; buttons++;
                }
            }
            if (!_words.UniqueResult(title,label,titles,buttons))
                return new(ExitUiKind.Unknown, (nint)addon, revision,
                    Detail:$"DeepDungeonResult:titles={titles}:buttons={buttons}:lengths={title.Length},{label.Length}");
        }
        bool disabled = node == null || node->NodeId == 0 || !node->IsVisible() || button == null ||
            !button->IsEnabled || addon->UldManager.SearchNodeById(node->NodeId) != node;
        uint id = node == null ? 0 : node->NodeId;
        return new(disabled ? ExitUiKind.Incomplete : ExitUiKind.Result, (nint)addon,
            $"{revision}:{title}:{label}:{id}", disabled, label,
            $"DeepDungeonResult:standard={standard}:disabled={disabled}:node={id}",id);
    }

	private static IGameObject? FindResultExit(RunContext context)
	{
		if (!context.TerminalRoomObserved || (context.TerminalRewardsRequired && !context.CanExitForSettlement)
            || !context.DutyCompletionObserved || !Potd200RewardPolicy.IsTerminal(context.Duty.DungeonId, context.Duty.Floor))
		{
			return null;
		}
		foreach (IGameObject gameObject in Service.GameObjects)
		{
			if (gameObject.ObjectKind == global::Dalamud.Game.ClientState.Objects.Enums.ObjectKind.EventObj && gameObject.BaseId == 2005809 && gameObject.IsTargetable)
			{
				return gameObject;
			}
		}
		return null;
	}

	private static IGameObject? FindNearestRestExit()
	{
		IPlayerCharacter localPlayer = Service.LocalPlayer;
		IGameObject gameObject = null;
		IGameObject gameObject2 = null;
		float num = float.MaxValue;
		float num2 = float.MaxValue;
		foreach (IGameObject gameObject3 in Service.GameObjects)
		{
			bool flag;
			switch (gameObject3.BaseId)
			{
			case 2006016u:
			case 2009523u:
			case 2013290u:
			case 2014757u:
				flag = true;
				break;
			default:
				flag = false;
				break;
			}
			if (!flag)
			{
				continue;
			}
			if (localPlayer == null)
			{
				if (gameObject3.IsTargetable)
				{
					return gameObject3;
				}
				if (gameObject2 == null)
				{
					gameObject2 = gameObject3;
				}
				continue;
			}
			float num3 = Vector3.DistanceSquared(localPlayer.Position, gameObject3.Position);
			if (gameObject3.IsTargetable && num3 < num)
			{
				gameObject = gameObject3;
				num = num3;
			}
			if (num3 < num2)
			{
				gameObject2 = gameObject3;
				num2 = num3;
			}
		}
		return gameObject ?? gameObject2;
	}

	private bool IsAtEntrance()
	{
		if (_entranceNpcBaseId != 0)
		{
			return NpcInteractionGuard.FindByBaseId(_entranceNpcBaseId)?.IsTargetable ?? false;
		}
		DungeonData[] all = DungeonCatalog.All;
		foreach (DungeonData dungeonData in all)
		{
			if (dungeonData.NpcDataId != 0)
			{
				IGameObject gameObject = NpcInteractionGuard.FindByBaseId(dungeonData.NpcDataId);
				if (gameObject != null && gameObject.IsTargetable)
				{
					return true;
				}
			}
		}
		return false;
	}

	private void SetStatus(string status)
	{
		if (_context != null)
		{
			_context.StatusLine = status;
		}
		if (!(status == _status))
		{
			_status = status;
			Service.Log.Info("[DungeonExit] " + status);
		}
	}

	public void Dispose()
	{
		_approach.Dispose();
		_navigation?.Cancel();
		_context = null;
	}
}
