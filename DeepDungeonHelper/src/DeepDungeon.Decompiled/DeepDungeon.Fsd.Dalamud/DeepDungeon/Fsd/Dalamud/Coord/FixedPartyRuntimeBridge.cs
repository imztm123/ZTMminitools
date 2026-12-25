using System;

namespace DeepDungeon.Fsd.Dalamud.Coord;

internal static class FixedPartyRuntimeBridge
{
	public static Func<System.Numerics.Vector3, bool>? PassageWaitingForLivingPartyMembers { get; set; }
	public static bool BlocksFloorExploration { get; set; }
	public static Func<bool>? LeaderCanEnter { get; set; }
	public static Action? MemberStandbyReady { get; set; }

	public static void Clear()
	{
		PassageWaitingForLivingPartyMembers = null;
		BlocksFloorExploration = false;
		LeaderCanEnter = null;
		MemberStandbyReady = null;
	}
}
