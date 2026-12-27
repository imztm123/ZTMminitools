using System;

namespace DeepDungeon.Fsd.Dalamud.Coord;

internal static class FixedPartyRuntimeBridge
{
	public static Func<System.Numerics.Vector3, bool>? PassageWaitingForLivingPartyMembers { get; set; }
	public static bool LeaderWaitOutside { get; set; }
	public static int TeamSize { get; set; }
	public static bool BlocksFloorExploration { get; set; }
	public static Func<bool>? LeaderCanEnter { get; set; }
	public static Action? MemberStandbyReady { get; set; }

	public static void Clear()
	{
		PassageWaitingForLivingPartyMembers = null;
		LeaderWaitOutside = false;
		TeamSize = 0;
		BlocksFloorExploration = false;
		LeaderCanEnter = null;
		MemberStandbyReady = null;
	}
}
