namespace DeepDungeon.Fsd.Core;

public static class Pt100AltarPolicy
{
	public const uint AltarBaseId = 2014754u;

	public static bool CanConfirm(ulong interactedId, ulong observedId, bool targetable, long completionBeforeInteraction, long completionNow, bool failed)
	{
		return ResultAltarPolicy.CanConfirm(new ResultAltarProfile(2014754u, ResultAltarEvidence.FreshDutyCompletion), interactedId, observedId, targetable, completionBeforeInteraction, completionNow, 0uL, 0uL, failed);
	}
}
