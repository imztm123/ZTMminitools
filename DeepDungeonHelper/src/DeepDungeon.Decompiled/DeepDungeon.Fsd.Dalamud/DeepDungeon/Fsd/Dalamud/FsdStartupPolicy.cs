// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-23.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
namespace DeepDungeon.Fsd.Dalamud;

internal static class FsdStartupPolicy
{
	internal static string PalantirMissing => L10n.Text("未检测到 Palantir，请安装并启用后再开始探索。", "Install and enable Palantir before starting.");
	internal static string PalantirUnknown => L10n.Text("暂时无法确认 Palantir 状态，请稍后重试。", "Cannot check Palantir yet. Try again shortly.");
	internal static string VNavReminder => L10n.Text("Navex 和 vnavmesh 尚未就绪，副本外将尝试原生直线移动，请确认与入口 NPC 之间没有障碍物。", "Navex and vnavmesh are unavailable. Outside duties, direct movement requires a clear path to the NPC.");
	internal static string RotationCustomUnavailable => L10n.Text("自订输出指令不可用，请确认插件已载入。", "Custom rotation unavailable. Check the plugin is loaded.");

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
		return L10n.Text("未检测到 ", "Missing ") + label + L10n.Text("，请确认已安装并启用。", ". Check that it is installed and enabled.");
	}

	internal static string RotationUnavailableMessage(string label)
	{
		return L10n.Text("自动输出插件不可用：", "Rotation unavailable: ") + label + "。";
	}
}