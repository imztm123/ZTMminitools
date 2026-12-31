using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Dalamud.Utility;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;
using FFXIVClientStructs.FFXIV.Client.UI;
using FFXIVClientStructs.FFXIV.Client.UI.Agent;
using FFXIVClientStructs.FFXIV.Component.GUI;
using Lumina.Excel;
using Lumina.Excel.Sheets;
using OmenTools.Extensions;
using OmenTools.Interop.Game.Helpers;
using OmenTools.Interop.Game.Models;

namespace DeepDungeon.Fsd.Dalamud.GameState;

public sealed class DeepDungeonUi
{
	private const uint DeleteSavePromptAddonRowId = 10412u;

	private const uint AbandonDutyPromptAddonRowId = 2545u;

	private static bool _reportedMissingSaveLabels;

	private static string _lastSaveReadSnapshot = string.Empty;

	private static DateTime _lastSaveReadDiagnosticAt;

	public static bool PromptTextEquals(string expected, string actual)
	{
		if (!string.IsNullOrWhiteSpace(expected))
		{
			return string.Equals(string.Concat(expected.Where((char c) => !char.IsWhiteSpace(c))), string.Concat(actual.Where((char c) => !char.IsWhiteSpace(c))), StringComparison.Ordinal);
		}
		return false;
	}

	public unsafe static bool IsSaveListForDeletion(AtkUnitBase* addon)
	{
		if (addon == null || addon->AtkValues == null || addon->AtkValuesCount <= 10)
		{
			return false;
		}
		AtkValue atkValue = addon->AtkValues[10];
		AtkValueType type = atkValue.Type;
		if (type != AtkValueType.String && type != AtkValueType.ManagedString)
		{
			return false;
		}
		return PromptTextEquals(Service.DataManager.GetExcelSheet<Addon>()?.GetRowOrDefault(10464u)?.Text.ExtractText() ?? string.Empty, atkValue.String.ExtractText());
	}

	public static bool EnterDeepDungeonViaAgent()
	{
		try
		{
			return TryChooseEntryMenu("START_MENU_ENTER");
		}
		catch
		{
			return false;
		}
	}

	public static bool OpenDeleteSaveViaAgent() => OpenDeleteSaveViaAgent(0);

    internal static bool OpenDeleteSaveViaAgent(uint expected)
	{
		try
		{
			return TryChooseEntryMenu("START_MENU_RESET",expected);
		}
		catch
		{
			return false;
		}
	}

	private unsafe static bool TryChooseEntryMenu(string textKey,uint expected=0)
	{
		if (!TryGetAddon("DeepDungeonMenu", out var addon))
		{
			return false;
		}
		int? num = EntryUiReader.IntAt(addon, 3);
		if (!num.HasValue || num.GetValueOrDefault() <= 0 || SaveEventCompat.Strict && expected!=0 && num.Value!=expected || !PtEntryText.TryForDungeon((uint)num.Value, out PtEntryText text))
		{
			return false;
		}
		return EntryUiReader.ActivateChoice(addon, text[textKey]);
	}

	public static bool ClickSaveSlotForEntry(int slotIndex, SaveSlotSnapshot? expected = null)
        => !SaveEventCompat.Strict && ClickSaveSlotForEntry(slotIndex,expected,0,null,out _);

    internal unsafe static bool ClickSaveSlotForEntry(int slotIndex, SaveSlotSnapshot? expected,
        uint dungeon, IReadOnlyList<SaveSlotSnapshot> snapshot, out bool uncertain)
	{
		uncertain = false;
		try
		{
			if (slotIndex < 0 || !TryReadSaveSlots(out IReadOnlyList<SaveSlotSnapshot> slots, out _,dungeon,false) ||
                SaveEventCompat.Strict && (dungeon==0 || expected==null || snapshot==null || !slots.SequenceEqual(snapshot)) ||
                !slots.Any(slot => slot.Index==slotIndex && slot.Enterable && (!expected.HasValue || slot==expected.Value)))
			{
				return false;
			}
			int num = slotIndex;
			// An exception after entering the native agent is not proof that the input was rejected.
			uncertain = true;
			bool sent = SaveEventCompat.Submit(num, 0);
			uncertain = false;
			if (!sent) return false;
			try
			{
				Service.Log.Info($"[DeepDungeonUi] ClickSaveSlotForEntry via Agent: slot={num}, mode=0");
			}
			catch
			{
			}
			return true;
		}
		catch
		{
			return false;
		}
	}

	public static bool ClickSaveSlotForDelete(int slotIndex)
        => !SaveEventCompat.Strict && ClickSaveSlotForDelete(slotIndex,0,Array.Empty<SaveSlotSnapshot>(),null);

    internal unsafe static bool ClickSaveSlotForDelete(int slotIndex, uint dungeon, IReadOnlyList<SaveSlotSnapshot> snapshot,
        CreatedSaveProof proof)
	{
		try
		{
			if (slotIndex < 0 || !TryReadSaveSlots(out IReadOnlyList<SaveSlotSnapshot> slots, out _,dungeon,true) ||
                (SaveEventCompat.Strict || proof?.Directed==true) && (proof==null || !proof.CanSelect(dungeon,slotIndex,slots) || !slots.SequenceEqual(snapshot)) ||
                !slots.Any(slot=>slot.Index==slotIndex))
			{
				return false;
			}
			int num = slotIndex;
			if (!SaveEventCompat.Submit(num, 1)) return false;
			try
			{
				Service.Log.Info($"[DeepDungeonUi] ClickSaveSlotForDelete via Agent: slot={num}, mode=1");
			}
			catch
			{
			}
			return true;
		}
		catch
		{
			return false;
		}
	}

	public unsafe static bool ClickCommenceButton()
	{
		try
		{
			if (!AddonHelper.TryGetByName("ContentsFinderConfirm", out AddonContentsFinderConfirm* addonPtr) || !addonPtr->AtkUnitBase.IsAddonAndNodesReady())
			{
				return false;
			}
			if (addonPtr->CommenceButton == null)
			{
				return false;
			}
			addonPtr->CommenceButton->Click();
			return true;
		}
		catch
		{
			return false;
		}
	}

	public unsafe static bool TryGetAddon(string name, out AtkUnitBase* addon)
	{
		addon = null;
		try
		{
			if (AddonHelper.TryGetByName<AtkUnitBase>(name, out AtkUnitBase* addonPtr) && addonPtr->IsAddonAndNodesReady())
			{
				addon = addonPtr;
				return true;
			}
		}
		catch
		{
		}
		return false;
	}

	public unsafe static bool TryGetVisibleAddon(string name, out AtkUnitBase* addon)
	{
		addon = null;
		try
		{
			if (AddonHelper.TryGetByName<AtkUnitBase>(name, out AtkUnitBase* addonPtr) && addonPtr->IsVisible)
			{
				addon = addonPtr;
				return true;
			}
		}
		catch
		{
		}
		return false;
	}

	public unsafe static bool IsAddonOpen(string name)
	{
		AtkUnitBase* addon;
		return TryGetAddon(name, out addon);
	}

	public unsafe static bool IsAddonVisible(string name)
	{
		AtkUnitBase* addon;
		return TryGetVisibleAddon(name, out addon);
	}

	public unsafe static bool TryGetSelectYesNo(out AtkUnitBase* addon)
	{
		addon = null;
		try
		{
			if (TryGetAddon("SelectYesno", out var addon2) && addon2->IsAddonAndNodesReady())
			{
				addon = addon2;
				return true;
			}
		}
		catch
		{
		}
		return false;
	}

	public unsafe static bool TryGetSelectString(out AtkUnitBase* addon)
	{
		addon = null;
		try
		{
			if (TryGetAddon("SelectString", out var addon2) && addon2->IsAddonAndNodesReady())
			{
				addon = addon2;
				return true;
			}
		}
		catch
		{
		}
		return false;
	}

	public unsafe static bool TryGetTalk(out AtkUnitBase* addon)
	{
		addon = null;
		try
		{
			if (TryGetAddon("Talk", out var addon2) && addon2->IsAddonAndNodesReady())
			{
				addon = addon2;
				return true;
			}
			if (TryGetAddon("EventTalk", out var addon3) && addon3->IsAddonAndNodesReady())
			{
				addon = addon3;
				return true;
			}
		}
		catch
		{
		}
		return false;
	}

	public unsafe static bool Fire(AtkUnitBase* addon, params object[] args)
	{
		try
		{
			if (addon == null)
			{
				return false;
			}
#if DDH_GLOBAL
			AtkUnitBaseExtension.Callback(ref *addon, args);
#else
			using AtkValueArray atkValueArray = new AtkValueArray(args);
			addon->FireCallback((uint)atkValueArray.Length, atkValueArray.Pointer, close: true);
#endif
			return true;
		}
		catch
		{
			return false;
		}
	}

	public unsafe static bool TryCloseAddon(string name)
	{
		try
		{
			if (TryGetAddon(name, out var addon))
			{
				addon->Close(fireCallback: true);
				return true;
			}
		}
		catch
		{
		}
		return false;
	}

	public unsafe static bool IsDeleteSaveConfirmationPrompt(AtkUnitBase* addon, out string error)
	{
		return IsConfirmationPromptForAddonRow(addon, 10412u, "delete", out error);
	}

	public unsafe static bool IsAbandonDutyConfirmationPrompt(AtkUnitBase* addon, out string error)
	{
		return IsConfirmationPromptForAddonRow(addon, 2545u, "abandon duty", out error);
	}

	public unsafe static bool TryGetConfirmationPromptText(AtkUnitBase* addon, out string prompt, out string error, bool plainText = false)
	{
		prompt = string.Empty;
		error = string.Empty;
		try
		{
			if (addon == null || !addon->IsAddonAndNodesReady())
			{
				error = "confirmation is not ready";
				return false;
			}
			AtkTextNode* promptText = ((AddonSelectYesno*)addon)->PromptText;
			if (promptText == null)
			{
				error = "confirmation prompt node is unavailable";
				return false;
			}
			prompt = plainText ? promptText->NodeText.ExtractText() : promptText->NodeText.ToString();
			return true;
		}
		catch (Exception ex)
		{
			error = "confirmation prompt read failed: " + ex.Message;
			return false;
		}
	}

	private unsafe static bool IsConfirmationPromptForAddonRow(AtkUnitBase* addon, uint addonRowId, string promptKind, out string error)
	{
		error = string.Empty;
		try
		{
			if (addon == null || !addon->IsAddonAndNodesReady())
			{
				error = promptKind + " confirmation is not ready";
				return false;
			}
			AtkTextNode* promptText = ((AddonSelectYesno*)addon)->PromptText;
			string text = ((promptText == null) ? string.Empty : promptText->NodeText.ExtractText());
			string fullText = Service.DataManager.GetExcelSheet<Addon>()?.GetRowOrDefault(addonRowId)?.Text.ExtractText();
            if (SaveEventCompat.Strict && addonRowId==DeleteSavePromptAddonRowId)
            {
                var button=((AddonSelectYesno*)addon)->YesButton;
                if (button==null || !button->IsEnabled || string.IsNullOrWhiteSpace(fullText) || !PromptTextEquals(text,fullText))
                {
                    error="delete-confirmation-unverified";
                    return false;
                }
                return true;
            }
            string text2 = fullText?.Split(new char[2] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
			if (string.IsNullOrWhiteSpace(text2))
			{
				error = $"{promptKind} confirmation text row {addonRowId} is unavailable";
				return false;
			}
			string text3 = string.Concat(text.Where((char character) => !char.IsWhiteSpace(character)));
			string value = string.Concat(text2.Where((char character) => !char.IsWhiteSpace(character)));
			if (!text3.Contains(value, StringComparison.Ordinal))
			{
				error = $"unexpected confirmation prompt; expected Addon row {addonRowId}, actual: {text}";
				return false;
			}
			return true;
		}
		catch (Exception ex)
		{
			error = promptKind + " confirmation validation failed: " + ex.Message;
			return false;
		}
	}

	internal static bool HasVisibleEntryModal()
	{
		if (!IsAddonVisible("SelectString") && !IsAddonVisible("SelectYesno") && !IsAddonVisible("Talk") && !IsAddonVisible("EventTalk"))
		{
			return IsAddonVisible("ContentsFinderConfirm");
		}
		return true;
	}

	public static bool CloseSaveAndMenuIfNoModal()
	{
		if (HasVisibleEntryModal())
		{
			return false;
		}
		if (IsAddonVisible("DeepDungeonSaveData"))
		{
			TryCloseAddon("DeepDungeonSaveData");
			return false;
		}
		if (IsAddonVisible("DeepDungeonMenu"))
		{
			TryCloseAddon("DeepDungeonMenu");
			return false;
		}
		return true;
	}

	public static bool WaitAndCloseSaveAndMenuAfterEntry(ref long absentSinceMs, int requiredAbsentMs = 1000)
	{
		if (!CloseSaveAndMenuIfNoModal())
		{
			absentSinceMs = 0L;
			return false;
		}
		long tickCount = Environment.TickCount64;
		if (absentSinceMs == 0L)
		{
			absentSinceMs = tickCount;
		}
		return tickCount - absentSinceMs >= requiredAbsentMs;
	}

	public static bool CloseDeepDungeonEntryWindows()
	{
		if (IsAddonOpen("SelectString") || IsAddonOpen("SelectYesno") || IsAddonOpen("ContentsFinderConfirm"))
		{
			Service.Log.Warning("[DeepDungeonUi] Refusing forced entry-window cleanup while a selection or confirmation is open.");
			return false;
		}
		TryCloseAddon("DeepDungeonSaveData");
		TryCloseAddon("DeepDungeonMenu");
		TryCloseAddon("ContentsFinderConfirm");
		TryCloseAddon("SelectYesno");
		TryCloseAddon("SelectString");
		TryCloseAddon("Talk");
		TryCloseAddon("EventTalk");
		TryCloseAddon("ContextIconMenu");
		return true;
	}

	public static bool TryGetEmptySlotsFromDeepDungeonSaveData(out bool slot1Empty, out bool slot2Empty, bool log = true)
	{
		slot1Empty = (slot2Empty = false);
		if (!TryReadSaveSlots(out IReadOnlyList<SaveSlotSnapshot> slots, out string _) || slots.Count != 2)
		{
			return false;
		}
		slot1Empty = slots[0].Empty;
		slot2Empty = slots[1].Empty;
		return true;
	}

	public static bool TryReadSaveSlots(out IReadOnlyList<SaveSlotSnapshot> slots, out string error)
        => SaveEventCompat.Read(0,null,out slots,out error);

    internal static bool TryReadSaveSlots(out IReadOnlyList<SaveSlotSnapshot> slots, out string error, uint dungeon, bool? delete)
        => SaveEventCompat.Read(dungeon,delete,out slots,out error);

    internal unsafe static bool TryReadDefaultSaveSlots(out IReadOnlyList<SaveSlotSnapshot> slots, out string error)
	{
		slots = Array.Empty<SaveSlotSnapshot>();
		error = "存档列表尚未完整载入或结构无法识别。";
		try
		{
			if (!TryGetAddon("DeepDungeonSaveData", out var addon))
			{
				return false;
			}
			if (!addon->IsAddonAndNodesReady() || addon->UldManager.NodeList == null)
			{
				return ReportSaveReadFailure(addon, "addon-not-ready", out error);
			}
			AtkComponentList* ptr = null;
			uint value = 0u;
			for (int i = 0; i < addon->UldManager.NodeListCount; i++)
			{
				AtkResNode* ptr2 = addon->UldManager.NodeList[i];
				if (ptr2 == null)
				{
					continue;
				}
				AtkComponentList* asAtkComponentList = ptr2->GetAsAtkComponentList();
				if (asAtkComponentList != null)
				{
					if (ptr != null)
					{
						return ReportSaveReadFailure(addon, "multiple-save-lists", out error);
					}
					ptr = asAtkComponentList;
					value = ptr2->NodeId;
				}
			}
			if (ptr == null)
			{
				return ReportSaveReadFailure(addon, "save-list-unavailable", out error);
			}
			if (ptr->IsUpdatePending)
			{
				return ReportSaveReadFailure(addon, "list-update-pending", out error);
			}
			int itemCount = ptr->GetItemCount();
			if (itemCount < 1 || itemCount > 16)
			{
				return ReportSaveReadFailure(addon, $"list-count={itemCount}", out error);
			}
			var excelSheet = Service.DataManager.GetExcelSheet<Addon>();
			string text = excelSheet?.GetRowOrDefault(10404u)?.Text.ExtractText();
			if (string.IsNullOrWhiteSpace(text))
			{
				return ReportSaveReadFailure(addon, "empty-label-unavailable", out error);
			}
			// Older clients lack these optional result strings. Never infer an empty
			// slot from a missing label; keep the renderer and disabled-state checks.
			string failedLabel = excelSheet?.GetRowOrDefault(10499u)?.Text.ExtractText().Trim();
			string completedLabel = excelSheet?.GetRowOrDefault(10497u)?.Text.ExtractText().Trim();
			if (!_reportedMissingSaveLabels && (string.IsNullOrWhiteSpace(failedLabel) || string.IsNullOrWhiteSpace(completedLabel)))
			{
				_reportedMissingSaveLabels = true;
				Service.Log.Info($"[DeepDungeonUi.SaveRead] optional Addon labels: 10499={!string.IsNullOrWhiteSpace(failedLabel)} 10497={!string.IsNullOrWhiteSpace(completedLabel)}; checking native slot state");
			}
			List<SaveSlotSnapshot> list = new List<SaveSlotSnapshot>(itemCount);
			for (int j = 0; j < itemCount; j++)
			{
				AtkComponentListItemRenderer* itemRenderer = ptr->GetItemRenderer(j);
				if (itemRenderer == null)
				{
					return ReportSaveReadFailure(addon, $"renderer-{j}-null", out error);
				}
				if (itemRenderer->ListItemIndex != j || itemRenderer->UldManager.NodeList == null)
				{
					return ReportSaveReadFailure(addon, $"renderer-{j}-index={itemRenderer->ListItemIndex},nodes={itemRenderer->UldManager.NodeListCount}", out error);
				}
				AtkResNode* ptr3 = itemRenderer->UldManager.SearchNodeById(7u);
				if (ptr3 == null)
				{
					return ReportSaveReadFailure(addon, $"progress-{j}-node-null", out error);
				}
				AtkTextNode* asAtkTextNode = ptr3->GetAsAtkTextNode();
				if (asAtkTextNode == null)
				{
					return ReportSaveReadFailure(addon, $"progress-{j}-not-text", out error);
				}
				List<string> list2 = new List<string>();
                bool completed=false, failed=false;
				StringBuilder stringBuilder = new StringBuilder();
				bool flag = false;
				for (int k = 0; k < itemRenderer->UldManager.NodeListCount; k++)
				{
					AtkResNode* ptr4 = itemRenderer->UldManager.NodeList[k];
					if (ptr4 == null || ptr4 == ptr3)
					{
						continue;
					}
					AtkTextNode* asAtkTextNode2 = ptr4->GetAsAtkTextNode();
					if (asAtkTextNode2 != null)
					{
						string text2 = asAtkTextNode2->NodeText.ExtractText().Trim();
						if (text2.Length > 0)
						{
							stringBuilder.Append(ptr4->NodeId).Append(':').Append(text2.Length)
								.Append(':')
								.Append(text2);
						}
						if (SaveSlotUiPolicy.IsBlockingMessage(text2, failedLabel, completedLabel))
						{
                            completed|=text2==completedLabel;
                            failed|=text2==failedLabel;
							flag = true;
						}
						else if (text2.Length > 0 && text2.Any(char.IsLetter) && !text2.Any(char.IsDigit))
						{
							list2.Add(text2);
						}
					}
				}
				if (!SaveSlotUiPolicy.TryParse(j, asAtkTextNode->NodeText.ExtractText(), text, string.Join("|", list2), !ptr->GetItemDisabledState(j) && !flag, out SaveSlotSnapshot slot, out string error2))
				{
					return ReportSaveReadFailure(addon, error2, out error);
				}
				if(completed && !failed && !slot.Empty && !ptr->GetItemDisabledState(j) && IsSaveListForDeletion(addon))
                    slot=slot with { CompletedSelectable=true };
                list.Add((slot.Empty || stringBuilder.Length == 0) ? slot : slot with
				{
					RowFingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(stringBuilder.ToString())))
				});
			}
			slots = list;
			error = string.Empty;
			string text3 = $"listNodeId={value}; count={itemCount}; " + string.Join("; ", list.Select((SaveSlotSnapshot saveSlotSnapshot) => $"slot={saveSlotSnapshot.Index},empty={saveSlotSnapshot.Empty},enterable={saveSlotSnapshot.Enterable},progress='{saveSlotSnapshot.Progress}',identity='{saveSlotSnapshot.Identity}'"));
			if (!string.Equals(text3, _lastSaveReadSnapshot, StringComparison.Ordinal))
			{
				_lastSaveReadSnapshot = text3;
				Service.Log.Info("[DeepDungeonUi.SaveRead] " + text3);
			}
			return true;
		}
		catch (Exception ex)
		{
			error = "存档读取失败：" + ex.Message;
			return false;
		}
	}

	private unsafe static bool ReportSaveReadFailure(AtkUnitBase* save, string reason, out string error)
	{
		error = "存档列表读取失败：" + reason;
		if (DateTime.UtcNow - _lastSaveReadDiagnosticAt < TimeSpan.FromSeconds(3L))
		{
			return false;
		}
		_lastSaveReadDiagnosticAt = DateTime.UtcNow;
		try
		{
			StringBuilder stringBuilder = new StringBuilder();
			StringBuilder stringBuilder2 = stringBuilder;
			StringBuilder stringBuilder3 = stringBuilder2;
			StringBuilder.AppendInterpolatedStringHandler handler = new StringBuilder.AppendInterpolatedStringHandler(31, 3, stringBuilder2);
			handler.AppendLiteral("reason=");
			handler.AppendFormatted(reason);
			handler.AppendLiteral("; addonNodes=");
			handler.AppendFormatted(save->UldManager.NodeListCount);
			handler.AppendLiteral("; values=");
			handler.AppendFormatted(save->AtkValuesCount);
			handler.AppendLiteral("; ");
			stringBuilder3.Append(ref handler);
			if (save->AtkValues != null)
			{
				for (int i = 0; i < Math.Min((int)save->AtkValuesCount, 96); i++)
				{
					ref AtkValue reference = ref save->AtkValues[i];
					stringBuilder2 = stringBuilder;
					StringBuilder stringBuilder4 = stringBuilder2;
					handler = new StringBuilder.AppendInterpolatedStringHandler(4, 2, stringBuilder2);
					handler.AppendLiteral("v");
					handler.AppendFormatted(i);
					handler.AppendLiteral("(");
					handler.AppendFormatted(reference.Type);
					handler.AppendLiteral(")=");
					stringBuilder4.Append(ref handler);
					AtkValueType type = reference.Type;
		if (type == AtkValueType.String || type == AtkValueType.ManagedString)
					{
						stringBuilder.Append(reference.String.ToString());
					}
					else
					{
						type = reference.Type;
						if (type == AtkValueType.Bool || type == AtkValueType.Int || type == AtkValueType.UInt)
						{
							stringBuilder.Append(reference.UInt);
						}
					}
					stringBuilder.Append("; ");
				}
			}
			int budget = 180;
			for (int j = 0; j < Math.Min((int)save->UldManager.NodeListCount, 64); j++)
			{
				AppendSaveNodeDiagnostic(save->UldManager.NodeList[j], $"n{j}", 0, stringBuilder, ref budget);
			}
			Service.Log.Info($"[DeepDungeonUi.SaveRead] {stringBuilder}");
		}
		catch (Exception ex)
		{
			Service.Log.Info("[DeepDungeonUi.SaveRead] reason=" + reason + "; diagnostic-error=" + ex.Message);
		}
		return false;
	}

	private unsafe static void AppendSaveNodeDiagnostic(AtkResNode* node, string path, int depth, StringBuilder detail, ref int budget)
	{
		if (node == null || budget-- <= 0)
		{
			return;
		}
		StringBuilder stringBuilder = detail;
		StringBuilder stringBuilder2 = stringBuilder;
		StringBuilder.AppendInterpolatedStringHandler handler = new StringBuilder.AppendInterpolatedStringHandler(19, 4, stringBuilder);
		handler.AppendFormatted(path);
		handler.AppendLiteral(":id=");
		handler.AppendFormatted(node->NodeId);
		handler.AppendLiteral(",type=");
		handler.AppendFormatted(node->Type);
		handler.AppendLiteral(",enabled=");
		handler.AppendFormatted((node->NodeFlags & NodeFlags.Enabled) != 0);
		stringBuilder2.Append(ref handler);
		if (node->Type == NodeType.Text)
		{
			stringBuilder = detail;
			StringBuilder stringBuilder3 = stringBuilder;
			handler = new StringBuilder.AppendInterpolatedStringHandler(8, 1, stringBuilder);
			handler.AppendLiteral(",text='");
			handler.AppendFormatted(((AtkTextNode*)node)->NodeText.ExtractText());
			handler.AppendLiteral("'");
			stringBuilder3.Append(ref handler);
		}
		if ((int)node->Type >= 1000)
		{
			AtkComponentBase* component = node->GetAsAtkComponentNode()->Component;
			if (component != null)
			{
				ComponentType componentType = component->GetComponentType();
				stringBuilder = detail;
				StringBuilder stringBuilder4 = stringBuilder;
				handler = new StringBuilder.AppendInterpolatedStringHandler(18, 2, stringBuilder);
				handler.AppendLiteral(",component=");
				handler.AppendFormatted(componentType);
				handler.AppendLiteral(",nodes=");
				handler.AppendFormatted(component->UldManager.NodeListCount);
				stringBuilder4.Append(ref handler);
				if (componentType == ComponentType.List)
				{
					AtkComponentList* ptr = (AtkComponentList*)component;
					stringBuilder = detail;
					StringBuilder stringBuilder5 = stringBuilder;
					handler = new StringBuilder.AppendInterpolatedStringHandler(27, 3, stringBuilder);
					handler.AppendLiteral(",count=");
					handler.AppendFormatted(ptr->GetItemCount());
					handler.AppendLiteral(",pending=");
					handler.AppendFormatted(ptr->IsUpdatePending);
					handler.AppendLiteral(",renderers=");
					handler.AppendFormatted(ptr->GetItemCount());
					stringBuilder5.Append(ref handler);
				}
				detail.Append("; ");
				if (depth < 3 && component->UldManager.NodeList != null)
				{
					for (int i = 0; i < Math.Min((int)component->UldManager.NodeListCount, 64); i++)
					{
						AppendSaveNodeDiagnostic(component->UldManager.NodeList[i], $"{path}/{i}", depth + 1, detail, ref budget);
					}
				}
				return;
			}
		}
		detail.Append("; ");
	}

	public unsafe static bool TryFindSelectStringIndexContaining(string needle, out int index)
	{
		index = -1;
		try
		{
			if (!TryGetSelectString(out var addon) || !addon->IsAddonAndNodesReady())
			{
				return false;
			}
			AddonSelectString* ptr = (AddonSelectString*)addon;
			int entryCount = ptr->PopupMenu.PopupMenu.EntryCount;
			AtkValue* atkValues = ptr->AtkValues;
			for (int i = 0; i < entryCount; i++)
			{
				ref AtkValue reference = ref atkValues[i + 7];
				if (reference.Type == AtkValueType.Undefined || !reference.String.HasValue)
				{
					continue;
				}
				ReadOnlySpan<byte> bytes = MemoryMarshal.CreateReadOnlySpanFromNullTerminated(reference.String);
				if (!bytes.IsEmpty)
				{
					string text = Encoding.UTF8.GetString(bytes);
					if (needle.All(char.IsDigit) ? Regex.IsMatch(text, "(?<![0-9])" + Regex.Escape(needle) + "(?![0-9])") : text.Contains(needle, StringComparison.OrdinalIgnoreCase))
					{
						index = i;
						return true;
					}
				}
			}
			return false;
		}
		catch
		{
			return false;
		}
	}
}
