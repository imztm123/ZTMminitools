namespace DeepDungeon.Fsd.Core;

public sealed class DetailedMapRoomGraphPresentation
{
	public required DetailedMapRoomGraphPresentationState State { get; init; }

	public required DetailedMapRoomObservedEdge[] ObservedEdges { get; init; }

	public required RawWorldPosition[] CompleteChainOrder { get; init; }
}
