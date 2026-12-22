namespace DeepDungeon.Fsd.Core;

public static class AutoSprintPolicy
{
	public const double UnblockedDelaySeconds = 0.5;

	public static bool ShouldSprint(in AutoSprintSnapshot snapshot)
	{
		if (!snapshot.Enabled || !snapshot.InDeepDungeon || !snapshot.PlayerAvailable || snapshot.PlayerDead)
		{
			return false;
		}
		if (snapshot.ZoneBlocked || snapshot.ActionBlocked || snapshot.HasSprintBlockingStatus || snapshot.PriorityOperationActive)
		{
			return false;
		}
		return snapshot.SecondsSinceZoneUnblocked >= UnblockedDelaySeconds && snapshot.SecondsSinceActionUnblocked >= UnblockedDelaySeconds;
	}
}
