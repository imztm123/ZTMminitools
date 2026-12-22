using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Runtime;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;

namespace DeepDungeon.Fsd.Dalamud;

public static class DeepDungeonHelper
{
	public static bool IsInDeepDungeon()
	{
		DungeonData dungeon;
		return DungeonCatalog.TryGetByTerritoryId(Service.ClientState.TerritoryType, out dungeon);
	}

	public static bool TryGetRecoveryPotionForCurrentDungeon(out uint itemId, out string potionName)
	{
		if (DungeonCatalog.TryGetByTerritoryId(Service.ClientState.TerritoryType, out DungeonData dungeon) && dungeon.RecoveryPotionItemId != 0)
		{
			itemId = dungeon.RecoveryPotionItemId;
			potionName = dungeon.RecoveryPotionName;
			return true;
		}
		itemId = 0u;
		potionName = string.Empty;
		return false;
	}

	public static bool IsBossFloor(uint dungeonId, byte floor)
	{
		return DeepDungeonFloorClassifier.Classify(dungeonId, floor) == DeepDungeonFloorKind.Boss;
	}

	public unsafe static bool IsPassageOpen(InstanceContentDeepDungeon* dd)
	{
		try
		{
			return dd != null && dd->PassageProgress >= 11;
		}
		catch
		{
			return false;
		}
	}

	public static bool TryGetFloorRangeForCurrentTerritory(out int startFloor, out int endFloor)
	{
		startFloor = 0;
		endFloor = 0;
		uint territoryType = Service.ClientState.TerritoryType;
		if (DungeonCatalog.TryGetByTerritoryId(territoryType, out DungeonData dungeon) && dungeon.TerritoryFloorRanges.TryGetValue(territoryType, out (int, int) value))
		{
			(startFloor, endFloor) = value;
			return true;
		}
		return false;
	}
}
