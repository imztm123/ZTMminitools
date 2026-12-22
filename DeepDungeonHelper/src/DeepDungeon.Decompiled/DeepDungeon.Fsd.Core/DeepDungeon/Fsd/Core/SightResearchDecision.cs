namespace DeepDungeon.Fsd.Core;

public readonly record struct SightResearchDecision(SightResearchDecisionKind Kind, string Reason)
{
	public bool ShouldUseSight => Kind == SightResearchDecisionKind.UseSight;

	public bool ShouldUseMazeroot => Kind == SightResearchDecisionKind.UseMazeroot;

	public bool ShouldUseReveal
	{
		get
		{
			if (!ShouldUseSight)
			{
				return ShouldUseMazeroot;
			}
			return true;
		}
	}

	public bool ShouldCollectJointScan
	{
		get
		{
			if (!ShouldUseReveal)
			{
				if (Kind == SightResearchDecisionKind.AlreadySatisfied)
				{
					return Reason == "authoritative-reveal-already-confirmed";
				}
				return false;
			}
			return true;
		}
	}

	public SightResearchRevealResource RevealResource => Kind switch
	{
		SightResearchDecisionKind.UseSight => SightResearchRevealResource.Sight, 
		SightResearchDecisionKind.UseMazeroot => SightResearchRevealResource.Mazeroot, 
		_ => SightResearchRevealResource.None, 
	};
}
