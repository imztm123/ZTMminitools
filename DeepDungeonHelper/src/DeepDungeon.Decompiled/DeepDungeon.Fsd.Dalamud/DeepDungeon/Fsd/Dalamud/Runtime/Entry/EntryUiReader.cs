using System;
using System.Collections.Generic;
using System.Linq;
using Dalamud.Game.ClientState.Conditions;
using Dalamud.Utility;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using FFXIVClientStructs.FFXIV.Client.Enums;
using FFXIVClientStructs.FFXIV.Client.Game.UI;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using InteropGenerator.Runtime;
using OmenTools.Extensions;
using OmenTools.Interop.Game.Helpers;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Entry;

internal static class EntryUiReader
{
	private static readonly string[] Priority = new string[7] { "SelectYesno", "ContentsFinderConfirm", "SelectString", "Talk", "EventTalk", "DeepDungeonSaveData", "DeepDungeonMenu" };

    // Even a partially loaded addon is evidence to stop an approach.
    internal static unsafe bool HasWindowOrQueue()
    {
        if (QueuePending(ContentsFinder.Instance()) || DeepDungeonUi.IsAddonVisible("ContextIconMenu")) return true;
        foreach (var name in Priority)
            if (TryGetActiveAddon(name, out _)) return true;
        return false;
    }

	internal unsafe static bool QueuePending(ContentsFinder* finder)
	{
		bool flag = Service.Condition[ConditionFlag.WaitingForDuty] || Service.Condition[ConditionFlag.WaitingForDutyFinder];
		if (!flag)
		{
			bool flag2 = finder != null;
			if (flag2)
			{
				ContentsFinderQueueState queueState = finder->QueueInfo.QueueState;
				bool flag3 = queueState - 1 <= ContentsFinderQueueState.Ready;
				flag2 = flag3;
			}
			flag = flag2;
		}
		return flag;
	}

	public unsafe static EntryUiObservation Read(PtEntryText text, int floor, int allowedEntrances=0)
	{
		ContentsFinder* ptr = ContentsFinder.Instance();
		ContentsFinderQueueState? queueState = ((ptr == null) ? ((ContentsFinderQueueState?)null) : new ContentsFinderQueueState?(ptr->QueueInfo.QueueState));
		bool pending = QueuePending(ptr);
		bool queueMatches = false;
        int chosen=0;
		if (ptr != null)
		{
			ContentsFinderQueueInfo* ptr2 = &ptr->QueueInfo;
			if (allowedEntrances!=0 && pending)
            {
                foreach(int candidate in SpeedLevelingPolicy.GetEntryFloors(text.DungeonId))
                {
                    if ((HoardBand.Bit(candidate)&allowedEntrances)==0) continue;
                    bool match=queueState==ContentsFinderQueueState.Ready
                        ? QueueInfoCompat.PoppedMatches(ptr2,text,candidate)
                        : QueueInfoCompat.QueuedMatches(ptr2,text,candidate);
                    if (!match) continue;
                    if (chosen!=0) return new EntryUiObservation(EntryUiKind.Incomplete,"",0,0,"queue-ambiguous");
                    chosen=candidate;
                }
                if(chosen!=0) floor=chosen;
            }
			queueMatches = QueueInfoCompat.PoppedMatches(ptr2, text, floor);
			if (!queueMatches & pending)
			{
				queueMatches = QueueInfoCompat.QueuedMatches(ptr2, text, floor);
			}
		}
		string[] priority = Priority;
		foreach (string name in priority)
		{
			if (!TryGetActiveAddon(name, out var addon))
			{
				continue;
			}
			if (!addon->IsAddonAndNodesReady())
			{
				return Result(EntryUiKind.Incomplete, "not-ready");
			}
			string[] array = SaveEventCompat.Strict && name=="DeepDungeonSaveData" ? Array.Empty<string>() : ReadStrings(addon);
			string text2 = string.Join("|", array);
			EntryUiKind entryUiKind = EntryUiKind.Unknown;
			bool flag = false;
			int num = -1;
			IReadOnlyList<SaveSlotSnapshot> rows = null;
			string why = text2;
			string error = name;
			AtkComponentList* list;
			switch (error)
			{
			case "SelectYesno":
			{
				if (DeepDungeonUi.TryGetConfirmationPromptText(addon, out string prompt, out error))
				{
					text2 = PtEntryText.Normalize(prompt);
					if (text2 == text["ENTER_FIXED_Q"])
					{
						entryUiKind = EntryUiKind.FixedPartyConfirmation;
					}
					else
					{
						entryUiKind = ((text2 == text["ENTER_SOLO"]) ? EntryUiKind.SoloConfirmation : EntryUiKind.Unknown);
					}
					AtkComponentButton* yesButton = ((AddonSelectYesno*)addon)->YesButton;
					text2 += $"|yes={(nint)yesButton:X}";
					flag = yesButton != null && !yesButton->IsEnabled && entryUiKind != EntryUiKind.Unknown;
					if (yesButton == null || !addon->IsReady)
					{
						entryUiKind = EntryUiKind.Incomplete;
					}
				}
				break;
			}
			case "SelectString":
			{
				if (!IsOnlySelectString(addon))
				{
					entryUiKind = EntryUiKind.Incomplete;
					why = "menu-not-exclusive-or-ready";
					break;
				}
				if (!TryReadMenu(addon, out string[] labels2, out list))
				{
					why = "list-not-ready";
					entryUiKind = EntryUiKind.Incomplete;
					break;
				}
				text2 = $"{text2}|list={(nint)list:X}|choices=" + string.Join("|", labels2);
				if (array.Contains(text["ENTER_MENU_TITLE"]) && labels2.Contains(text["ENTER_MENU_FIXED"]) && labels2.Contains(text["ENTER_MENU_MATCHING"]) && labels2.Contains(text["ENTER_MENU_BACK"]))
				{
					num = EntryMenuChoice.FindUnique(labels2, text["ENTER_MENU_FIXED"]);
					if (num >= 0)
					{
						entryUiKind = EntryUiKind.PartyChoice;
					}
				}
				else if (array.Contains(text["ENTER_WHICH_Q"]) && labels2.All(text.IsKnownFloorLabel) && text.SupportsStartFloor(floor))
				{
					if (allowedEntrances!=0 && !pending)
                    {
                        int available=0;
                        foreach(int candidate in SpeedLevelingPolicy.GetEntryFloors(text.DungeonId))
                        {
                            if ((allowedEntrances&HoardBand.Bit(candidate))==0 || !text.SupportsStartFloor(candidate)) continue;
                            string label=text.FloorLabel(candidate);
                            if (!labels2.Contains(label)) continue;
                            int index=EntryMenuChoice.FindUnique(labels2,label);
                            if (index<0) return Result(EntryUiKind.Incomplete,"floor-duplicate");
                            if(list->GetItemDisabledState(index)) continue;
                            if(!ReadyChoice(addon,list,labels2.Length,index,out var reason))
                                return Result(EntryUiKind.Incomplete,reason);
                            available|=HoardBand.Bit(candidate);
                        }
                        chosen=HoardBand.Pick(allowedEntrances,available);
                        if(chosen==0) return Result(EntryUiKind.Incomplete,"floor-unavailable");
                        floor=chosen;
                        text2+="|enabled="+available;
                    }
                    string expected = text.FloorLabel(floor);
					num = EntryMenuChoice.FindUnique(labels2, expected);
					if (num >= 0)
					{
						entryUiKind = EntryUiKind.FloorChoice;
					}
					else
					{
						why = "指定起始层选项不存在或不唯一。";
					}
				}
				if (num >= 0 && !ReadyChoice(addon, list, labels2.Length, num, out why))
				{
					entryUiKind = EntryUiKind.Incomplete;
				}
				break;
			}
			case "Talk":
			case "EventTalk":
				if (text.MatchesSoloExplanation(array))
				{
					entryUiKind = EntryUiKind.SoloExplanation;
				}
				break;
			case "ContentsFinderConfirm":
			{
				AddonContentsFinderConfirm* ptr3 = (AddonContentsFinderConfirm*)addon;
				string text3 = ((ptr3->AtkTextNode230 == null) ? "" : ptr3->AtkTextNode230->NodeText.ExtractText());
				text2 = text2 + "|" + PtEntryText.Normalize(text3);
				if (text.MatchesDutyTitle(text3, floor) & queueMatches)
				{
					entryUiKind = ((ptr3->CommenceButton == null) ? EntryUiKind.Incomplete : EntryUiKind.DutyConfirmation);
					flag = ptr3->CommenceButton != null && !ptr3->CommenceButton->IsEnabled;
					if (!flag && queueState != ContentsFinderQueueState.Ready)
					{
						entryUiKind = EntryUiKind.Incomplete;
					}
				}
				break;
			}
			case "DeepDungeonSaveData":
				if (SaveEventCompat.Strict || IsReadList(addon, text))
				{
					if (DeepDungeonUi.TryReadSaveSlots(out IReadOnlyList<SaveSlotSnapshot> slots, out string error2,text.DungeonId,false))
					{
						entryUiKind = EntryUiKind.ReadSaves;
						rows = slots;
						text2 = text2 + "|" + string.Join(";", slots);
					}
					else
					{
						entryUiKind = EntryUiKind.Incomplete;
						why = error2;
					}
				}
				break;
			case "DeepDungeonMenu":
			{
				if (IntAt(addon, 3) == text.DungeonId && TryReadMenu(addon, out string[] labels, out list))
				{
					text2 = text2 + "|choices=" + string.Join("|", labels);
					num = EntryMenuChoice.FindUnique(labels, text["START_MENU_ENTER"]);
					if (num >= 0)
					{
						entryUiKind = EntryUiKind.EntranceMenu;
					}
				}
				break;
			}
			}
			return Result(entryUiKind, text2, num, rows, why, flag);
			unsafe EntryUiObservation Result(EntryUiKind k, string key, int index = -1, IReadOnlyList<SaveSlotSnapshot>? slots2 = null, string detail = "", bool disabled = false)
			{
				return new EntryUiObservation(disabled ? EntryUiKind.Incomplete : k, name, (nint)addon, addon->Id, $"{name}:{(nint)addon:X}:{addon->Id}:{k}:{key}", index, slots2, detail, pending, queueMatches, disabled, queueState) { ChosenFloor=chosen };
			}
		}
		return new EntryUiObservation(EntryUiKind.None, "", 0, 0, "none", -1, null, "", pending, queueMatches, ConfirmDisabled: false, queueState) { ChosenFloor=chosen };
	}

	public unsafe static bool IsReadList(AtkUnitBase* addon, PtEntryText text)
	{
		if (addon != null && addon->IsAddonAndNodesReady() && IntAt(addon, 11) == text.DungeonId)
		{
			return StringAt(addon, 10) == text.ReadSaveTitle;
		}
		return false;
	}

	internal unsafe static bool TryGetActiveAddon(string name, out AtkUnitBase* addon)
	{
		if (name == "SelectString")
		{
			for (int num = 5; num >= 1; num--)
			{
				nint address = Service.GameGui.GetAddonByName(name, num).Address;
				if (address != IntPtr.Zero)
				{
					addon = (AtkUnitBase*)address;
					if (addon->IsVisible)
					{
						return true;
					}
				}
			}
			addon = null;
			return false;
		}
		if (AddonHelper.TryGetByName<AtkUnitBase>(name, out addon))
		{
			return addon->IsVisible;
		}
		return false;
	}

	public unsafe static bool TryReadMenu(AtkUnitBase* addon, out string[] labels, out AtkComponentList* list)
	{
		labels = Array.Empty<string>();
		list = null;
		if (addon == null || !addon->IsAddonAndNodesReady() || addon->UldManager.NodeList == null)
		{
			return false;
		}
		for (int i = 0; i < addon->UldManager.NodeListCount; i++)
		{
			AtkResNode* ptr = addon->UldManager.NodeList[i];
			if (ptr == null)
			{
				continue;
			}
			AtkComponentList* asAtkComponentList = ptr->GetAsAtkComponentList();
			if (asAtkComponentList != null)
			{
				if (list != null)
				{
					return false;
				}
				list = asAtkComponentList;
			}
		}
		if (list == null || list->IsUpdatePending)
		{
			return false;
		}
		int itemCount = list->GetItemCount();
		if (itemCount < 1 || itemCount > 64)
		{
			return false;
		}
		labels = new string[itemCount];
		for (int j = 0; j < itemCount; j++)
		{
			CStringPointer itemLabel = list->GetItemLabel(j);
			if (!itemLabel.HasValue)
			{
				return false;
			}
			labels[j] = PtEntryText.Normalize(itemLabel.ExtractText());
			if (labels[j].Length == 0)
			{
				return false;
			}
		}
		return true;
	}

	public unsafe static bool ActivateChoice(AtkUnitBase* addon, string expected)
	{
		if (!TryReadMenu(addon, out string[] labels, out AtkComponentList* list))
		{
			return false;
		}
		int num = EntryMenuChoice.FindUnique(labels, expected);
		if (num < 0 || list->GetItemDisabledState(num))
		{
			return false;
		}
		list->DispatchItemEvent(num, AtkEventType.ListItemClick);
		return true;
	}

	// Entry only. The generic reader is also used by the vendor and save cleanup.
	private static unsafe bool IsOnlySelectString(AtkUnitBase* expected)
	{
		if (expected == null || !expected->IsReady || !expected->IsVisible) return false;
		bool found = false;
		for (int i = 1; i <= 5; i++)
		{
			var current = (AtkUnitBase*)Service.GameGui.GetAddonByName("SelectString", i).Address;
			if (current == null || !current->IsVisible) continue;
			if (current != expected) return false;
			found = true;
		}
		return found;
	}

	private static unsafe bool ReadyChoice(AtkUnitBase* addon, AtkComponentList* list,
		int count, int choice, out string reason)
	{
		reason = "list-not-ready";
		if (list == null || list->IsUpdatePending || choice < 0 || choice >= count) return false;
		var popup = &((AddonSelectString*)addon)->PopupMenu.PopupMenu;
		if (popup->List != list || popup->EntryCount != count)
		{
			reason = "popup-changing";
			return false;
		}
		if (list->GetItemDisabledState(choice) || list->GetItemRenderer(choice) == null)
		{
			reason = "item-unavailable";
			return false;
		}
		reason = "";
		return true;
	}

	internal static unsafe bool ActivateSelectStringChoice(EntryUiObservation current, string expected)
	{
		if (current.Addon != "SelectString" || current.Kind is not (EntryUiKind.PartyChoice or EntryUiKind.FloorChoice)
			|| !TryGetActiveAddon("SelectString", out var addon) || (nint)addon != current.Address ||
			addon->Id != current.AddonId || !IsOnlySelectString(addon) ||
			!TryReadMenu(addon, out var labels, out var list)) return false;
		int index = EntryMenuChoice.FindUnique(labels, expected);
		if (index != current.Choice || !ReadyChoice(addon, list, labels.Length, index, out _)) return false;

		// Use the list's own click event, as for DeepDungeonMenu. Do not fire a
		// second callback or touch the addon after its handler may have closed it.
		list->DispatchItemEvent(index, AtkEventType.ListItemClick);
		return true;
	}

	public unsafe static string StringAt(AtkUnitBase* addon, int index)
	{
		if (addon == null || addon->AtkValues == null || index < 0 || index >= addon->AtkValuesCount)
		{
			return "";
		}
		ref AtkValue reference = ref addon->AtkValues[index];
		AtkValueType type = reference.Type;
			if ((type != AtkValueType.String && type != AtkValueType.ManagedString) || !reference.String.HasValue)
		{
			return "";
		}
		return PtEntryText.Normalize(reference.String.ExtractText());
	}

	public unsafe static int? IntAt(AtkUnitBase* addon, int index)
	{
		if (addon == null || addon->AtkValues == null || index < 0 || index >= addon->AtkValuesCount)
		{
			return null;
		}
		ref AtkValue reference = ref addon->AtkValues[index];
		AtkValueType type = reference.Type;
		if (type != AtkValueType.Int && type != AtkValueType.UInt)
		{
			return null;
		}
		return reference.Int;
	}

	private unsafe static string[] ReadStrings(AtkUnitBase* addon)
	{
		List<string> list = new List<string>();
		for (int i = 0; i < Math.Min((int)addon->AtkValuesCount, 96); i++)
		{
			string text = StringAt(addon, i);
			if (text.Length > 0)
			{
				list.Add(text);
			}
		}
		return list.ToArray();
	}
}
