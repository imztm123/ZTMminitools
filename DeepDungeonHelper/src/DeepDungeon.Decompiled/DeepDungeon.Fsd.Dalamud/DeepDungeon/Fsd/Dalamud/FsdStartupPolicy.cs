// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-23.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
namespace DeepDungeon.Fsd.Dalamud;

internal static class FsdStartupPolicy
{
	internal const string PalantirMissing = "未检测到 Palantir，请安装并启用后再开始探索。";
	internal const string PalantirUnknown = "暂时无法确认 Palantir 状态，请稍后重试。";
	internal const string VNavReminder = "vnavmesh 尚未就绪，城外将尝试直线移动，请确认与入口 NPC 之间没有障碍物。";
	internal const string RotationCustomUnavailable = "自订输出指令不可用，请确认插件已载入。";

	internal static string? PalantirBlockMessage(bool loaded, bool queryFailed)
	{
		if (queryFailed)
		{
			return PalantirUnknown;
		}
		return loaded ? null : PalantirMissing;
	}

	internal static string RotationMissingMessage(string label)
	{
		return "未检测到 " + label + "，请确认已安装并启用。";
	}

	internal static string RotationUnavailableMessage(string label)
	{
		return "自动输出插件不可用：" + label + "。";
	}
}