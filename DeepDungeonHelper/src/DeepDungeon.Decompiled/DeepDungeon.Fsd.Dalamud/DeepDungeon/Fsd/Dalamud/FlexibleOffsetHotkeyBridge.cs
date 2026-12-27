#nullable enable
// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-26.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).

namespace DeepDungeon.Fsd.Dalamud;

public static class FlexibleOffsetHotkeyBridge
{
	public static void NotifyFlexibleOffsetStateChanged(bool enabled)
	{
		if (!enabled)
		{
			FixedPartyOffsetBridge.ForceRelease(FixedPartyOffsetBridge.CombatRaiseLease);
			FixedPartyOffsetBridge.ForceRelease(FixedPartyOffsetBridge.ChestRaiseLease);
		}
		string statusText = enabled
			? L10n.Text("[深宫引路人] 灵活动态偏移：已开启", "[DDH] Dynamic offset on")
			: L10n.Text("[深宫引路人] 灵活动态偏移：已关闭（锁定当前偏移）", "[DDH] Dynamic offset off (height locked)");
		Service.Log?.Info(statusText);
		try
		{
			Service.Chat?.Print(statusText);
		}
		catch
		{
		}
	}
}
