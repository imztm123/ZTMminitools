using System;
using System.IO;
using DeepDungeon.Fsd.Dalamud;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Map;
using DeepDungeon.Fsd.Runtime;
using Xunit;

namespace FsdInteractionChecks;

public sealed class Batch5DetailedMapKeyTests
{
	[Theory]
	[InlineData(4u, 1, 1283u, -1)]
	[InlineData(4u, 23, 1283u, -1)]
	[InlineData(4u, 1, 1283u, 0)]
	[InlineData(1u, 23, 1283u, 0)]
	public void Invalid_floor_map_keys_are_rejected(uint dungeon, int floor, uint territory, int layout)
	{
		Assert.False(FloorMapKey.TryCreate(dungeon, floor, territory, layout, out _));
	}

	[Theory]
	[InlineData(1u, 23, 563u, 0, 3)]
	[InlineData(1u, 23, 563u, 1, 3)]
	[InlineData(1u, 200, 607u, 4, 20)]
	[InlineData(2u, 23, 772u, 0, 3)]
	[InlineData(2u, 23, 772u, 1, 3)]
	[InlineData(2u, 23, 772u, 2, 3)]
	[InlineData(2u, 100, 785u, 4, 10)]
	[InlineData(4u, 23, 1283u, 0, 3)]
	[InlineData(4u, 23, 1283u, 1, 3)]
	[InlineData(4u, 100, 1290u, 4, 10)]
	public void Valid_shoulder_and_result_floor_map_keys_are_accepted(uint dungeon, int floor, uint territory, int layout, int expectedSet)
	{
		Assert.True(FloorMapKey.TryCreate(dungeon, floor, territory, layout, out FloorMapKey key));
		Assert.Equal(dungeon, key.Dungeon);
		Assert.Equal(territory, key.Territory);
		Assert.Equal(layout, key.Layout);
		Assert.Equal(expectedSet, key.Set);
	}

	[Fact]
	public void Detailed_map_without_service_falls_back_to_palantir_only_when_disabled_effective_flag()
	{
		string tempDirectory = Path.Combine(Path.GetTempPath(), "FsdInteractionChecks-" + Guid.NewGuid().ToString("N"));
		Directory.CreateDirectory(tempDirectory);
		try
		{
			using DetailedMapCatalogManager manager = new DetailedMapCatalogManager(tempDirectory, new DetailedMapHostOptions(null, contributesAnonymousEvidence: false, deleteCatalogsWhenDisabled: false));
			bool configured = true;
			bool hasOnlineService = false;
			bool effective = configured && hasOnlineService;
			string scenarioKey = DetailedMapCatalogManager.GetScenarioKey(0);
			Assert.NotNull(scenarioKey);
			Assert.False(effective);
			Assert.True(manager.TryAcquireRunSnapshot(effective, scenarioKey, out DetailedMapRunSnapshot snapshot, out string error), error);
			Assert.Equal(DetailedMapRuntimePolicy.PalantirOnly, snapshot.Policy);
			Assert.Null(snapshot.Catalog);
		}
		finally
		{
			if (Directory.Exists(tempDirectory))
			{
				Directory.Delete(tempDirectory, recursive: true);
			}
		}
	}
}
