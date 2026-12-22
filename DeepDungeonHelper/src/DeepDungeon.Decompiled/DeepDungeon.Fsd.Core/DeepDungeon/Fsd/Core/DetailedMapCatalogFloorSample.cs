namespace DeepDungeon.Fsd.Core;

public sealed class DetailedMapCatalogFloorSample
{
	public byte Floor { get; init; }

	public int ObservationCount { get; init; }

	public int HoardPositiveCount { get; init; }

	public int NoHoardCount { get; init; }
}
