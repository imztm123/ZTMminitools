using System;
using System.Collections.Generic;

namespace DeepDungeon.Fsd.Core;

public static class SightResearchPolicy
{
	public const int PolicyVersion = 3;

	public static SightResearchDecision Decide(in SightResearchSnapshot snapshot)
	{
		if (!snapshot.StableFloor)
		{
			return new SightResearchDecision(SightResearchDecisionKind.Pending, "floor-not-stable");
		}
		if (snapshot.SightActive)
		{
			return new SightResearchDecision(SightResearchDecisionKind.AlreadySatisfied, "sight-active");
		}
		if (snapshot.IntuitionResolution == IntuitionFloorResolution.Negative)
		{
			return new SightResearchDecision(SightResearchDecisionKind.Ineligible, "intuition-negative");
		}
		if (snapshot.IntuitionResolution != IntuitionFloorResolution.Positive && !snapshot.BandedHoardEvidenceAvailable)
		{
			return new SightResearchDecision(SightResearchDecisionKind.Pending, "intuition-unresolved");
		}
		if (!snapshot.ExactHoardIndicatorAvailable && !snapshot.BandedHoardEvidenceAvailable)
		{
			return new SightResearchDecision(SightResearchDecisionKind.Pending, "exact-indicator-unresolved");
		}
		if (snapshot.AuthoritativeRevealConfirmed)
		{
			return new SightResearchDecision(SightResearchDecisionKind.AlreadySatisfied, "authoritative-reveal-already-confirmed");
		}
		if (snapshot.AcceptedIncomingEdgeKnown)
		{
			return new SightResearchDecision(SightResearchDecisionKind.AlreadySatisfied, "accepted-incoming-edge-known");
		}
		if (snapshot.RevealDispatchedThisFloor)
		{
			return new SightResearchDecision(SightResearchDecisionKind.Pending, "research-reveal-awaiting-confirmation");
		}
		if (!snapshot.SightUseBlocked && snapshot.SightStock > 0)
		{
			return new SightResearchDecision(SightResearchDecisionKind.UseSight, "unknown-incoming-edge");
		}
		if (snapshot.MazerootSupported && snapshot.MazerootUsableThisFloor && snapshot.MazerootStock > 0)
		{
			return new SightResearchDecision(SightResearchDecisionKind.UseMazeroot, "unknown-incoming-edge");
		}
		return new SightResearchDecision(SightResearchDecisionKind.Ineligible, "reveal-resource-unavailable");
	}

	public static float GetProvenTrapLoadSafeRadius(float maximumFirstAppearanceDistance)
	{
		return MathF.Max(0f, maximumFirstAppearanceDistance - 1f);
	}

	public static bool AreAllCandidatesCovered(in RawWorldPosition playerPosition, IReadOnlyList<RawWorldPosition> candidates, float safeRadius)
	{
		if (candidates.Count == 0 || safeRadius <= 0f)
		{
			return false;
		}
		float num = safeRadius * safeRadius;
		for (int i = 0; i < candidates.Count; i++)
		{
			float num2 = playerPosition.X - candidates[i].X;
			float num3 = playerPosition.Z - candidates[i].Z;
			if (num2 * num2 + num3 * num3 > num)
			{
				return false;
			}
		}
		return true;
	}
}
