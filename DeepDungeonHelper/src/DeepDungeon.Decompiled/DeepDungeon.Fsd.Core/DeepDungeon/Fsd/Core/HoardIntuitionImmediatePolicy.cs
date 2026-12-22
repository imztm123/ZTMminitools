namespace DeepDungeon.Fsd.Core;

public static class HoardIntuitionImmediatePolicy
{
	public const uint SlotIndex = FloorInitPlanner.IntuitionPomanderSlotIndex;

	public static HoardIntuitionImmediateDecision Decide(in HoardIntuitionImmediateSnapshot snapshot)
	{
		if (!snapshot.ImmediateIntuitionEnabled)
		{
			return Skip("immediate-intuition-disabled");
		}
		if (snapshot.Mode != FarmingMode.Hoard)
		{
			return Skip("not-hoard-mode");
		}
		if (!snapshot.BandedEnabled)
		{
			return Skip("not-banded");
		}
		if (snapshot.IsBossFloor)
		{
			return Skip("boss-floor");
		}
		if (!snapshot.IsInDuty)
		{
			return Skip("not-in-duty");
		}
		if (!snapshot.HasChatWatchers)
		{
			return Skip("no-chat-watchers");
		}
		if (!snapshot.HasFloor)
		{
			return Skip("no-floor");
		}
		if (!snapshot.CanAttemptPomanderUse)
		{
			return Skip("can-attempt-false");
		}
		if (snapshot.NativeIntuitionActive)
		{
			return Skip("native-intuition-active");
		}
		if (snapshot.IntuitionActive)
		{
			return Skip("intuition-active");
		}
		if (snapshot.AwaitingInheritedIntuition)
		{
			return Skip("awaiting-inherited-intuition");
		}
		if (snapshot.HasCurrentFloorIntuitionUse)
		{
			return Skip("current-floor-intuition-used");
		}
		if (!snapshot.IntuitionUsable)
		{
			return Skip("intuition-unavailable");
		}
		if (snapshot.HoardOpportunity != FloorsetHoardOpportunity.Possible)
		{
			return Skip("floorset-" + snapshot.HoardOpportunity.ToString().ToLowerInvariant());
		}
		if (snapshot.HoardAcquired)
		{
			return Skip("hoard-acquired");
		}
		if (snapshot.HasPendingHoardChest)
		{
			return Skip("pending-hoard-chest");
		}
		if (snapshot.HoardRetryResolvedOrExhausted)
		{
			return Skip("hoard-retry-resolved-or-exhausted");
		}
		if (snapshot.ChatSaysHoard)
		{
			return Skip("chat-says-hoard");
		}
		if (snapshot.ChatSaysNoHoard)
		{
			return Skip("chat-says-no-hoard");
		}
		if (snapshot.InheritedNoHoardInferred)
		{
			return Skip("inherited-no-hoard");
		}
		if (snapshot.ExactHoardPositionKnown)
		{
			return Skip("exact-hoard-known");
		}
		if (snapshot.ObservedBandedCount > 0)
		{
			return Skip("observed-banded");
		}
		if (BlocksOnEvidenceState(snapshot.EvidenceState))
		{
			return Skip("evidence-state-" + snapshot.EvidenceState.ToString().ToLowerInvariant());
		}
		return new HoardIntuitionImmediateDecision(ShouldUse: true, SkipReason: string.Empty);
	}

	private static bool BlocksOnEvidenceState(HoardEvidenceState state)
	{
		return state == HoardEvidenceState.IntuitionNoHoard
			|| state == HoardEvidenceState.IntuitionDirect
			|| state == HoardEvidenceState.IntuitionPending
			|| state == HoardEvidenceState.IntuitionWaitingForIndicator
			|| state == HoardEvidenceState.IntuitionActiveUnconfirmed
			|| state == HoardEvidenceState.AlreadyOpened;
	}

	private static HoardIntuitionImmediateDecision Skip(string reason)
	{
		return new HoardIntuitionImmediateDecision(ShouldUse: false, SkipReason: reason);
	}
}
