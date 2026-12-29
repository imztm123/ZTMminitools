namespace DeepDungeon.Fsd.Core;

public static class ResultAltarPolicy
{
	public const uint HohAltarBaseId = 2009505u;

	public const uint OrthosAltarBaseId = 2013285u;

	public const uint PtAltarBaseId = 2014754u;

	public const uint ExitBaseId = 2005809u;

	public static bool TryGet(uint dungeonId, int floor, out ResultAltarProfile profile)
	{
		profile = default;
		if (floor != 100)
		{
			return false;
		}
		if (dungeonId == 2)
		{
			profile = new ResultAltarProfile(HohAltarBaseId, ResultAltarEvidence.NewExit);
			return true;
		}
		if (dungeonId == 3)
		{
			profile = new ResultAltarProfile(OrthosAltarBaseId, ResultAltarEvidence.FreshDutyCompletion);
			return true;
		}
		if (dungeonId == 4)
		{
			profile = new ResultAltarProfile(PtAltarBaseId, ResultAltarEvidence.FreshDutyCompletion);
			return true;
		}
		return false;
	}

	public static bool UnverifiedCompletion(uint baseId, ulong dispatched, long entrySequence, long current, bool failed)
		=> (baseId is PtAltarBaseId or OrthosAltarBaseId) && dispatched == 0 && !failed && current > entrySequence;

	public static bool CanConfirm(in ResultAltarProfile profile, ulong interactedId, ulong observedId, bool targetable, long completionBefore, long completionNow, ulong exitBefore, ulong targetableExitNow, bool failed)
	{
		if ((interactedId == 0L || interactedId != observedId) | targetable | failed)
		{
			return false;
		}
		return profile.Evidence switch
		{
			ResultAltarEvidence.FreshDutyCompletion => completionNow > completionBefore, 
			ResultAltarEvidence.NewExit => targetableExitNow != 0L && targetableExitNow != exitBefore, 
			_ => false, 
		};
	}
}
