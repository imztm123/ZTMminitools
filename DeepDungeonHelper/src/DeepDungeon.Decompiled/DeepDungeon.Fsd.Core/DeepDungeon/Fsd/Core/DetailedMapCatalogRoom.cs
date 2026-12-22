using System;

namespace DeepDungeon.Fsd.Core;

public sealed class DetailedMapCatalogRoom
{
	public int LayoutIndex { get; init; }

	public int RoomIndex { get; init; }

	public DetailedMapCatalogCandidate[] Candidates { get; init; } = Array.Empty<DetailedMapCatalogCandidate>();
}
