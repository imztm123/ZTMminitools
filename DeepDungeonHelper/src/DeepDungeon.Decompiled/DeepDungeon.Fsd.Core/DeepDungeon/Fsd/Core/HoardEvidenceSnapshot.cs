namespace DeepDungeon.Fsd.Core;

public readonly record struct HoardEvidenceSnapshot
{
	public bool BandedEnabled { get; init; }

	public bool HoardOpenedThisFloor { get; init; }

	public FloorsetHoardOpportunity FloorsetHoardOpportunity { get; init; }

	public int? CachedHoardIndicatorRoomIndex { get; init; }

	public bool IntuitionActive { get; init; }

	public bool ChatSaysHoard { get; init; }

	public bool ChatSaysNoHoard { get; init; }

	public bool InheritedNoHoardInferred { get; init; }

	public bool AwaitingIntuitionResult { get; init; }

	public bool UsedIntuitionThisFloor { get; init; }

	public bool ExactHoardObserved { get; init; }
}
