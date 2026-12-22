using System.Collections.Generic;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Helpers;

public sealed class SaveSlotManager
{
	private int _lastUsedSlotIndex = -1;

	public int LastUsedSlotIndex => _lastUsedSlotIndex;

	public bool TryFindEmptySlot(int preferredSlotIndex, out int chosenSlotIndex)
	{
		string error;
		return TryFindEmptySlot(preferredSlotIndex, out chosenSlotIndex, out error);
	}

	private bool TryFindEmptySlot(int preferredSlotIndex, out int chosenSlotIndex, out string error)
	{
		chosenSlotIndex = -1;
		if (!DeepDungeonUi.TryReadSaveSlots(out IReadOnlyList<SaveSlotSnapshot> slots, out error))
		{
			return false;
		}
		foreach (SaveSlotSnapshot item in slots)
		{
			if (item.Index == preferredSlotIndex && item.Empty && item.Enterable)
			{
				chosenSlotIndex = item.Index;
				return true;
			}
		}
		foreach (SaveSlotSnapshot item2 in slots)
		{
			if (item2.Empty && item2.Enterable)
			{
				chosenSlotIndex = item2.Index;
				return true;
			}
		}
		error = "没有可用的空存档槽位。";
		return false;
	}

	public bool TrySelectPreferredEmpty(int preferredSlotIndex, out int chosenSlotIndex)
	{
		string error;
		return TrySelectPreferredEmpty(preferredSlotIndex, out chosenSlotIndex, out error);
	}

	public bool TrySelectPreferredEmpty(int preferredSlotIndex, out int chosenSlotIndex, out string error)
	{
		if (TryFindEmptySlot(preferredSlotIndex, out chosenSlotIndex, out error))
		{
			if (TrySelectSlot(chosenSlotIndex))
			{
				return true;
			}
			error = "空存档槽位选取失败；列表可能已变更。";
		}
		return false;
	}

	public bool TrySelectSlot(int slotIndex)
	{
		try
		{
			if (slotIndex < 0)
			{
				return false;
			}
			if (DeepDungeonUi.ClickSaveSlotForEntry(slotIndex))
			{
				_lastUsedSlotIndex = slotIndex;
				return true;
			}
		}
		catch
		{
		}
		return false;
	}
}
