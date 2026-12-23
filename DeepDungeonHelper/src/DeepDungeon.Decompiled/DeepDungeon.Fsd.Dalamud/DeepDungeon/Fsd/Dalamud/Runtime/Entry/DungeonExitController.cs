// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-22.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;
using System.Collections.Generic;
using System.Numerics;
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
	private readonly record struct ExitUiObservation(ExitUiKind Kind, nint Address, string Revision, bool ConfirmDisabled = false, string? Prompt = null);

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

	private string _dutyPrompt = "";

	private string _resultTitle = "";

	private string _resultExit = "";

	private string _status = "";

	private readonly HashSet<string> _restPrompts = new HashSet<string>(StringComparer.Ordinal);

	private CompletedDutyExitGuard _guard = new();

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
		_dutyPrompt = PtEntryText.Normalize(Service.DataManager.GetExcelSheet<Addon>().GetRow(2545u).Text.ExtractText());
		_restPrompts.Clear();
		ExcelSheet<Warp> excelSheet = Service.DataManager.GetExcelSheet<Warp>();
		uint[] restWarpRowIds = RestWarpRowIds;
		foreach (uint rowId in restWarpRowIds)
		{
			string text = PtEntryText.Normalize(excelSheet.GetRow(rowId).Question.ExtractText());
			if (text.Length > 0)
			{
				_restPrompts.Add(text);
			}
		}
		_resultTitle = PtEntryText.Normalize(Service.DataManager.GetExcelSheet<Addon>().GetRow(10438u).Text.ExtractText());
		_resultExit = PtEntryText.Normalize(Service.DataManager.GetExcelSheet<Addon>().GetRow(10444u).Text.ExtractText());
		SetStatus("等待目前副本与出口 UI。");
	}

	public unsafe ExitOutcome Update()
	{
		RunContext context = _context;
		if (context == null || Outcome == ExitOutcome.Completed)
		{
			_approach.Reset();
			return Outcome;
		}
		if (DutyState.IsClientTransitioning || context.Duty.IsTransitioning || context.Duty.StateReadFailed)
		{
			_approach.Reset();
			_guard.Pause();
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
						action = text2, attempts = _guard.Count(exitAction), pending = _dispatch.Pending?.Action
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
		if (exitUiObservation2.Revision != exitUiObservation.Revision || exitUiObservation2.Kind != exitUiObservation.Kind || exitUiObservation2.ConfirmDisabled)
		{
			return Outcome;
		}
		if (guarded)
		{
			if (Service.Condition[ConditionFlag.InCombat] || DutyState.IsClientTransitioning || context.Duty.IsTransitioning)
			{
				_guard.Pause();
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
			AtkResNode* ptr2 = address->UldManager.SearchNodeById(25u);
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
			floor = context.Duty.Floor
		});
		return Outcome;
	}

	private unsafe ExitUiObservation ReadUi(bool inDuty)
	{
		if (DeepDungeonUi.TryGetAddon("SelectYesno", out var addon))
		{
			string text = $"SelectYesno:{addon->Id}:{(nint)addon:X}";
			if (!addon->IsAddonAndNodesReady() || !DeepDungeonUi.TryGetConfirmationPromptText(addon, out string prompt, out string _))
			{
				return new ExitUiObservation(ExitUiKind.Incomplete, (nint)addon, text);
			}
			string text2 = PtEntryText.Normalize(prompt);
			AtkComponentButton* yesButton = ((AddonSelectYesno*)addon)->YesButton;
			ExitUiKind exitUiKind;
			if (text2.Length > 0 && text2 == _dutyPrompt)
			{
				exitUiKind = ExitUiKind.DutyConfirmation;
			}
			else
			{
				exitUiKind = ((text2.Length > 0 && _restPrompts.Contains(text2)) ? ExitUiKind.RestConfirmation : ExitUiKind.Unknown);
			}
			bool flag = yesButton != null && !yesButton->IsEnabled && exitUiKind != ExitUiKind.Unknown;
			return new ExitUiObservation(((yesButton == null) | flag) ? ExitUiKind.Incomplete : exitUiKind, (nint)addon, text + ":" + text2, flag, text2);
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
		if (DeepDungeonUi.TryGetAddon("DeepDungeonResult", out var addon3))
		{
			string text4 = $"DeepDungeonResult:{addon3->Id}:{(nint)addon3:X}";
			if (!addon3->IsAddonAndNodesReady())
			{
				return new ExitUiObservation(ExitUiKind.Incomplete, (nint)addon3, text4);
			}
			AtkResNode* ptr = addon3->UldManager.SearchNodeById(2u);
			AtkTextNode* ptr2 = ((ptr == null) ? null : ptr->GetAsAtkTextNode());
			AtkResNode* ptr3 = addon3->UldManager.SearchNodeById(25u);
			AtkComponentButton* ptr4 = ((ptr3 == null) ? null : ptr3->GetAsAtkComponentButton());
			if (ptr2 == null || ptr4 == null || ptr4->ButtonTextNode == null)
			{
				return new ExitUiObservation(ExitUiKind.Incomplete, (nint)addon3, text4);
			}
			string text5 = PtEntryText.Normalize(ptr2->NodeText.ExtractText());
			string text6 = PtEntryText.Normalize(ptr4->ButtonTextNode->NodeText.ExtractText());
			bool flag2 = _resultTitle.Length > 0 && text5 == _resultTitle && text6 == _resultExit;
			bool flag3 = flag2 && !ptr4->IsEnabled;
			return new ExitUiObservation(flag3 ? ExitUiKind.Incomplete : (flag2 ? ExitUiKind.Result : ExitUiKind.Unknown), (nint)addon3, text4 + ":" + text5 + ":" + text6, flag3, text6);
		}
		return new ExitUiObservation(ExitUiKind.None, 0, "none");
	}

	private static IGameObject? FindResultExit(RunContext context)
	{
		if (!context.TerminalRoomObserved || context.TerminalRewardsRequired || !context.DutyCompletionObserved || !Potd200RewardPolicy.IsTerminal(context.Duty.DungeonId, context.Duty.Floor))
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
