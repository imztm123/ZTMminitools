using System.Collections.Generic;
using DeepDungeon.Fsd.Dalamud.Items;

namespace DeepDungeon.Fsd.Dalamud.GameState;

public static class DungeonCatalog
{
	public static readonly DungeonData PalaceOfTheDead = new DungeonData
	{
		DungeonId = 1u,
		Name = "Palace of the Dead",
		DutyDungeonId = 1u,
		NpcDataId = 1017323u,
        TerritoryIdOutside = 153,
        AetheryteId = 5u,
        EntrancePosition = new(187.5513f, 7.208317f, -39.25242f),
        EntranceFacing = -2.919088f,
		FloorsetNeedleByStartFloor = new Dictionary<int, string>
		{
			{ 1, "1" },
			{ 51, "51" }
		},
		RecoveryPotionItemId = 20309u,
		RecoveryPotionName = "Sustaining Potion",
		PotsherdItemId = 15422u,
		HoardItemIds = DeepDungeonItems.PotdHoards,
		TerritoryFloorRanges = new Dictionary<uint, (int, int)>
		{
			{
				561u,
				(1, 10)
			},
			{
				562u,
				(11, 20)
			},
			{
				563u,
				(21, 30)
			},
			{
				564u,
				(31, 40)
			},
			{
				565u,
				(41, 50)
			},
			{
				593u,
				(51, 60)
			},
			{
				594u,
				(61, 70)
			},
			{
				595u,
				(71, 80)
			},
			{
				596u,
				(81, 90)
			},
			{
				597u,
				(91, 100)
			},
			{
				598u,
				(101, 110)
			},
			{
				599u,
				(111, 120)
			},
			{
				600u,
				(121, 130)
			},
			{
				601u,
				(131, 140)
			},
			{
				602u,
				(141, 150)
			},
			{
				603u,
				(151, 160)
			},
			{
				604u,
				(161, 170)
			},
			{
				605u,
				(171, 180)
			},
			{
				606u,
				(181, 190)
			},
			{
				607u,
				(191, 200)
			}
		}
	};

	public static readonly DungeonData HeavenOnHigh = new DungeonData
	{
		DungeonId = 2u,
		Name = "Heaven-on-High",
		DutyDungeonId = 2u,
		NpcDataId = 1025846u,
        TerritoryIdOutside = 613,
        AetheryteId = 106u,
        EntrancePosition = new(-2.001869f, 3.03082f, -611.3362f),
        EntranceFacing = -0.068791f,
		FloorsetNeedleByStartFloor = new Dictionary<int, string>
		{
			{ 1, "1" },
			{ 21, "21" }
		},
		RecoveryPotionItemId = 23163u,
		RecoveryPotionName = "Empyrean Potion",
		PotsherdItemId = 23164u,
		HoardItemIds = DeepDungeonItems.HohHoards,
		TerritoryFloorRanges = new Dictionary<uint, (int, int)>
		{
			{
				770u,
				(1, 10)
			},
			{
				771u,
				(11, 20)
			},
			{
				772u,
				(21, 30)
			},
			{
				782u,
				(31, 40)
			},
			{
				773u,
				(41, 50)
			},
			{
				783u,
				(51, 60)
			},
			{
				774u,
				(61, 70)
			},
			{
				784u,
				(71, 80)
			},
			{
				775u,
				(81, 90)
			},
			{
				785u,
				(91, 100)
			}
		}
	};

	public static readonly DungeonData EurekaOrthos = new DungeonData
	{
		DungeonId = 3u,
		Name = "Eureka Orthos",
		DutyDungeonId = 3u,
		NpcDataId = 1044504u,
        TerritoryIdOutside = 156,
        AetheryteId = 24u,
        EntrancePosition = new(670.0607f, -1.194895f, -112.0192f),
        EntranceFacing = -1.585663f,
		FloorsetNeedleByStartFloor = new Dictionary<int, string>(),
		RecoveryPotionItemId = 38944u,
		RecoveryPotionName = "Orthodox Recovery Potion",
		PotsherdItemId = 38941u,
		HoardItemIds = DeepDungeonItems.EoHoards,
		TerritoryFloorRanges = new Dictionary<uint, (int, int)>
		{
			{
				1099u,
				(1, 10)
			},
			{
				1100u,
				(11, 20)
			},
			{
				1101u,
				(21, 30)
			},
			{
				1102u,
				(31, 40)
			},
			{
				1103u,
				(41, 50)
			},
			{
				1104u,
				(51, 60)
			},
			{
				1105u,
				(61, 70)
			},
			{
				1106u,
				(71, 80)
			},
			{
				1107u,
				(81, 90)
			},
			{
				1108u,
				(91, 100)
			}
		}
	};

	public static readonly DungeonData PilgrimsTraverse = new DungeonData
	{
		DungeonId = 4u,
		Name = "Pilgrim's Traverse",
		DutyDungeonId = 4u,
		NpcDataId = 1054942u,
        TerritoryIdOutside = 816,
        AetheryteId = 146u,
        EntrancePosition = new(424.1191f, 89.42914f, -772.2455f),
        EntranceFacing = -1.517107f,
		FloorsetNeedleByStartFloor = new Dictionary<int, string>
		{
			{ 1, "1" },
			{ 21, "21" },
			{ 31, "31" },
			{ 51, "51" },
			{ 71, "71" }
		},
		RecoveryPotionItemId = 47102u,
		RecoveryPotionName = "Pilgrim's Potion",
		PotsherdItemId = 46186u,
		HoardItemIds = DeepDungeonItems.PtHoards,
		TerritoryFloorRanges = new Dictionary<uint, (int, int)>
		{
			{
				1281u,
				(1, 10)
			},
			{
				1282u,
				(11, 20)
			},
			{
				1283u,
				(21, 30)
			},
			{
				1284u,
				(31, 40)
			},
			{
				1285u,
				(41, 50)
			},
			{
				1286u,
				(51, 60)
			},
			{
				1287u,
				(61, 70)
			},
			{
				1288u,
				(71, 80)
			},
			{
				1289u,
				(81, 90)
			},
			{
				1290u,
				(91, 100)
			},
			{
				1333u,
				(1, 1)
			}
		}
	};

	public static readonly DungeonData[] All = new DungeonData[4] { PalaceOfTheDead, HeavenOnHigh, EurekaOrthos, PilgrimsTraverse };

	private static Dictionary<uint, DungeonData>? _territoryLookup;

	private static readonly object TerritoryLookupLock = new object();

	public static bool SupportsNaturalPtStones(uint dungeonId)
	{
		return dungeonId == PilgrimsTraverse.DungeonId;
	}

	public static bool TryGetByTerritoryId(uint territoryId, out DungeonData dungeon)
	{
		Dictionary<uint, DungeonData>? lookup = _territoryLookup;
		if (lookup == null)
		{
			lock (TerritoryLookupLock)
			{
				lookup = _territoryLookup;
				if (lookup == null)
				{
					lookup = new Dictionary<uint, DungeonData>();
					DungeonData[] all = All;
					foreach (DungeonData dungeonData in all)
					{
						foreach (uint key in dungeonData.TerritoryFloorRanges.Keys)
						{
							lookup[key] = dungeonData;
						}
					}
					_territoryLookup = lookup;
				}
			}
		}
		return lookup.TryGetValue(territoryId, out dungeon);
	}

	public static bool TryGetByDungeonId(uint dungeonId, out DungeonData dungeon)
	{
		DungeonData[] all = All;
		foreach (DungeonData dungeonData in all)
		{
			if (dungeonData.DungeonId == dungeonId)
			{
				dungeon = dungeonData;
				return true;
			}
		}
		dungeon = null;
		return false;
	}
}
