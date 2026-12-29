#nullable enable
// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-24.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
namespace DeepDungeon.Fsd.Core;

public static class Eo99TransitionPolicy
{
	public const uint PassageBaseId = 2013287u;

	public static bool CanApproach(uint dungeonId, int floor, bool inCombat, bool passageOpen)
	{
		return dungeonId == EurekaOrthosPolicy.DungeonId && floor == 99 && !inCombat && passageOpen;
	}

	public static bool WaitExpired(System.DateTime started, System.DateTime missingSince, System.DateTime now)
	{
		var since = started != default ? started : missingSince;
		return since != default && (now - since).TotalSeconds >= 60;
	}

	public static bool ShouldDeferDutyCompletion(bool terminalRewardsRequired, int floor)
	{
		return terminalRewardsRequired && floor < 100;
	}
}
