using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Runtime;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;

namespace DeepDungeon.Fsd.Dalamud.Map;

internal readonly record struct FloorMapKey(uint Dungeon, int Set, uint Territory, int Layout)
{
	internal unsafe static FloorMapKey? For(InstanceContentDeepDungeon* dd)
	{
		if (dd == null)
		{
			return null;
		}
		int num;
		switch (DeepDungeonFloorClassifier.Classify(dd->DeepDungeonId, dd->Floor))
		{
		case DeepDungeonFloorKind.Boss:
			return null;
		case DeepDungeonFloorKind.Result:
			num = 4;
			break;
		case DeepDungeonFloorKind.Mob:
			num = FloorTerrainProfile.LayoutIndex(dd->LayoutInitializationType);
			break;
		default:
			num = -1;
			break;
		}
		int layout = num;
		if (!TryCreate(dd->DeepDungeonId, dd->Floor, Service.ClientState.TerritoryType, layout, out FloorMapKey key))
		{
			return null;
		}
		return key;
	}

	internal static bool TryCreate(uint dungeonId, int floor, uint territoryId, int layout, out FloorMapKey key)
	{
		key = default(FloorMapKey);
		if (layout < 0)
		{
			return false;
		}
		if (!DungeonCatalog.TryGetByTerritoryId(territoryId, out DungeonData dungeon))
		{
			return false;
		}
		if (dungeon.DutyDungeonId != dungeonId)
		{
			return false;
		}
		if (!dungeon.TerritoryFloorRanges.TryGetValue(territoryId, out (int startFloor, int endFloor) range))
		{
			return false;
		}
		if (floor < range.startFloor || floor > range.endFloor)
		{
			return false;
		}
		key = new FloorMapKey(dungeonId, (floor - 1) / 10 + 1, territoryId, layout);
		return true;
	}

	public override string ToString()
	{
		return $"{Dungeon}-{Set}-{Territory}-{Layout}";
	}
}
