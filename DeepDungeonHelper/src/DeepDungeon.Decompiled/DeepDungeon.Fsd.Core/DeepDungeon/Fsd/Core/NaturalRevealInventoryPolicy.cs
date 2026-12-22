namespace DeepDungeon.Fsd.Core;

public static class NaturalRevealInventoryPolicy
{
	public static NaturalRevealInventoryDecision Decide(in NaturalRevealInventorySnapshot snapshot)
	{
		if (!snapshot.BaselineEstablished)
		{
			return new NaturalRevealInventoryDecision(NaturalRevealInventoryDecisionKind.EstablishBaseline, SightResearchRevealResource.None);
		}
		if (snapshot.FsdRevealAlreadyOwned)
		{
			return new NaturalRevealInventoryDecision(NaturalRevealInventoryDecisionKind.NoChange, SightResearchRevealResource.None);
		}
		bool flag = snapshot.CurrentSightCount < snapshot.PreviousSightCount;
		bool flag2 = snapshot.MazerootSupported && snapshot.CurrentMazerootCount < snapshot.PreviousMazerootCount;
		if (flag == flag2)
		{
			return new NaturalRevealInventoryDecision(NaturalRevealInventoryDecisionKind.NoChange, SightResearchRevealResource.None);
		}
		return new NaturalRevealInventoryDecision(NaturalRevealInventoryDecisionKind.AdoptExternalPending, flag ? SightResearchRevealResource.Sight : SightResearchRevealResource.Mazeroot);
	}

	public static bool IsAuthoritativeConfirmation(SightResearchRevealResource resource, bool postBaselineSightLog, bool postBaselineMazerootLog, bool sightTrapObserved, bool mazerootSupported)
	{
		switch (resource)
		{
		case SightResearchRevealResource.None:
			return false;
		case SightResearchRevealResource.Mazeroot:
			if (!mazerootSupported)
			{
				return false;
			}
			break;
		}
		if (sightTrapObserved)
		{
			return true;
		}
		return resource switch
		{
			SightResearchRevealResource.Sight => postBaselineSightLog, 
			SightResearchRevealResource.Mazeroot => postBaselineMazerootLog, 
			_ => false, 
		};
	}
}
