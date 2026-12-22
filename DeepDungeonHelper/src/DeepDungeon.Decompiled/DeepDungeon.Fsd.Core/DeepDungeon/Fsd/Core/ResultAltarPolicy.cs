namespace DeepDungeon.Fsd.Core;

public static class ResultAltarPolicy
{
	public const uint HohAltarBaseId = 2009505u;

	public const uint ExitBaseId = 2005809u;

	public static bool TryGet(uint dungeonId, int floor, out ResultAltarProfile profile)
	{
		ResultAltarProfile resultAltarProfile;
		if (dungeonId != 2)
		{
			if (dungeonId != 4 || floor != 100)
			{
				goto IL_0034;
			}
			resultAltarProfile = new ResultAltarProfile(2014754u, ResultAltarEvidence.FreshDutyCompletion);
		}
		else
		{
			if (floor != 100)
			{
				goto IL_0034;
			}
			resultAltarProfile = new ResultAltarProfile(2009505u, ResultAltarEvidence.NewExit);
		}
		goto IL_003e;
		IL_0034:
		resultAltarProfile = default;
		goto IL_003e;
		IL_003e:
		profile = resultAltarProfile;
		return profile.BaseId != 0;
	}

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
