using System;
using System.Collections.Generic;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Component.GUI;
using OmenTools.Extensions;
using OmenTools.Interop.Game.Helpers;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Entry;

internal sealed class EntranceWindowCleanup
{
	private static readonly string[] Windows = new string[7] { "ContextIconMenu", "SelectYesno", "SelectString", "Talk", "EventTalk", "DeepDungeonSaveData", "DeepDungeonMenu" };

	private bool _complete;

	private long _nextRead;

	private (string Name, nint Address, ushort Id) _closing;

	private long _closeSentAt;

	public unsafe bool Ready(RunContext context)
	{
		if (_complete)
		{
			return true;
		}
		long tickCount = Environment.TickCount64;
		if (tickCount < _nextRead || DutyState.IsClientTransitioning || context.Duty.IsTransitioning || context.Duty.IsInDuty)
		{
			return false;
		}
		_nextRead = tickCount + 150;
		if (EntryUiReader.QueuePending(ContentsFinder.Instance()) || Visible("ContentsFinderConfirm") != null)
		{
			context.StatusLine = "已有任务申请，等待入场。";
			return false;
		}
		string[] windows = Windows;
		foreach (string text in windows)
		{
			AtkUnitBase* ptr = Visible(text);
			if (ptr == null)
			{
				continue;
			}
			(string, nint, ushort) tuple = (text, (nint)ptr, ptr->Id);
			if (!ptr->IsAddonAndNodesReady())
			{
				return false;
			}
			var (text2, num, num2) = tuple;
			var (text3, num3, num4) = _closing;
			if (text2 == text3 && num == num3 && num2 == num4 && tickCount - _closeSentAt < InteractionTiming.GetRetryMilliseconds())
			{
				return false;
			}
			if (!IsEntranceWindow(text, ptr))
			{
				context.StatusLine = "等待其他对话结束：" + text + "。";
				return false;
			}
			switch (text)
			{
			case "SelectYesno":
				if (!DeepDungeonUi.Fire(ptr, 1))
				{
					_nextRead = tickCount + InteractionTiming.GetRetryMilliseconds();
					return false;
				}
				break;
			case "SelectString":
			case "ContextIconMenu":
				ptr->FireCloseCallback();
				break;
			default:
				if (!ptr->Close(fireCallback: true))
				{
					_nextRead = tickCount + InteractionTiming.GetRetryMilliseconds();
					return false;
				}
				break;
			}
			_closing = tuple;
			_closeSentAt = tickCount;
			context.StatusLine = "等待入口视窗关闭：" + text + "。";
			return false;
		}
		_complete = true;
		return true;
	}

	private unsafe static bool IsEntranceWindow(string name, AtkUnitBase* addon)
	{
		if (name == "DeepDungeonSaveData" || name == "DeepDungeonMenu")
		{
			return true;
		}
		if (IsParent(addon, Visible("DeepDungeonSaveData")) || IsParent(addon, Visible("DeepDungeonMenu")))
		{
			return true;
		}
		if (name == "SelectYesno" && DeepDungeonUi.IsDeleteSaveConfirmationPrompt(addon, out string error))
		{
			return true;
		}
		IReadOnlyList<PtEntryText> supported;
		try { supported = PtEntryText.AllSupported; }
		catch (Exception ex)
		{
			try { Service.Log?.Warning("[EntryCleanup] supported entrance text unavailable: " + ex.Message); } catch { }
			return false;
		}
		foreach (PtEntryText item in supported)
		{
			if (name == "SelectYesno" && DeepDungeonUi.TryGetConfirmationPromptText(addon, out string prompt, out error) && (PtEntryText.Normalize(prompt) == item["ENTER_FIXED_Q"] || PtEntryText.Normalize(prompt) == item["ENTER_SOLO"]))
			{
				return true;
			}
			for (int i = 0; i < addon->AtkValuesCount; i++)
			{
				string text = EntryUiReader.StringAt(addon, i);
				if (name == "SelectString" && (text == item["ENTER_MENU_TITLE"] || text == item["ENTER_WHICH_Q"]))
				{
					return true;
				}
				if ((name == "Talk" || name == "EventTalk") && text == item.NpcName)
				{
					return true;
				}
			}
		}
		return false;
	}

	private unsafe static bool IsParent(AtkUnitBase* child, AtkUnitBase* parent)
	{
		if (parent != null && parent->Id != 0)
		{
			if (child->ParentId != parent->Id)
			{
				return AtkUnitBaseCompat.BlockedParentId(child) == parent->Id;
			}
			return true;
		}
		return false;
	}

	private unsafe static AtkUnitBase* Visible(string name)
	{
		if (!AddonHelper.TryGetByName<AtkUnitBase>(name, out AtkUnitBase* addonPtr) || !addonPtr->IsVisible)
		{
			return null;
		}
		return addonPtr;
	}
}
