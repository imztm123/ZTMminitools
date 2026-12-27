// Parchment theme contrast adjustment, 2026-12-26.
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Items;
using DeepDungeon.Fsd.Dalamud.Runtime.Helpers;
using DeepDungeon.Fsd.Runtime;
using static DeepDungeon.Fsd.Dalamud.GuideTheme;

namespace DeepDungeon.Fsd.Dalamud;

internal partial class FsdEngine
{
	private static readonly string[] GenericRecoveryPotionLabels = GenericRecoveryPotionCatalog.Options.Select(option => option.Name).ToArray();

	public void DrawGeneralAssistantSettings()
	{
		using var colors = new GuideTheme.ColorScope();
		DrawAssistant(true);
	}

	private void DrawAssistant(bool includeIntuition)
	{
		DrawRefreshCompanions();
		ImGui.BeginDisabled(ProgressionPauseLocked);
		try
		{
			if (ImGui.GetContentRegionAvail().X >= Em * 32 &&
				ImGui.BeginTable("##potions", 2, ImGuiTableFlags.BordersInnerV))
			{
				try
				{
					ImGui.TableSetupColumn("##auto", ImGuiTableColumnFlags.WidthStretch, 1.7f);
					ImGui.TableSetupColumn("##stock", ImGuiTableColumnFlags.WidthStretch, 1f);
					ImGui.TableNextRow();
					ImGui.TableSetColumnIndex(0);
					DrawPotions();
					ImGui.TableSetColumnIndex(1);
					DrawPotionStock();
					DrawPotionWarnings();
				}
				finally { ImGui.EndTable(); }
			}
			else
			{
				DrawPotions();
				DrawPotionStock();
				DrawPotionWarnings();
			}
			DrawFoodOptions();
			DrawMovementOptions();
			if (includeIntuition) DrawIntuition();
		}
		finally { ImGui.EndDisabled(); }
	}

	private void DrawFoodOptions()
	{
		Section("自动进食");
		bool enabled = _configuration.AutoUseFood;
		if (ImGui.Checkbox("自动使用食物", ref enabled))
		{
			_configuration.AutoUseFood = enabled;
			_configuration.Save();
		}
		var choices = _food.Choices();
		uint id = _configuration.FoodItemId;
		bool hq = _configuration.FoodIsHq;
		var selected = choices.FirstOrDefault(x => x.Id == id && x.Hq == hq);
		string preview = selected.Label ?? (AutoFoodHelper.Name(id) is { } name
			? $"{name}{(hq ? " HQ" : "")}（无库存）" : choices.Length == 0 ? "背包中没有可用食物" : "请选择背包中的食物");
		ImGui.SetNextItemWidth(-1);
		if (ImGui.BeginCombo("##foodChoice", preview))
		{
			try
			{
				foreach (var item in choices)
				{
					if (!ImGui.Selectable($"{item.Label}##food{item.Id}_{item.Hq}", item == selected)) continue;
					_configuration.FoodItemId = item.Id;
					_configuration.FoodIsHq = item.Hq;
					_configuration.Save();
				}
			}
			finally { ImGui.EndCombo(); }
		}
		ImGui.TextWrapped("仅在深层迷宫内生效。「进食」消失后自动吃一份，缺货时不会改吃其他食物。");
	}

	private void DrawPotions()
	{
		Section("恢复药剂");
		if (!DungeonCatalog.TryGetByDungeonId(_dutyState?.DungeonId ?? 0, out var dungeon))
			DungeonCatalog.TryGetByDungeonId(_configuration.Farming.DungeonId, out dungeon);
		if (dungeon != null) DrawIcon(ItemManager.GetOrRegister(dungeon.RecoveryPotionItemId).Icon);
		bool v = _configuration.AutoUseRecoveryPotion;
		if (ImGui.Checkbox("自动使用迷宫恢复药", ref v))
		{
			_configuration.AutoUseRecoveryPotion = v;
			_configuration.Save();
		}
		int v2 = _configuration.RecoveryPotionHpThresholdPercent;
		ImGui.SetNextItemWidth(-Em * 5);
		float potionWidth = ImGui.CalcItemWidth();
		if (ImGui.SliderInt("血量阈值##hp", ref v2, 1, 99, "%d%%"))
		{
			_configuration.RecoveryPotionHpThresholdPercent = v2;
			_configuration.Save();
		}
		DrawFill(v2, 1, 99, potionWidth);
		if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip($"当血量低于 {v2}% 时自动使用当前迷宫的恢复药剂");
		GenericRecoveryPotionOption genericOption = GenericRecoveryPotionCatalog.GetOption(_configuration.GenericRecoveryPotionItemId);
		DrawIcon(ItemManager.GetOrRegister(genericOption.ItemId).Icon);
		bool v3 = _configuration.AutoUseGenericRecoveryPotion;
		if (ImGui.Checkbox($"自动使用{genericOption.Name}##autoUseGenericRecoveryPotion", ref v3))
		{
			_configuration.AutoUseGenericRecoveryPotion = v3;
			_configuration.Save();
		}
		ImGui.TextUnformatted("通用恢复药选择");
		int genericIndex = GenericRecoveryPotionCatalog.IndexOf(_configuration.GenericRecoveryPotionItemId);
		ImGui.SetNextItemWidth(-Em * 5);
		if (ImGui.Combo("##genericRecoveryPotion", ref genericIndex, GenericRecoveryPotionLabels, GenericRecoveryPotionLabels.Length))
		{
			_configuration.GenericRecoveryPotionItemId = GenericRecoveryPotionCatalog.Options[genericIndex].ItemId;
			_configuration.Save();
			genericOption = GenericRecoveryPotionCatalog.GetOption(_configuration.GenericRecoveryPotionItemId);
		}
		int v4 = _configuration.GenericRecoveryPotionHpThresholdPercent;
		ImGui.SetNextItemWidth(-Em * 5);
		float genericWidth = ImGui.CalcItemWidth();
		if (ImGui.SliderInt("血量阈值##genericHp", ref v4, 1, 99, "%d%%"))
		{
			_configuration.GenericRecoveryPotionHpThresholdPercent = v4;
			_configuration.Save();
		}
		DrawFill(v4, 1, 99, genericWidth);
		if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip($"当血量低于 {v4}% 时使用{genericOption.Name}（优质品优先）");
		ImGui.TextWrapped($"血量低于阈值时使用，优先使用优质{genericOption.Name}。");
	}

	private void DrawMovementOptions()
	{
		Section("移动辅助");
		DrawIcon(104);
		bool v6 = _configuration.AutoSprint;
		if (ImGui.Checkbox("自动冲刺（无冷却）", ref v6))
		{
			_configuration.AutoSprint = v6;
			_configuration.Save();
		}
		ImGui.SameLine();
		DrawHelpMarker("深宫内自动循环使用冲刺并绕过冲刺冷却；读条、转场、动作锁、机制限制与既有冲刺状态下暂停。");
		DrawAutoSprintSkipStatuses();
		DrawIcon(822);
		bool antiKnockback = _configuration.AntiKnockback;
		if (ImGui.Checkbox("防击退", ref antiKnockback))
		{
			_configuration.AntiKnockback = antiKnockback;
			_configuration.Save();
		}
		ImGui.SameLine();
		DrawHelpMarker("仅于深层迷宫内生效。\n部分机制可能需要正常位移，请自行斟酌使用。");
		if (_antiKnockback?.IsUnavailable == true)
		{
			ImGui.TextColored(GuideTheme.Light ? GuideTheme.Rgb(0x912e1b) : new Vector4(0.95f, 0.45f, 0.45f, 1f), "尚未完成/不可用，请查看日志。");
		}
		else if (_configuration.AntiKnockback && _antiKnockback != null && !_antiKnockback.IsReady)
		{
			ImGui.TextDisabled("尚未完成/初始化中");
		}
		else if (_configuration.AntiKnockback && _antiKnockback != null && !_antiKnockback.IsScopeAllowed)
		{
			ImGui.TextDisabled("目前不在有效深层迷宫楼层");
		}
		DrawIcon(2878);
		bool movementSpeed = _configuration.MovementSpeedEnabled;
		if (ImGui.Checkbox("提高移动速度", ref movementSpeed))
		{
			_configuration.MovementSpeedEnabled = movementSpeed;
			_configuration.Save();
		}
		ImGui.SameLine();
		DrawHelpMarker("如果不确定如何设置，建议直接使用默认值 0.70。网络稳定时，可以适当提高移速，找到适合自己的数值。数值过高可能导致位置回弹或导航过冲。仅在深层迷宫内生效。");
		ImGui.Indent();
		float movementSpeedIncrease = _configuration.MovementSpeedIncrease;
		ImGui.SetNextItemWidth(-Em * 12);
		float speedWidth = ImGui.CalcItemWidth();
		if (ImGui.SliderFloat("移速增加##movement_speed_increase", ref movementSpeedIncrease, 0f, 5f, "%.2f"))
		{
			_configuration.MovementSpeedIncrease = movementSpeedIncrease;
			_configuration.Save();
		}
		DrawFill(movementSpeedIncrease, 0, 5, speedWidth);
		ImGui.SameLine();
		if (ImGui.Button("恢复默认##movement_speed_reset"))
		{
			_configuration.MovementSpeedIncrease = 0.70f;
			_configuration.Save();
		}
		if (_movementSpeed?.IsUnavailable == true)
		{
			ImGui.TextColored(GuideTheme.Light ? GuideTheme.Rgb(0x912e1b) : new Vector4(0.95f, 0.45f, 0.45f, 1f), "移速功能暂不可用，请查看日志。");
		}
		else if (movementSpeed && _movementSpeed != null && !_movementSpeed.IsReady)
		{
			ImGui.TextDisabled("尚未完成/初始化中");
		}
		else if (movementSpeed && _movementSpeed != null && !_movementSpeed.IsScopeAllowed)
		{
			ImGui.TextDisabled("目前不在有效深层迷宫楼层");
		}
		ImGui.Unindent();
		DrawIcon(102);
		bool forceMovement = _configuration.ForceMovementEnabled;
		if (ImGui.Checkbox("强制移动", ref forceMovement))
		{
			_configuration.ForceMovementEnabled = forceMovement;
			_configuration.Save();
		}
		ImGui.SameLine();
		DrawHelpMarker("仅在深宫内生效。部分机制需要保持原地不动，请根据实际情况谨慎使用。");
		ImGui.TextDisabled("仅在深宫内生效。部分机制需保持原地不动，请谨慎使用。");
		if (_forceMovement?.IsUnavailable == true)
		{
			ImGui.TextColored(GuideTheme.Light ? GuideTheme.Rgb(0x912e1b) : new Vector4(0.95f, 0.45f, 0.45f, 1f), "强制移动暂不可用，请查看日志。");
		}
		else if (forceMovement && _forceMovement != null && !_forceMovement.IsReady)
		{
			ImGui.TextDisabled("尚未完成/初始化中");
		}
		else if (forceMovement && _forceMovement != null && !_forceMovement.IsScopeAllowed)
		{
			ImGui.TextDisabled("目前不在有效深层迷宫楼层");
		}
	}

	private static void DrawHelpMarker(string tooltip)
	{
		ImGui.TextDisabled("(?)");
		if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
		{
			ImGui.BeginTooltip();
			ImGui.PushTextWrapPos(Em * 26);
			ImGui.TextUnformatted(tooltip);
			ImGui.PopTextWrapPos();
			ImGui.EndTooltip();
		}
	}

	private void DrawAutoSprintSkipStatuses()
	{
		if (ImGui.GetContentRegionAvail().X > 30 * Em)
			ImGui.SameLine(ImGui.GetWindowWidth() - 13 * Em);
		if (!ImGui.TreeNodeEx("冲刺跳过状态", ImGuiTreeNodeFlags.NoTreePushOnOpen))
		{
			return;
		}
		ImGui.Indent();
		ImGui.TextDisabled("预设状态（固定）");
		foreach (uint statusId in AutoSprintSkipStatuses.DefaultStatusIds)
		{
			ImGui.Text(FormatSprintStatus(statusId));
		}
		ImGui.Separator();
		ImGui.TextDisabled("自定义状态编号");
		if (ImGui.InputText("状态编号##autosprint_skip_input", ref _autoSprintSkipInput, 12))
		{
			_autoSprintSkipMessage = string.Empty;
			_autoSprintSkipMessageIsError = false;
		}
		if (ImGui.SmallButton("添加##autosprint_skip_add"))
		{
			if (!AutoSprintSkipStatuses.TryParse(_autoSprintSkipInput, out uint statusId))
			{
				_autoSprintSkipMessage = "请输入正整数 状态编号";
				_autoSprintSkipMessageIsError = true;
			}
			else if (AutoSprintSkipStatuses.IsDefaultStatus(statusId) || _configuration.AutoSprintCustomSkipStatusIds.Contains(statusId))
			{
				_autoSprintSkipMessage = "此 状态编号 已存在";
				_autoSprintSkipMessageIsError = true;
			}
			else
			{
				_configuration.AutoSprintCustomSkipStatusIds.Add(statusId);
				_configuration.Save();
				_autoSprintSkipMessage = "已添加 " + FormatSprintStatus(statusId);
				_autoSprintSkipMessageIsError = false;
				_autoSprintSkipInput = string.Empty;
			}
		}
		List<uint> custom = _configuration.AutoSprintCustomSkipStatusIds;
		for (int i = custom.Count - 1; i >= 0; i--)
		{
			uint statusId = custom[i];
			ImGui.Text(FormatSprintStatus(statusId));
			ImGui.SameLine();
			if (ImGui.SmallButton("删除##autosprint_skip_remove_" + statusId))
			{
				custom.RemoveAt(i);
				_configuration.Save();
				_autoSprintSkipMessage = "已删除 " + statusId;
				_autoSprintSkipMessageIsError = false;
			}
		}
		if (ImGui.Button("恢复预设##autosprint_skip_reset"))
		{
			_configuration.AutoSprintCustomSkipStatusIds.Clear();
			_configuration.Save();
			_autoSprintSkipInput = string.Empty;
			_autoSprintSkipMessage = "已恢复预设状态清单";
			_autoSprintSkipMessageIsError = false;
		}
		if (_autoSprintSkipMessage.Length != 0)
		{
			if (_autoSprintSkipMessageIsError)
			{
				ImGui.TextColored(GuideTheme.Light ? GuideTheme.Rgb(0x912e1b) : new Vector4(0.95f, 0.45f, 0.45f, 1f), _autoSprintSkipMessage);
			}
			else
			{
				ImGui.TextWrapped(_autoSprintSkipMessage);
			}
		}
		ImGui.Unindent();
	}
}
