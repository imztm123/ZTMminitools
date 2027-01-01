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
	private static string[]? _potionLabelsZh, _potionLabelsEn, _potionLabelsTw;
	private static string[] GenericRecoveryPotionLabels => L10n.English
		? (_potionLabelsEn ??= GenericRecoveryPotionCatalog.Options.Select(x => x.Name).ToArray())
		: L10n.Traditional ? (_potionLabelsTw ??= GenericRecoveryPotionCatalog.Options.Select(x => x.Name).ToArray())
		: (_potionLabelsZh ??= GenericRecoveryPotionCatalog.Options.Select(x => x.Name).ToArray());

	public void DrawGeneralAssistantSettings()
	{
		using var colors = new GuideTheme.ColorScope();
		DrawAssistant(true);
	}

	private void DrawAssistant(bool includeIntuition)
	{
		DrawRefreshCompanions();
		DrawBossMovementAssist();
		DrawDutyActivity();
		ImGui.BeginDisabled(ProgressionPauseLocked);
		try
		{
			DrawSupplySettings();
			DrawStrategySettings();
			DrawFoodOptions();
			DrawMovementOptions();
			if (includeIntuition) DrawIntuition();
		}
		finally { ImGui.EndDisabled(); }
	}

	private void DrawSupplySettings()
    {
			if (ImGui.GetContentRegionAvail().X >= Em * (L10n.English?43:39) &&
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
    }

	private void DrawBossMovementAssist()
	{
		Section(L10n.Text("自动位移","Automatic movement"));
		bool running = IsRunActive;
		bool enabled = running || _configuration.ManualBossMovement;
		ImGui.BeginDisabled(running);
		if (ImGui.Checkbox(L10n.Text("自动位移##bossOnly", "Automatic movement##bossOnly"), ref enabled) && !IsRunActive)
		{
			_configuration.ManualBossMovement = enabled;
			_configuration.Save();
		}
		ImGui.EndDisabled();
		WrapColor(MutedText, running
			? L10n.Text("自动探索期间始终开启。停止后恢复手打设置。","Automatic runs use movement. Your manual setting returns when the run ends.")
			: L10n.Text("手打时只在 Boss 层进战后辅助走位。请自行开怪、输出，普通层由你控制。手动移动时优先听从你的输入。",
				"Manual play: dodge only during boss fights. You pull, attack and play regular floors. Your movement takes priority."));
	}

	private void DrawFoodOptions()
	{
		Section(L10n.Text("自动进食", "Food"));
		bool enabled = _configuration.AutoUseFood;
		if (ImGui.Checkbox(L10n.Text("自动使用食物", "Auto-eat"), ref enabled))
		{
			_configuration.AutoUseFood = enabled;
			_configuration.Save();
		}
		var choices = _food.Choices();
		uint id = _configuration.FoodItemId;
		bool hq = _configuration.FoodIsHq;
		var selected = choices.FirstOrDefault(x => x.Id == id && x.Hq == hq);
		string preview = selected.Label ?? (AutoFoodHelper.Name(id) is { } name
			? (L10n.English ? $"{name}{(hq ? " HQ" : "")} (out of stock)" : $"{name}{(hq ? " HQ" : "")}" + L10n.Chinese("（无库存）")) : choices.Length == 0 ? L10n.Text("背包中没有可用食物", "No food in inventory") : L10n.Text("请选择背包中的食物", "Choose food from inventory"));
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
		ImGui.TextWrapped(L10n.Text("仅在深宫内生效。进本时没有「进食」或效果到期时自动吃一份，缺货不替换。", "Eat on entry if Well Fed is missing, then when it expires. No substitutions."));
		if (enabled && id != 0 && _currentInDeepDungeon && _food.Status.Length > 0)
			ImGui.TextUnformatted(_food.Status);
	}

	private void DrawPotions()
	{
		Section(L10n.Text("恢复药剂", "Potions"));
		if (!DungeonCatalog.TryGetByDungeonId(_dutyState?.DungeonId ?? 0, out var dungeon))
			DungeonCatalog.TryGetByDungeonId(_configuration.Farming.DungeonId, out dungeon);
		if (dungeon != null) DrawIcon(ItemManager.GetOrRegister(dungeon.RecoveryPotionItemId).Icon);
		bool v = _configuration.AutoUseRecoveryPotion;
		if (ImGui.Checkbox(L10n.Text("自动使用迷宫恢复药", "Use deep dungeon potions"), ref v))
		{
			_configuration.AutoUseRecoveryPotion = v;
			_configuration.Save();
		}
		int v2 = _configuration.RecoveryPotionHpThresholdPercent;
		ImGui.SetNextItemWidth(-Em * 5);
		float potionWidth = ImGui.CalcItemWidth();
		if (ImGui.SliderInt(L10n.Text("血量阈值##hp", "HP %##hp"), ref v2, 1, 99, "%d%%"))
		{
			_configuration.RecoveryPotionHpThresholdPercent = v2;
			_configuration.Save();
		}
		DrawFill(v2, 1, 99, potionWidth);
		if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip((L10n.English ? $"Use the dungeon potion below {v2}% HP" : L10n.Chinese($"当血量低于 {v2}% 时自动使用当前迷宫的恢复药剂")));
		GenericRecoveryPotionOption genericOption = GenericRecoveryPotionCatalog.GetOption(_configuration.GenericRecoveryPotionItemId);
		DrawIcon(ItemManager.GetOrRegister(genericOption.ItemId).Icon);
		bool v3 = _configuration.AutoUseGenericRecoveryPotion;
		if (ImGui.Checkbox((L10n.English ? $"Use {genericOption.Name}##autoUseGenericRecoveryPotion" : L10n.Chinese($"自动使用{genericOption.Name}##autoUseGenericRecoveryPotion")), ref v3))
		{
			_configuration.AutoUseGenericRecoveryPotion = v3;
			_configuration.Save();
		}
		ImGui.TextUnformatted(L10n.Text("通用恢复药选择", "General potion"));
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
		if (ImGui.SliderInt(L10n.Text("血量阈值##genericHp", "HP %##genericHp"), ref v4, 1, 99, "%d%%"))
		{
			_configuration.GenericRecoveryPotionHpThresholdPercent = v4;
			_configuration.Save();
		}
		DrawFill(v4, 1, 99, genericWidth);
		if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip((L10n.English ? $"Below {v4}% HP use {genericOption.Name} (HQ first)" : L10n.Chinese($"当血量低于 {v4}% 时使用{genericOption.Name}（优质品优先）")));
		ImGui.TextWrapped((L10n.English ? $"Below the threshold, use HQ {genericOption.Name} first." : L10n.Chinese($"血量低于阈值时使用，优先使用优质{genericOption.Name}。")));
		DrawPotionPresets();
	}

	private bool _editingPotionPreset;
	private string _potionPresetMessage = string.Empty;
	private double _potionPresetMessageUntil;

	private void DrawPotionPresets()
	{
		var s = _configuration;
		float spacing = ImGui.GetStyle().ItemSpacing.X;
		float width = (ImGui.GetContentRegionAvail().X - spacing * 3) / 4;
		bool twoRows=width<System.Math.Max(TextW(L10n.Text("自定义预设","Custom")),TextW(L10n.Text("应用预设","Apply")))+2*ImGui.GetStyle().FramePadding.X;
		if (twoRows) width=(ImGui.GetContentRegionAvail().X-spacing)*.5f;
		var size = new Vector2(width, ImGui.GetFrameHeight() * (twoRows ? 1.1f : 1.4f));
		bool compact = width < ImGui.CalcTextSize(L10n.Text("应用自定义预设", "Apply custom")).X + 2 * ImGui.GetStyle().FramePadding.X;
		ImGui.Spacing();
		ImGui.BeginDisabled(_editingPotionPreset);
		bool hoard = ImGui.Button(compact ? L10n.Text("挖宝", "Hoard") : L10n.Text("挖宝预设", "Hoard hunt"), size);
		ImGui.SameLine();
		bool climb = ImGui.Button(compact ? L10n.Text("下底", "Climb") : L10n.Text("下底预设", "Climb"), size);
		ImGui.EndDisabled();
		if (!twoRows) ImGui.SameLine();
		string edit = _editingPotionPreset ? L10n.Text("保存预设", "Save") : L10n.Text("自定义预设", "Custom");
		if (ImGui.Button(edit + "###editPotionPreset", size))
		{
			_editingPotionPreset = !_editingPotionPreset;
			if (!_editingPotionPreset)
			{
				s.SavePotionPreset();
				s.Save();
				_potionPresetMessage = L10n.Text("自定义预设设置成功。", "Custom preset saved.");
				_potionPresetMessageUntil = ImGui.GetTime() + 5;
			}
		}
		ImGui.SameLine();
		ImGui.BeginDisabled(_editingPotionPreset || !s.HasPotionPreset);
		bool apply = ImGui.Button(compact ? L10n.Text("应用预设", "Apply") : L10n.Text("应用自定义预设", "Apply custom"), size);
		ImGui.EndDisabled();
		if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
			ImGui.SetTooltip(s.HasPotionPreset
				? (L10n.English ? $"Dungeon {s.CustomDungeonPotionHp}% / General {s.CustomGeneralPotionHp}%" : L10n.Chinese($"迷宫恢复药 {s.CustomDungeonPotionHp}% / 通用恢复药 {s.CustomGeneralPotionHp}%"))
				: L10n.Text("请先保存自定义预设。", "Save a custom preset first."));
		if (hoard || climb || apply)
		{
			if (apply) s.ApplyCustomPotionPreset();
			else s.ApplyPotionPreset(hoard);
			s.Save();
			_potionPresetMessage = L10n.Text("请将通用恢复药设为目标迷宫掉落的恢复药或更高品质的恢复药。", "Select a general potion of the same or higher grade as the dungeon drops.");
			_potionPresetMessageUntil = ImGui.GetTime() + 10;
		}
		if (_editingPotionPreset)
			ImGui.TextWrapped(L10n.Text("调整上方两项血量阈值，再点击「保存预设」。", "Adjust both HP thresholds above, then click Save."));
		else if (_potionPresetMessage.Length > 0 && ImGui.GetTime() < _potionPresetMessageUntil)
			ImGui.TextWrapped(_potionPresetMessage);
	}

	private static readonly string[] MoveZh = ["死者宫殿","天之御柱","正统优雷卡","朝圣交错路"];
    private static readonly string[] MoveEn = ["Palace of the Dead","Heaven-on-High","Eureka Orthos","Pilgrim’s Traverse"];
    private int _movementEditor = -1;
    private void DrawMovementOptions()
	{
		Section(L10n.Text("移动辅助", "Movement"));
        bool instantTeleport = _configuration.InstantTeleportEnabled;
        if (ImGui.Checkbox(L10n.Text("即刻传送", "Instant teleport"), ref instantTeleport))
        {
            _configuration.InstantTeleportEnabled = instantTeleport;
            _configuration.Save();
        }
        ImGui.SameLine();
        DrawHelpMarker(L10n.Text("在野外手动使用以太之光，以及 DDH 自动前往入口时，尝试跳过水晶传送读条、立即完成。关闭后恢复游戏原始传送；客户端不支持时仍使用正常读条。",
            "Try to skip the aetheryte teleport cast for manual teleports and DDH entrance travel. Turn off to use the game's normal teleport flow; unsupported clients keep the normal cast."));
        if (instantTeleport && _instantTeleport?.IsUnavailable == true)
            WrapColor(WarningText, L10n.Text("即刻传送当前不可用，将使用正常传送。", "Instant teleport is unavailable; normal teleporting will be used."));
        ImGui.Separator();
        var separate = _configuration.SeparateMovement;
        if (ImGui.Button(separate ? L10n.Text("切回四宫共用", "Use shared settings") : L10n.Text("切换为分宫设置", "Use per-dungeon settings")))
        {
            separate = _configuration.SeparateMovement = !separate;
            if (separate) for (uint id=1; id<=4; id++) _configuration.MovementFor(id);
            _configuration.Save();
            _movementEditor = -1;
        }
		InlineIfFits(Em*13);
		if (separate)
        {
            if (_movementEditor < 0) _movementEditor = (int)System.Math.Clamp(
                _currentDeepDungeonState.IsValid && _currentDeepDungeonState.DungeonId > 0
                    ? _currentDeepDungeonState.DungeonId : _configuration.Farming.DungeonId,1u,4u) - 1;
            ImGui.SetNextItemWidth(Em * 13f);
            int available=TwTrace.Enabled && !PilgrimsTraverseAvailability.IsAvailable ? 3 : 4;
            if(_movementEditor>=available)_movementEditor=-1;
            ImGui.Combo("##movementArea",ref _movementEditor,L10n.Labels(MoveZh, MoveEn),available);
            if(_movementEditor<0) { WrapColor(MutedText,PtUnavailable); return; }
            WrapColor(MutedText,L10n.Text("只编辑所选迷宫。进本后按实际迷宫自动切换。","Edit the selected area. Runs use the actual dungeon."));
        }
        else ImGui.TextDisabled(L10n.Text("四宫共用", "Shared across dungeons"));
        var movement = _configuration.MovementFor(separate ? (uint)(_movementEditor+1) : 0);
        ImGui.TextWrapped(L10n.Text("战斗中临时启用：U 宫 80 层防击退和强制移动，妖宫 90 层仅防击退。脱战后恢复原设置。","In combat, EO 80 adds knockback protection and forced movement. PT 90 adds only knockback protection. Your settings resume after combat."));
		DrawIcon(GuideIcons.Sprint);
		bool v6 = movement.AutoSprint;
		if (ImGui.Checkbox(L10n.Text("自动冲刺（无冷却）", "Auto-sprint (no cooldown)"), ref v6))
		{
			movement.AutoSprint = v6;
            TwTrace.Emit("tw-assist-edit",new { setting="AutoSprint", enabled=v6, separate,
                editedArea=separate ? _movementEditor+1 : 0, liveArea=_currentDeepDungeonState.DungeonId,
                active=_configuration.InspectMovement().Selected.AutoSprint });
			_configuration.Save();
		}
		ImGui.SameLine();
		DrawHelpMarker(L10n.Text("深宫内自动循环使用冲刺并绕过冲刺冷却；读条、转场、动作锁、机制限制与既有冲刺状态下暂停。", "Repeatedly sprint in deep dungeons. Pauses during casts, transitions, animation locks, mechanics or an active sprint."));
		DrawAutoSprintSkipStatuses(movement);
        if (movement.AutoSprint && _autoSprint?.AutoUnavailable == true &&
            ReferenceEquals(movement, _configuration.InspectMovement().Selected))
            WrapColor(ErrorText, _autoSprint.StopMessage);
		DrawIcon(GuideIcons.Knockback);
		bool antiKnockback = movement.AntiKnockback;
		if (ImGui.Checkbox(L10n.Text("防击退", "Prevent knockback"), ref antiKnockback))
		{
			movement.AntiKnockback = antiKnockback;
			_configuration.Save();
		}
		ImGui.SameLine();
		DrawHelpMarker(L10n.Text("仅于深层迷宫内生效。\n部分机制可能需要正常位移，请自行斟酌使用。", "Deep dungeons only. Some mechanics require knockback."));
        if (_configuration.PilgrimKnockbackGuard && ReferenceEquals(movement,_configuration.InspectMovement().Selected)
            && _antiKnockback is { IsReady:true,IsScopeAllowed:true,IsUnavailable:false })
            WrapColor(SuccessText,L10n.Text("妖宫 90 层 · 临时防击退","PT 90 · Temporary knockback protection"));
		if (_antiKnockback?.IsUnavailable == true)
		{
			ImGui.TextColored(GuideTheme.Light ? GuideTheme.Rgb(0x912e1b) : new Vector4(0.95f, 0.45f, 0.45f, 1f), L10n.Text("尚未完成/不可用，请查看日志。", "Unavailable. Check logs."));
		}
		else if (movement.AntiKnockback && _antiKnockback != null && !_antiKnockback.IsReady)
		{
			ImGui.TextDisabled(L10n.Text("尚未完成/初始化中", "Initializing"));
		}
		else if (movement.AntiKnockback && _antiKnockback != null && !_antiKnockback.IsScopeAllowed)
		{
			ImGui.TextDisabled(L10n.Text("目前不在有效深层迷宫楼层", "Outside a deep dungeon floor"));
		}
		DrawGlyph(GuideArt.Glyph.Wing, GuideIcons.Speed);
		bool movementSpeed = movement.MovementSpeedEnabled;
		if (ImGui.Checkbox(L10n.Text("提高移动速度", "Increase movement speed"), ref movementSpeed))
		{
			movement.MovementSpeedEnabled = movementSpeed;
			_configuration.Save();
		}
		ImGui.SameLine();
		DrawHelpMarker(L10n.Text("如果不确定如何设置，建议直接使用默认值 0.70。网络稳定时，可以适当提高移速，找到适合自己的数值。数值过高可能导致位置回弹或导航过冲。仅在深层迷宫内生效。", "Start with 0.70. High values may cause rubber-banding or overshooting. Deep dungeons only."));
		ImGui.Indent();
		float movementSpeedIncrease = movement.MovementSpeedIncrease;
		ImGui.SetNextItemWidth(-Em * 12);
		float speedWidth = ImGui.CalcItemWidth();
		if (ImGui.SliderFloat(L10n.Text("移速增加##movement_speed_increase", "Speed boost##movement_speed_increase"), ref movementSpeedIncrease, 0f, 5f, "%.2f"))
		{
			movement.MovementSpeedIncrease = movementSpeedIncrease;
			_configuration.Save();
		}
		DrawFill(movementSpeedIncrease, 0, 5, speedWidth);
		ImGui.SameLine();
		if (ImGui.Button(L10n.Text("恢复默认##movement_speed_reset", "Reset##movement_speed_reset")))
		{
			movement.MovementSpeedIncrease = 0.70f;
			_configuration.Save();
		}
		if (_movementSpeed?.IsUnavailable == true)
		{
			ImGui.TextColored(GuideTheme.Light ? GuideTheme.Rgb(0x912e1b) : new Vector4(0.95f, 0.45f, 0.45f, 1f), L10n.Text("移速功能暂不可用，请查看日志。", "Speed control unavailable. Check logs."));
		}
		else if (movementSpeed && _movementSpeed != null && !_movementSpeed.IsReady)
		{
			ImGui.TextDisabled(L10n.Text("尚未完成/初始化中", "Initializing"));
		}
		else if (movementSpeed && _movementSpeed != null && !_movementSpeed.IsScopeAllowed && !(TwTrace.Enabled && _currentDeepDungeonState is { IsValid:true, IsInDuty:true, FloorKind:DeepDungeonFloorKind.Boss }))
		{
			ImGui.TextDisabled(L10n.Text("目前不在有效深层迷宫楼层", "Outside a deep dungeon floor"));
		}
		ImGui.Unindent();
		DrawIcon(GuideIcons.Forced);
		bool forceMovement = movement.ForceMovementEnabled;
		if (ImGui.Checkbox(L10n.Text("强制移动", "Forced movement"), ref forceMovement))
		{
			movement.ForceMovementEnabled = forceMovement;
            TwTrace.Emit("tw-assist-edit",new { setting="ForceMovementEnabled", enabled=forceMovement, separate,
                editedArea=separate ? _movementEditor+1 : 0, liveArea=_currentDeepDungeonState.DungeonId,
                active=_configuration.InspectMovement().Selected.ForceMovementEnabled });
			_configuration.Save();
		}
		ImGui.SameLine();
		DrawHelpMarker(L10n.Text("仅在深宫内生效。部分机制需要保持原地不动，请根据实际情况谨慎使用。", "Deep dungeons only. Some mechanics require standing still."));
		ImGui.TextDisabled(L10n.Text("仅在深宫内生效。部分机制需保持原地不动，请谨慎使用。", "Some mechanics require standing still."));
		if (_forceMovement?.IsUnavailable == true && (!TwTrace.Enabled || forceMovement || _configuration.UseForceMovement()))
		{
			ImGui.TextColored(GuideTheme.Light ? GuideTheme.Rgb(0x912e1b) : new Vector4(0.95f, 0.45f, 0.45f, 1f), TwTrace.Enabled ? L10n.Text("强制移动本次不可用，已保留设置。请先导出日志，关闭后重新开启可重试。","Forced movement unavailable. Settings retained. Export logs, then toggle off and on to retry.") : L10n.Text("强制移动暂不可用，请查看日志。", "Forced movement unavailable. Check logs."));
		}
		else if (forceMovement && _forceMovement != null && !_forceMovement.IsReady)
		{
			ImGui.TextDisabled(L10n.Text("尚未完成/初始化中", "Initializing"));
		}
		else if (forceMovement && _forceMovement != null && !_forceMovement.IsScopeAllowed)
		{
			ImGui.TextDisabled(L10n.Text("目前不在有效深层迷宫楼层", "Outside a deep dungeon floor"));
		}
        DrawAssistEvidence(!separate || (uint)(_movementEditor+1)==_currentDeepDungeonState.DungeonId);
		DrawSmartDiveTpOptions();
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

	private void DrawAutoSprintSkipStatuses(MovementOptions movement)
	{
		InlineIfFits(TextW(L10n.Text("冲刺跳过状态", "Skip sprint under these effects"))+Em*2);
		if (!ImGui.TreeNodeEx(L10n.Text("冲刺跳过状态", "Skip sprint under these effects"), ImGuiTreeNodeFlags.NoTreePushOnOpen))
		{
			return;
		}
		ImGui.Indent();
		ImGui.TextDisabled(L10n.Text("预设状态（固定）", "Built-in effects"));
		foreach (uint statusId in AutoSprintSkipStatuses.DefaultStatusIds)
		{
			ImGui.Text(FormatSprintStatus(statusId));
		}
		ImGui.Separator();
		ImGui.TextDisabled(L10n.Text("自定义状态编号", "Custom status IDs"));
		if (ImGui.InputText(L10n.Text("状态编号##autosprint_skip_input", "Status ID##autosprint_skip_input"), ref _autoSprintSkipInput, 12))
		{
			_autoSprintSkipMessage = string.Empty;
			_autoSprintSkipMessageIsError = false;
		}
		if (ImGui.SmallButton(L10n.Text("添加##autosprint_skip_add", "Add##autosprint_skip_add")))
		{
			if (!AutoSprintSkipStatuses.TryParse(_autoSprintSkipInput, out uint statusId))
			{
				_autoSprintSkipMessage = L10n.Text("请输入正整数 状态编号", "Enter a positive status ID");
				_autoSprintSkipMessageIsError = true;
			}
			else if (AutoSprintSkipStatuses.IsDefaultStatus(statusId) || movement.AutoSprintCustomSkipStatusIds.Contains(statusId))
			{
				_autoSprintSkipMessage = L10n.Text("此 状态编号 已存在", "Already listed");
				_autoSprintSkipMessageIsError = true;
			}
			else
			{
				movement.AutoSprintCustomSkipStatusIds.Add(statusId);
				_configuration.Save();
				_autoSprintSkipMessage = L10n.Text("已添加 ", "Added ") + FormatSprintStatus(statusId);
				_autoSprintSkipMessageIsError = false;
				_autoSprintSkipInput = string.Empty;
			}
		}
		List<uint> custom = movement.AutoSprintCustomSkipStatusIds;
		for (int i = custom.Count - 1; i >= 0; i--)
		{
			uint statusId = custom[i];
			ImGui.Text(FormatSprintStatus(statusId));
			ImGui.SameLine();
			if (ImGui.SmallButton(L10n.Text("删除##autosprint_skip_remove_", "Remove##autosprint_skip_remove_") + statusId))
			{
				custom.RemoveAt(i);
				_configuration.Save();
				_autoSprintSkipMessage = L10n.Text("已删除 ", "Removed ") + statusId;
				_autoSprintSkipMessageIsError = false;
			}
		}
		if (ImGui.Button(L10n.Text("恢复预设##autosprint_skip_reset", "Reset list##autosprint_skip_reset")))
		{
			movement.AutoSprintCustomSkipStatusIds.Clear();
			_configuration.Save();
			_autoSprintSkipInput = string.Empty;
			_autoSprintSkipMessage = L10n.Text("已恢复预设状态清单", "Default list restored");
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
