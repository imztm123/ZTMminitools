using System;

namespace DeepDungeon.Fsd.Core;

public sealed class DetailedMapCatalogCandidate
{
	public RawWorldPosition Position { get; init; }

	public DetailedMapCatalogSuccessor Successor { get; init; } = new DetailedMapCatalogSuccessor();

	public int[] HoardCountsByFloor { get; init; } = Array.Empty<int>();
}
