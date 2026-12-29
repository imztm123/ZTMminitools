using System;
using FFXIVClientStructs.FFXIV.Client.Game;

namespace DeepDungeon.Fsd.Dalamud.GameState;

internal static class DeepDungeonLootTracker
{
	internal static unsafe int? LoadedRewardCount(uint itemId)
	{
		try
		{
			var inventory = InventoryManager.Instance();
			if (inventory == null || itemId == 0) return null;
			for (int i = 0; i < 4; ++i)
			{
				var bag = inventory->GetInventoryContainer((InventoryType)((int)InventoryType.Inventory1 + i));
				if (bag == null || !bag->IsLoaded) return null;
			}
			return TryGetItemCount(itemId, out var count, out _) && count >= 0 ? count : null;
		}
		catch (Exception) { return null; }
	}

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
