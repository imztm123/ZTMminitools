using System;
using System.Collections.Generic;
using DeepDungeon.Fsd.Core;

namespace DeepDungeon.Fsd.Dalamud.GameState;

internal sealed class DetailedMapRunSnapshot
{
	private readonly IReadOnlyDictionary<(int LayoutIndex, int RoomIndex), DetailedMapRoomGraphPresentation> _presentations;

	internal DetailedMapRuntimePolicy Policy { get; }

	internal string? ScenarioKey { get; }

	internal DetailedMapCatalog? Catalog { get; }

	internal HoardYieldCatalog? HoardYield { get; }

	internal string? ReleaseId => Catalog?.ReleaseId;

	internal string Status
	{
		get
		{
			if (Policy != DetailedMapRuntimePolicy.DetailedMap)
			{
				return "Palantir only";
			}
			return "detailed map " + Catalog.ReleaseId;
		}
	}

	internal DetailedMapRunSnapshot(DetailedMapRuntimePolicy policy, string? scenarioKey, DetailedMapCatalog? catalog, IReadOnlyDictionary<(int LayoutIndex, int RoomIndex), DetailedMapRoomGraphPresentation>? presentations = null, HoardYieldCatalog? hoardYield = null)
	{
		if (catalog != null && presentations == null)
		{
			throw new ArgumentNullException("presentations", "A detailed-map run snapshot requires its presentation index.");
		}
		if (hoardYield != null && catalog == null)
		{
			throw new ArgumentException("A hoard-yield snapshot cannot exist without its detailed-map catalog.", "hoardYield");
		}
		Policy = policy;
		ScenarioKey = scenarioKey;
		Catalog = catalog;
		HoardYield = hoardYield;
		_presentations = ((presentations == null) ? new Dictionary<(int, int), DetailedMapRoomGraphPresentation>() : new Dictionary<(int, int), DetailedMapRoomGraphPresentation>(presentations));
	}

	internal bool TryGetPresentation(int layoutIndex, int roomIndex, out DetailedMapRoomGraphPresentation presentation)
	{
		return _presentations.TryGetValue((layoutIndex, roomIndex), out presentation);
	}
}
