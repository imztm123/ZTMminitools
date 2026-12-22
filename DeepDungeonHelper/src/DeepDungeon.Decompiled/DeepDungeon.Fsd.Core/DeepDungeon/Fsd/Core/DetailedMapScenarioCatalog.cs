using System;
using System.Collections.Generic;
using System.Linq;

namespace DeepDungeon.Fsd.Core;

public static class DetailedMapScenarioCatalog
{
	public static readonly DetailedMapScenarioDefinition PilgrimsTraverse21To30 = new DetailedMapScenarioDefinition("pt-21-30", "Pilgrim's Traverse 21-30", 4u, 1283u, 21, 21, 29);

	public static readonly DetailedMapScenarioDefinition PilgrimsTraverse31To40 = new DetailedMapScenarioDefinition("pt-31-40", "Pilgrim's Traverse 31-40", 4u, 1284u, 31, 31, 39);

	private static readonly IReadOnlyList<DetailedMapScenarioDefinition> All = new _003C_003Ez__ReadOnlyArray<DetailedMapScenarioDefinition>(new DetailedMapScenarioDefinition[2] { PilgrimsTraverse21To30, PilgrimsTraverse31To40 });

	public static IReadOnlyList<DetailedMapScenarioDefinition> Definitions => All;

	public static bool TryGetByKey(string? key, out DetailedMapScenarioDefinition scenario)
	{
		scenario = null;
		if (string.IsNullOrWhiteSpace(key))
		{
			return false;
		}
		scenario = All.FirstOrDefault((DetailedMapScenarioDefinition value) => string.Equals(value.Key, key, StringComparison.Ordinal));
		return scenario != null;
	}

	public static bool TryGetByScope(uint dungeonId, uint territoryId, int floorSetStart, byte floor, out DetailedMapScenarioDefinition scenario)
	{
		scenario = All.FirstOrDefault((DetailedMapScenarioDefinition value) => value.Covers(dungeonId, territoryId, floorSetStart, floor));
		return scenario != null;
	}
}
