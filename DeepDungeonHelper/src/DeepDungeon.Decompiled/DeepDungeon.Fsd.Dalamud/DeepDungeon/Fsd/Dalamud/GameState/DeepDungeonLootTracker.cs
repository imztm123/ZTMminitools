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

	// Only the four personal bags count. A missing slot, partial load or
	// invalid quantity is an unknown sample, never an empty inventory.
	internal static unsafe int? PersonalBagCount(uint item) => PersonalBagCount(item,0,out _);

    internal static unsafe int? PersonalBagCount(uint item,uint stackLimit,out bool hasRoom)
    {
        hasRoom=false;
		if (item==0) return null;
		try
		{
			var inventory=InventoryManager.Instance();
			if (inventory==null) return null;
			int total=0;
			for (int i=0;i<4;i++)
			{
				var bag=inventory->GetInventoryContainer((InventoryType)((int)InventoryType.Inventory1+i));
				if (bag==null || !bag->IsLoaded || bag->Size!=35) return null;
				for(int slot=0;slot<bag->Size;slot++)
				{
					var entry=bag->GetInventorySlot(slot);
					if (entry==null) return null;
					if (entry->ItemId==0) hasRoom=true;
                    if (entry->ItemId!=item) continue;
					if (entry->IsSymbolic || entry->IsHighQuality() || entry->IsCollectable() ||
						entry->Quantity is <=0 or >999) return null;
					if (entry->Quantity<stackLimit) hasRoom=true;
                    total=checked(total+entry->Quantity);
				}
			}
			return total;
		}
		catch (Exception) { return null; }
	}

}
