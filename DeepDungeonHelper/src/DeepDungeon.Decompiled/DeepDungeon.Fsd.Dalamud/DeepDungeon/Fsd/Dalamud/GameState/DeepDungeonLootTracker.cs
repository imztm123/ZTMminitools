using System;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace DeepDungeon.Fsd.Dalamud.GameState;

internal static class DeepDungeonLootTracker
{
	public static int GetItemCount(uint itemId)
	{
		if (!TryGetItemCount(itemId, out int count, out string _))
		{
			return 0;
		}
		return count;
	}

	public unsafe static bool TryGetItemCount(uint itemId, out int count, out string error)
	{
		return TryGetItemCount(itemId, isHq: false, out count, out error);
	}

	public unsafe static bool TryGetItemCount(uint itemId, bool isHq, out int count, out string error)
	{
		try
		{
			count = 0;
			error = string.Empty;
			if (itemId == 0)
			{
				error = "item id is zero";
				return false;
			}
			InventoryManager* ptr = InventoryManager.Instance();
			if (ptr == null)
			{
				error = "InventoryManager is unavailable";
				return false;
			}
			count = ptr->GetInventoryItemCount(itemId, isHq, checkEquipped: true, checkArmory: true, 0);
			return true;
		}
		catch (Exception ex)
		{
			count = 0;
			error = ex.Message;
			return false;
		}
	}
}
