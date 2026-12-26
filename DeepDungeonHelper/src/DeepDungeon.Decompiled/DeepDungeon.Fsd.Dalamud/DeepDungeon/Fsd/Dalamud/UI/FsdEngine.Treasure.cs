// Parchment theme contrast adjustment, 2026-12-26.
#nullable enable
#nullable disable warnings
// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-24.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System.Numerics;
using Dalamud.Bindings.ImGui;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Runtime;
using static DeepDungeon.Fsd.Dalamud.GuideTheme;

namespace DeepDungeon.Fsd.Dalamud;

internal partial class FsdEngine
{
	private void DrawFarmingOptions()
	{
		Section("埋藏的宝藏");
		bool num = _ddHost?.FsdActive ?? false;
		FarmingMode farmingMode = (_configuration.Farming.Mode == FarmingMode.SpeedLeveling || _configuration.Farming.Mode == FarmingMode.Hoard || _configuration.Farming.Mode == FarmingMode.HoardDiscovery)
			? _configuration.Farming.Mode
			: ((_configuration.Farming.DungeonId == 4) ? _configuration.Farming.Mode : FarmingMode.DeepProgression);
		FarmingPreferences preferences = _configuration.Farming.GetPreferences(_configuration, farmingMode);
		RunOptions obj = ((!num) ? null : _ddHost?.RunOptionsProvider?.Current);
		bool v = obj?.BandedEnabled ?? (preferences.BandedEnabled == true);
		bool v2 = obj?.OpenGold ?? preferences.OpenGold;
		bool v3 = obj?.OpenSilver ?? preferences.OpenSilver;
		bool v4 = obj?.OpenBronze ?? preferences.OpenBronze;
		ImGui.BeginDisabled(ProgressionPauseLocked || num);
		ImGui.BeginDisabled(FarmingTargetPolicy.LocksHoard(farmingMode));
		DrawIcon(116);
		bool flag = ImGui.Checkbox("探索埋藏的宝藏", ref v);
		ImGui.EndDisabled();
		DrawIntuition();
		Section("宝箱选择");
		float start = ImGui.GetCursorPosX();
		float third = ImGui.GetContentRegionAvail().X / 3;
		bool inline = third >= 10 * Em;
		ImGui.BeginDisabled(FarmingTargetPolicy.LocksGold(farmingMode));
		DrawIcon(25997);
		ImGui.PushStyleColor(ImGuiCol.Text, Gold);
		bool num2 = flag | ImGui.Checkbox("开启金宝箱", ref v2);
		ImGui.PopStyleColor();
		ImGui.EndDisabled();
		ImGui.BeginDisabled(FarmingTargetPolicy.LocksSilverBronze(farmingMode) || (((farmingMode == FarmingMode.Aetherpool) & v3) && !v4));
		if (inline) ImGui.SameLine(start + third);
		DrawIcon(25997);
		ImGui.PushStyleColor(ImGuiCol.Text, GuideTheme.Light ? GuideTheme.Rgb(0x374327) : new Vector4(.8f, .9f, 1, 1));
		bool num3 = num2 | ImGui.Checkbox("开启银宝箱", ref v3);
		ImGui.PopStyleColor();
		ImGui.EndDisabled();
		ImGui.BeginDisabled(FarmingTargetPolicy.LocksSilverBronze(farmingMode) || (((farmingMode == FarmingMode.Aetherpool) & v4) && !v3));
		if (inline) ImGui.SameLine(start + 2 * third);
		DrawIcon(25997);
		ImGui.PushStyleColor(ImGuiCol.Text, GuideTheme.Light ? GuideTheme.Rgb(0x814311) : new Vector4(1, .69f, .47f, 1));
		bool num4 = num3 | ImGui.Checkbox("开启铜宝箱", ref v4);
		ImGui.PopStyleColor();
		ImGui.EndDisabled();
		if (num4)
		{
			preferences.BandedEnabled = v;
			preferences.OpenGold = v2;
			preferences.OpenSilver = v3;
			preferences.OpenBronze = v4;
			_ddHost?.SetFarmingTargets(v, v2, v3, v4);
			_configuration.Save();
			_farmingError = null;
		}
		Section("开箱交互");
		ImGui.BeginDisabled(farmingMode == FarmingMode.HoardDiscovery);
		bool v5 = _configuration.AggressiveChestInteraction;
		if (ImGui.Checkbox("加强开箱交互##aggressiveChestInteraction", ref v5))
		{
			_configuration.AggressiveChestInteraction = v5;
			_configuration.Save();
		}
		ImGui.SameLine();
		ImGui.TextDisabled("(?)");
		if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
		{
			ImGui.BeginTooltip();
			ImGui.PushTextWrapPos(ImGui.GetFontSize() * 32f);
			ImGui.TextUnformatted("如果帧率较低或战斗中经常开箱失败，启用后会加强开箱交互，提高与自动输出或其他插件争用时的成功率。没有遇到此问题时，请勿开启。");
			ImGui.PopTextWrapPos();
			ImGui.EndTooltip();
		}
		ImGui.EndDisabled();
		ImGui.TextWrapped("仅在开箱经常卡住或失败时开启。若未遇到此问题，请保持关闭。");
		ImGui.EndDisabled();
	}

	private void DrawIntuition()
	{
		DrawIcon(27916);
		bool v5 = _configuration.PreferSightOverIntuition;
		if (ImGui.Checkbox("感知宝藏到手即用", ref v5))
		{
			_configuration.PreferSightOverIntuition = v5;
			_configuration.Save();
		}
		ImGui.TextWrapped("开启：挖宝模式下获得「感知宝藏」且本层仍有宝藏机会时，会立刻自动使用；关闭：不在中途到手即用，仅保留进层初始化、房间收尾与金箱溢满时的常规触发。");
	}
}
