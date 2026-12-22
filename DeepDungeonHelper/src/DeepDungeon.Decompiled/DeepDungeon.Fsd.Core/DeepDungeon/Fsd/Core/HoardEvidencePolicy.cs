namespace DeepDungeon.Fsd.Core;

public static class HoardEvidencePolicy
{
	public static HoardEvidenceState Resolve(in HoardEvidenceSnapshot snapshot)
	{
		if (!snapshot.BandedEnabled)
		{
			return HoardEvidenceState.Disabled;
		}
		if (snapshot.HoardOpenedThisFloor)
		{
			return HoardEvidenceState.AlreadyOpened;
		}
		if (snapshot.ExactHoardObserved || snapshot.CachedHoardIndicatorRoomIndex.HasValue)
		{
			return HoardEvidenceState.IntuitionDirect;
		}
		if (snapshot.ChatSaysHoard)
		{
			return HoardEvidenceState.IntuitionWaitingForIndicator;
		}
		if (snapshot.ChatSaysNoHoard || snapshot.InheritedNoHoardInferred)
		{
			return HoardEvidenceState.IntuitionNoHoard;
		}
		if (snapshot.AwaitingIntuitionResult)
		{
			return HoardEvidenceState.IntuitionPending;
		}
		if (snapshot.FloorsetHoardOpportunity == FloorsetHoardOpportunity.Maxed)
		{
			return HoardEvidenceState.FloorsetMaxed;
		}
		if (snapshot.FloorsetHoardOpportunity == FloorsetHoardOpportunity.ExcludedByDistribution)
		{
			return HoardEvidenceState.FloorsetDistributionExcluded;
		}
		if (snapshot.IntuitionActive || snapshot.UsedIntuitionThisFloor)
		{
			return HoardEvidenceState.IntuitionActiveUnconfirmed;
		}
		return HoardEvidenceState.BlindSearch;
	}
}
