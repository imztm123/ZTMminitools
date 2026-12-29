using System.Numerics;

namespace DeepDungeon.Fsd.Core;

public static class Potd200RewardPolicy
{
	public const uint ExitBaseId = 2005809u;

	public static readonly Vector3 Approach = new Vector3(400.4518f, 0.4192103f, 199.8325f);

	public static bool IsTerminal(uint dungeonId, int floor)
	{
		if (dungeonId == 1)
		{
			return floor == 200;
		}
		return false;
	}

    public static bool CanConfirm(int? before, int? current, bool boundRewardConsumed,
        long completionBefore, long completionNow, bool failed) =>
        !failed && before is >= 0 && current > before;

	public static bool TryGet(uint baseId, out TerminalRewardProfile profile)
	{
		profile = baseId switch
		{
			2007544u => new TerminalRewardProfile(baseId, 16168u), 
			2007545u => new TerminalRewardProfile(baseId, 16169u), 
			_ => default, 
		};
		return profile.BaseId != 0;
	}
}
