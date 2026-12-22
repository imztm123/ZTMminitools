using System.Linq;

namespace DeepDungeon.Fsd.Core;

public sealed record DetailedMapScenarioDefinition(string Key, string DisplayName, uint DungeonId, uint TerritoryId, byte FloorSetStart, byte FirstCoveredFloor, byte LastCoveredFloor)
{
	public int[] Floors => Enumerable.Range(FirstCoveredFloor, LastCoveredFloor - FirstCoveredFloor + 1).ToArray();

	public bool Covers(uint dungeonId, uint territoryId, int floorSetStart, byte floor)
	{
		if (DungeonId == dungeonId && TerritoryId == territoryId && FloorSetStart == floorSetStart && floor >= FirstCoveredFloor)
		{
			return floor <= LastCoveredFloor;
		}
		return false;
	}
}
