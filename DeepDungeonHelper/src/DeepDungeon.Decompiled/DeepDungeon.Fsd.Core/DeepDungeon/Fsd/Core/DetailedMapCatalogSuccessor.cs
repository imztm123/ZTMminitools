namespace DeepDungeon.Fsd.Core;

public sealed class DetailedMapCatalogSuccessor
{
	public DetailedMapSuccessorState State { get; init; }

	public RawWorldPosition? Target { get; init; }

	public int ObservationCount { get; init; }
}
