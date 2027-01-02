// Parchment theme contrast adjustment, 2026-12-26.
#nullable enable
#nullable disable warnings
// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-23.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Map;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.moveHelper;
using DeepDungeon.Fsd.Runtime;
using static DeepDungeon.Fsd.Dalamud.GuideTheme;

namespace DeepDungeon.Fsd.Dalamud;

internal partial class FsdEngine
{
	private void DrawFarmingSelection(bool running)
	{
		FarmingSettings farming = _configuration.Farming;
		if (_encounters is DeepDungeon.Fsd.Dalamud.Encounter.EncounterMechanicHost { OptionalWarning: { } warning })
            ImGui.TextWrapped(L10n.Text("机制事件输入不完整，建议手动接管。", "Mechanic input incomplete. Take over manually.") + " " + warning);
        uint[] dungeonIds = FarmingDungeonIds;
        string[] labels = DungeonLabelsFor(dungeonIds.Length == 4);
		int currentItem = Array.IndexOf(dungeonIds, farming.DungeonId);
		if (currentItem < 0) ImGui.TextWrapped(PtUnavailable);
		ImGui.BeginDisabled(running);
		DrawField(L10n.Text("探索地宫", "Dungeon"), GuideIcons.Dungeon);
		if (ImGui.Combo("##fsdDungeon", ref currentItem, labels, labels.Length))
		{
            SelectDungeon(farming,dungeonIds[Math.Clamp(currentItem,0,dungeonIds.Length-1)]);
		}
		ImGui.EndDisabled();
		if (currentItem < 0) return;
		FarmingMode[] availableModes = [FarmingMode.Hoard, FarmingMode.Aetherpool, FarmingMode.HoardDiscovery,
			FarmingMode.DeepProgression, FarmingMode.SpeedLeveling, FarmingMode.DeepProgression];
		int rushIndex = availableModes.Length - 1;
		string[] availableLabels = [.. FarmingModeLabels, L10n.Text("登顶速刷", "Summit Rush")];
		int teamStart = availableModes.Length;
		int teamRushIndex = teamStart + 2;
		availableModes = [.. availableModes, FarmingMode.DeepProgression, FarmingMode.Hoard, FarmingMode.DeepProgression];
		availableLabels = [.. availableLabels, L10n.Text("组队登顶", "Party Climb"), L10n.Text("组队挖宝", "Party Hoards"),
			L10n.Traditional ? "組隊快速登頂" : L10n.Text("组队快速登顶", "Party Summit Rush")];
		int currentModeIndex = Array.IndexOf(availableModes, farming.Mode);
		if (farming.IsRush(farming.Mode)) currentModeIndex = rushIndex;
		if (farming.TeamEnabled && farming.Mode is FarmingMode.DeepProgression or FarmingMode.Hoard)
			currentModeIndex = farming.IsRush(farming.Mode) ? teamRushIndex : teamStart + (farming.Mode == FarmingMode.Hoard ? 1 : 0);
		if (currentModeIndex < 0)
		{
			currentModeIndex = 0;
			farming.Mode = availableModes[0];
		}
		FarmingMode farmingMode = farming.Mode;
		ImGui.BeginDisabled(running);
		DrawField(L10n.Text("探索模式", "Mode"), GuideIcons.Mode);
		if (ImGui.Combo("##fsdMode", ref currentModeIndex, availableLabels, availableLabels.Length) & !running)
		{
			farmingMode = farming.Mode = availableModes[currentModeIndex];
			farming.SummitRush = currentModeIndex == rushIndex || currentModeIndex == teamRushIndex;
			farming.TeamEnabled = currentModeIndex >= teamStart;
			if (farming.Mode == FarmingMode.SpeedLeveling)
			{
				farming.NormalizeSpeedLevelingEntrance(farming.DungeonId);
			}
			else if (farming.Mode == FarmingMode.Hoard)
			{
				farming.NormalizeHoardEntrance(farming.DungeonId);
			}
			_configuration.Save();
			ClearStalePauseFeedback();
		}
		ImGui.EndDisabled();
        DrawModeOptions(farming,running);
    }

    private void DrawModeOptions(FarmingSettings farming,bool running)
    {
        FarmingMode farmingMode=farming.Mode;
		DrawClimbReminder(farmingMode);
		ImGui.BeginDisabled(running);
		if (farming.TeamEnabled)
		{
			bool summit = farmingMode == FarmingMode.DeepProgression;
			int role = (int)farming.PartyFor(farmingMode).Role;
			DrawField(L10n.Text("队伍职责", "Party role"), GuideIcons.Role);
			string[] roles = [L10n.Text("队长", "Leader"), L10n.Text("队员", "Member")];
			if (ImGui.Combo("##teamRole", ref role, roles, roles.Length))
			{
				if (summit) farming.SummitRole = (FixedPartyRole)role;
				else farming.TreasureRole = (FixedPartyRole)role;
				_configuration.Save();
			}
			if (summit)
            {
                WrapColor(MutedText,L10n.Text("固定队支持2–4人，可选远敏、法系和治疗。",
                    "2–4 ranged players or healers. Match the mode and in-game leader."));
                WrapColor(MutedText,L10n.Text("全员模式一致，队长负责开箱和共享道具。",
                    "Everyone fights. The leader handles coffers and shared items."));
            }
            else
            {
                ImGui.TextWrapped(L10n.Text("固定队 2–4 人，全员选择相同模式和层段，职责与游戏队长一致。通过小队频道确认就绪。",
                    "Fixed party of 2–4. Match mode, floors and in-game leader. Ready checks use party chat."));
                ImGui.TextWrapped(L10n.Text("不限职业。队长使用「感知宝藏」或 Palantir 寻宝，队员清怪、分区探图并开箱。近战保持地面战斗。",
                    "All jobs. The leader tracks treasure with Intuition or Palantir. Members explore, fight and open coffers. Melee jobs stay on the ground."));
            }
		}
		switch (farmingMode)
		{
			case FarmingMode.Hoard:
				{
                    if (DrawHoardMethod(farming)) break;
					if (farming.DungeonId == 4u)
					{
						int currentItem3 = _fsfScenarioIndex;
						DrawField(L10n.Text("起始层段", "Start floor"), GuideIcons.Floor);
						if (ImGui.Combo("##fsdFloorset", ref currentItem3, HoardFloorsetLabels, HoardFloorsetLabels.Length))
						{
							_fsfScenarioIndex = currentItem3;
							_configuration.NecromancerFsdScenarioIndex = currentItem3;
							farming.HoardStartFloor = currentItem3 switch { 0 => 21, 1 => 31, 2 => 71, _ => 21 };
							_configuration.Save();
							ClearStalePauseFeedback();
						}
						DrawHoardDifficulty(farming.DungeonId,_fsfScenarioIndex switch {1=>31,2=>71,_=>21},farming.TeamEnabled);
                        if (_fsfScenarioIndex == 2)
						{
							ImGui.PushStyleColor(ImGuiCol.Text, GuideTheme.Light ? GuideTheme.Rgb(0x814311) : new Vector4(1f, 0.65f, 0.15f, 1f));
							ImGui.TextWrapped(L10n.Text("提示：71–80 层效率很差，非满强化翻车机率高，慎选。", "Floors 71–80 are inefficient and risky without max aetherpool."));
							ImGui.PopStyleColor();
						}
					}
					else
					{
						IReadOnlyList<int> hoardEntries = HoardEntryPolicy.GetEntryFloors(farming.DungeonId);
						string[] hoardEntryLabels = new string[hoardEntries.Count];
						int currentHoardIndex = 0;
						int selectedHoardFloor = farming.NormalizeHoardEntrance(farming.DungeonId);
						for (int i = 0; i < hoardEntries.Count; i++)
						{
							hoardEntryLabels[i] = L10n.English ? $"Floors {hoardEntries[i]}–{hoardEntries[i] + 9}" : L10n.Chinese(HoardEntryPolicy.GetEntryLabel(hoardEntries[i]));
							if (hoardEntries[i] == selectedHoardFloor)
							{
								currentHoardIndex = i;
							}
						}
						DrawField(L10n.Text("起始层段", "Start floor"), GuideIcons.Floor);
						if (ImGui.Combo("##fsdHoardEntry", ref currentHoardIndex, hoardEntryLabels, hoardEntryLabels.Length))
						{
							farming.HoardStartFloor = hoardEntries[currentHoardIndex];
							_configuration.Save();
							ClearStalePauseFeedback();
						}
						ImGui.TextWrapped(farming.TeamEnabled
							? L10n.Text("新建存档反复刷所选 10 层，通关后自动删档重开。", "Repeat the selected 10 floors. Delete the save after clearing and start again.")
							: _configuration.SearchHoardWithIntuitionOnly
                                ? L10n.Text("仅在感知宝藏生效后寻找埋藏宝藏，不盲踩。通关后重开所选层段。","Search only with Intuition, without blind probing. Repeat the selected set after clearing.")
                                : L10n.Text("新建存档反复刷所选 10 层挖宝：使用 Palantir 地图点位盲踩并配合「感知宝藏」（可在「寻宝」页选择到手即用或原生常规判定）；通关后自动删档重开。", "Repeat 10 floors with Palantir and Intuition. Configure Intuition under Loot. The save is deleted after clearing."));
						ImGui.PushStyleColor(ImGuiCol.Text, GuideTheme.Light ? GuideTheme.Rgb(0x665638) : new Vector4(.75f, .76f, .86f, 1f));
						ImGui.TextWrapped(L10n.Text("全职业开放并走常规避障；使用近战职业时请勿开启偏移。", "All jobs. Standard routing. Disable height offset for melee jobs."));
						ImGui.PopStyleColor();
					}
					break;
				}
			case FarmingMode.Aetherpool:
				ImGui.TextWrapped(L10n.Text("本模式主要开铜宝箱刷保底陶片。想提升聚魔装备的强化等级，请切换到「速刷练级」，在「寻宝」页自行勾选要开的宝箱。", "Open bronze chests for guaranteed shards. To raise aetherpool, use Leveling and choose chests under Loot."));
				ImGui.TextWrapped(farming.DungeonId == 4
					? L10n.Text("请准备一份备有较多跳层松杜香的存档，起始层段不限。", "Prepare a save with plenty of floor skips. Any starting floor works.")
					: L10n.Text("请仅保留一份可进入的准备存档。按「寻宝」页设置开箱，完成后退本复用存档。", "Keep one usable save. Open selected chests, leave and reuse the save."));
				break;
			case FarmingMode.HoardDiscovery:
				ImGui.TextWrapped(L10n.Text("请准备一份至少持有一个「感知宝藏」的存档（四宫通用，任意非 Boss 层段均可）。进本仅使用「感知宝藏」（必要时配合「魔法效果解除」和「全景」），不乱用其他魔陶器、不开普通箱、不打怪；踩出宝藏或确认无宝藏后自动退本重进循环。", "Prepare a non-boss save with Intuition. Use Intuition and, if needed, Serenity and Sight. Skip combat and regular chests. Leave and repeat after finding a hoard or confirming none."));
				break;
			case FarmingMode.DeepProgression:
				{
					if (farming.TeamEnabled) break;
					if (_ddHost?.ActiveFarming?.Session is { Plan.IsSavedClimb: true } climb)
					{
						int current = _currentDeepDungeonState.IsInDuty ? _currentDeepDungeonState.Floor : climb.NextFloor;
						string slot = climb.OwnedSlot < 0 ? L10n.Text("按层数匹配", "Match by floor")
							: L10n.Text($"存档 {climb.OwnedSlot + 1}", $"Save {climb.OwnedSlot + 1}");
						ImGui.TextWrapped(L10n.Text($"接手登顶中 · {slot} · 第 {current} 层 > 第 {climb.Plan.MaxFloor} 层 · 保留原档",
							$"Climbing from save · {slot} · F{current} > F{climb.Plan.MaxFloor} · Save preserved"));
						break;
					}
					if (farming.IsRush(farmingMode))
					{
						ImGui.TextWrapped((L10n.English ? $"Start a new save on floor {FarmingPlan.SummitEntry(farming.DungeonId)} and climb to {(farming.DungeonId == 1 ? 200 : 100)} for the guaranteed reward. Each clear counts as one loop." : L10n.Chinese($"从最高入口第 {FarmingPlan.SummitEntry(farming.DungeonId)} 层新建存档，连续攻略至第 {(farming.DungeonId == 1 ? 200 : 100)} 层，刷取登顶保底奖励。每次登顶计一轮，按循环设置重开。")));
						ImGui.TextWrapped(L10n.Text("沿用死灵术士的战斗策略。请先解锁最高入口并留出空存档槽。", "Uses solo climb combat. Unlock the highest entrance and leave a save slot free."));
						DrawSavedClimbButton(besideEmergency: false);
						break;
					}
					ImGui.TextWrapped(L10n.Text("尽量选择范围技能少的职业，并在 ACR 中关闭所有 AOE 技能，避免误拉其他怪物。", "Choose a job with few area attacks and disable all AoE skills in your rotation plugin to avoid extra pulls."));
					if (farming.DungeonId == 3)
						ImGui.TextWrapped(L10n.Text("正统优雷卡难度较高，首推黑魔法师。全程使用单体输出，减少额外仇恨，提高通关成功率。", "Black Mage is recommended for Eureka Orthos. Stick to single-target attacks to minimize extra pulls and improve your chances of clearing."));
					if (farming.DungeonId == 3)
						ImGui.TextWrapped(L10n.Text("请同时开启「自动偏移」和「灵活动态偏移」。正统优雷卡地图较为特殊，建议探索期间有人值守。", "Enable both Auto Offset and Dynamic Offset. Eureka Orthos has unusual terrain. Stay nearby to supervise the run."));
					if (farming.DungeonId == 1) ImGui.TextWrapped(L10n.Text("默认只开金宝箱，如需强化可在「寻宝」页开启银宝箱。", "Gold chests only by default. Enable silver chests under Loot to raise aetherpool."));
					bool emergencyEnabled = farming.DeepProgressionEmergencyTakeoverEnabled;
					if (ImGui.Checkbox(L10n.Text("紧急接手（仅打本组）", "Take over this set only"), ref emergencyEnabled))
					{
						farming.DeepProgressionEmergencyTakeoverEnabled = emergencyEnabled;
						_configuration.Save();
						ClearStalePauseFeedback();
					}
					DrawSavedClimbButton(besideEmergency: true);
					if (farming.DeepProgressionEmergencyTakeoverEnabled)
					{
                        if (_configuration.Strategies is { Smart: false, Rules.Count: 0, Saved.Count: > 0 })
                            ImGui.TextWrapped(L10n.Text("紧急接手将按默认道具策略运行。当前自定义规则为 0 条，请在「辅助 > 预设管理与分享」中应用预设。",
                                "Takeover will use default item behavior. No custom rules are active. Apply a preset under Assist > Manage and share presets."));
						if (_currentInDeepDungeon && _currentDeepDungeonState.IsValid && _currentDeepDungeonState.IsInDuty && _currentDeepDungeonState.Floor > 0)
						{
							string liveDungeonName = _currentDeepDungeonState.DungeonId switch
							{
								1u => L10n.Text("死者宫殿", "Palace of the Dead"),
								2u => L10n.Text("天之御柱", "Heaven-on-High"),
								3u => L10n.Text("正统优雷卡", "Eureka Orthos"),
								_ => L10n.Text("朝圣交错路", "Pilgrim's Traverse"),
							};
							int segStart = EmergencyTakeoverPolicy.GetSegmentStartFloor(_currentDeepDungeonState.Floor);
							int segEnd = EmergencyTakeoverPolicy.GetSegmentEndFloor(_currentDeepDungeonState.Floor);
							ImGui.PushStyleColor(ImGuiCol.Text, GuideTheme.Light ? GuideTheme.Rgb(0x374327) : new Vector4(0.45f, 0.90f, 0.55f, 1f));
							ImGui.TextWrapped((L10n.English ? $"{liveDungeonName} · Floor {_currentDeepDungeonState.Floor}. Finish floors {segStart}–{segEnd} and leave. Keep the save and stop." : L10n.Chinese($"已检测到当前副本：{liveDungeonName} · 第 {_currentDeepDungeonState.Floor} 层（将按死灵术士逻辑打完 {segStart}–{segEnd} 层后自动退本停止，不删档、不自动进下一层）。")));
							ImGui.PopStyleColor();
						}
						else
						{
							ImGui.PushStyleColor(ImGuiCol.Text, GuideTheme.Light ? GuideTheme.Rgb(0x665638) : new Vector4(.75f, .76f, .86f, 1f));
							ImGui.TextWrapped(L10n.Text("请先手动从需要接管的存档进入深层迷宫副本内（普通层或 Boss 层均可），进入后再点击下方「紧急接手」；打完当前 10 层或 Boss 层后自动退本停止，不删档、不自动进入下一层。", "Enter the save manually, then select Take Over. Finish the current set, leave and stop without deleting the save."));
							ImGui.PopStyleColor();
						}
					}
					break;
				}
			case FarmingMode.SpeedLeveling:
				{
					IReadOnlyList<int> entries = SpeedLevelingPolicy.GetEntryFloors(farming.DungeonId);
					string[] entryLabels = new string[entries.Count];
					int currentEntryIndex = 0;
					int selectedEntryFloor = farming.NormalizeSpeedLevelingEntrance(farming.DungeonId);
					for (int i = 0; i < entries.Count; i++)
					{
						entryLabels[i] = L10n.English ? $"Floors {entries[i]}–{entries[i] + 9}" : L10n.Chinese(SpeedLevelingPolicy.GetEntryLabel(entries[i]));
						if (entries[i] == selectedEntryFloor)
						{
							currentEntryIndex = i;
						}
					}
					DrawField(L10n.Text("起始层段", "Start floor"), GuideIcons.Floor);
					if (ImGui.Combo("##fsdSpeedEntry", ref currentEntryIndex, entryLabels, entryLabels.Length))
					{
						farming.SpeedLevelingStartFloor = entries[currentEntryIndex];
						_configuration.Save();
						ClearStalePauseFeedback();
					}
					ImGui.Spacing();
					ImGui.BeginDisabled(running);
					bool fixedPartyEnabled = farming.SpeedLevelingFixedPartyEnabled;
					if (ImGui.Checkbox(L10n.Text("固定队模式（仅速刷练级）", "Fixed party (Leveling only)"), ref fixedPartyEnabled))
					{
						farming.SpeedLevelingFixedPartyEnabled = fixedPartyEnabled;
						_configuration.Save();
					}
					if (farming.SpeedLevelingFixedPartyEnabled)
					{
						int roleIndex = (int)farming.SpeedLevelingFixedPartyRole;
						string[] roleLabels = new[] { L10n.Text("队长", "Leader"), L10n.Text("队员", "Member") };
						DrawField(L10n.Text("队伍职责", "Party role"), GuideIcons.Role);
						if (ImGui.Combo("##fsdFixedPartyRole", ref roleIndex, roleLabels, roleLabels.Length))
						{
							farming.SpeedLevelingFixedPartyRole = (FixedPartyRole)roleIndex;
							_configuration.Save();
						}
						string fixedPartyItemTerm = DungeonTerminology.SpecialItemTerm(farming.DungeonId);
						ImGui.TextWrapped((L10n.English ? $"The leader queues, waits for members and repeats after deleting saves. Members accept entry, wait at transitions and return to the lobby. Only the leader uses shared items. Members can use personal potions." : L10n.Chinese($"队长负责固定队排本、等待队员就绪并退本删档后循环；队员只确认进本、等待过层、退本删档后在大厅待命。队员禁用所有{fixedPartyItemTerm}的自动使用，保留个人回血药水。")));
					}
					ImGui.EndDisabled();
					ImGui.TextWrapped(L10n.Text("新建存档反复刷所选 10 层，不挖宝，金/银/铜箱可在「寻宝」页自由勾选（默认开金银箱）；打完或团灭自动删档重开（连续失败 3 次自动停止）。", "Repeat 10 floors without digging. Choose chest types under Loot. Delete the save after a clear or wipe. Stop after three consecutive failures."));
					ImGui.PushStyleColor(ImGuiCol.Text, GuideTheme.Light ? GuideTheme.Rgb(0x665638) : new Vector4(.75f, .76f, .86f, 1f));
					ImGui.TextWrapped(L10n.Text("本模式不限制职业，全程走常规避障；使用近战职业时请勿开启偏移。", "All jobs. Use normal routing and disable offset for melee jobs."));
					if (farming.DungeonId == 1u || farming.DungeonId == 2u)
					{
						ImGui.TextWrapped(L10n.Text("死宫/天宫 10 层与 60 层首次实机建议留意 Boss 机制表现。", "Watch boss mechanics on floors 10 and 60 of PotD and HoH on your first run."));
					}
					ImGui.PopStyleColor();
					break;
				}
		}
		if (farmingMode == FarmingMode.Hoard)
			ImGui.TextWrapped(L10n.Text("挖宝需要频繁移动、反复踩点，容易打断读条。推荐使用远敏职业（机工士、吟游诗人、舞者）。", "Frequent movement while locating hoards can interrupt casts. Physical ranged jobs (MCH, BRD, DNC) are recommended."));
		if (farmingMode!=FarmingMode.DeepProgression && (farming.TeamEnabled || (farmingMode == FarmingMode.SpeedLeveling && farming.SpeedLevelingFixedPartyEnabled)))
		{
			ImGui.TextWrapped(L10n.Text("共享道具仅由队长使用。推荐队长选机工士，队员选吟游诗人或舞者，方便队长稳住第一仇恨，并使用防御强化道具承伤。", "Only the leader uses shared items. Consider an MCH leader with BRD or DNC members to help the leader hold aggro and use Steel."));
		}
		ImGui.EndDisabled();
	}

    private static string PartyRepeatHint(FarmingPreferences preferences) =>
        preferences.Infinite || preferences.Cycles>1
            ? L10n.Text("全员次数须一致。全队领奖后才重开。\n仅重置本轮新档，末轮保档。",
                "Match limits. After everyone claims the reward, reset only the new save for another climb. Keep the last save.")
            : L10n.Text("全员次数须一致，每人留一个空槽。登顶后保档。","Match limits and leave one free slot each. One climb, then keep the save.");

    // One row in a wide panel, two on narrow screens. Keep the last count
    // when switching back from Unlimited. A takeover has its own local copy.
    private static bool DrawRepeatLimit(string id,ref int count,ref bool unlimited)
    {
        ImGui.PushID(id);
        try
        {
            float gap=ImGui.GetStyle().ItemSpacing.X;
            float width=ImGui.GetContentRegionAvail().X;
            string finite=L10n.Text("指定次数","Set count");
            string forever=L10n.Text("无限循环","Unlimited");
            float button=MathF.Max(TextW(finite),TextW(forever))+Em*1.65f;
            float input=8.5f*Em;
            bool stack=width<2*button+2*gap+input;
            float w=MathF.Max(1,(width-(stack ? gap : input+2*gap))*.5f);
            bool left=Bevel("##limited",finite,w,!unlimited,true);
            ImGui.SameLine();
            bool right=Bevel("##forever",forever,w,unlimited,true);
            bool changed=left && unlimited || right && !unlimited;
            if(changed) unlimited=right;
            if (!stack) ImGui.SameLine();
            float top=ImGui.GetCursorPosY();
            if (!stack) ImGui.SetCursorPosY(top+MathF.Max(0,(Em*1.85f-ImGui.GetFrameHeight())*.5f));
            if (unlimited)
            {
                ImGui.TextColored(SuccessText,L10n.Text("不限轮数","No limit"));
            }
            else
            {
                ImGui.SetNextItemWidth(stack?width:input);
                if (ImGui.InputInt("##cycles",ref count,1,10))
                {
                    count=Math.Max(1,count);
                    changed=true;
                }
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip(L10n.Text("包含本轮。点击数字直接输入，或用减号、加号调整。",
                        "Includes this run. Enter a number or use the minus and plus buttons."));
            }
            return changed;
        }
        finally { ImGui.PopID(); }
    }

    private void DrawCycleOptions(FarmingPreferences preferences)
    {
        Section(L10n.Text("循环探索","Repeat"));
        var live=_ddHost is {FsdActive:true} ? _ddHost : null;
        bool unlimited=live?.Infinite ?? preferences.Infinite;
        int count=live?.TargetLoops ?? preferences.Cycles;
        if (!DrawRepeatLimit("runRepeat",ref count,ref unlimited)) return;
        preferences.Cycles=Math.Max(1,count);
        preferences.Infinite=unlimited;
        _configuration.Save();
        _ddHost?.SetCycleTargets(preferences.Cycles,unlimited);
    }

	private void DrawExplore(bool running, bool inDungeon, ILiveFloorMaps live)
	{
		DrawRefreshCompanions();

        bool busy=running || IsRunActive;
        bool resumeLocked=ProgressionPauseLocked;
        if(!busy && !resumeLocked) GuideToggle();
        int renderedStep=_guideStep;
        var f=_configuration.Farming;
        bool quick=_configuration.QuickRunSetup;
        bool allowed=Array.IndexOf(FarmingDungeonIds,f.DungeonId)>=0;
        if(!allowed && !quick && !busy && !resumeLocked) _guideStep=0;
        if(busy || resumeLocked)
        {
            WrapColor(Gold,GuidePlanCaption());
            if(ImGui.CollapsingHeader(L10n.Text("查看运行设置","Run options")))DrawFarmingSelection(true);
        }
        else if(quick) DrawFarmingSelection(false);
        else if(_guideStep==0)
        {
            if (_encounters is DeepDungeon.Fsd.Dalamud.Encounter.EncounterMechanicHost { OptionalWarning: { } warning })
                WrapColor(WarningText,warning);
            ChooseGoal();
        }
        else if(_guideStep==1) GuideDetails();
        allowed=Array.IndexOf(FarmingDungeonIds,f.DungeonId)>=0;
        FarmingMode farmingMode=f.Mode;
        bool choosing=quick || renderedStep==1;
        if (!busy && !resumeLocked && !quick && allowed && renderedStep==2)
            ReviewGuide(f, f.GetPreferences(_configuration, farmingMode));
        else if (allowed && (busy || resumeLocked || choosing))
        {
            var preferences=f.GetPreferences(_configuration, farmingMode);
		ImGui.BeginDisabled(ProgressionPauseLocked);
		if (_ddHost is { FsdActive:true, ActiveFarming: { Directed:true } activeHunt })
            DrawTargetProgress(activeHunt.Session);
        else if (farmingMode==FarmingMode.Hoard && _configuration.Farming.DirectedHoard)
        {
            ImGui.BeginDisabled(running);
            DrawHoardStop(_configuration.Farming);
            ImGui.EndDisabled();
        }
        else if (!GuidedRun.Emergency(f) || _ddHost?.ActiveFarming?.Session.Plan.IsSavedClimb==true || _checkpoint?.Plan.IsSavedClimb==true)
        {
            var livePlan=_ddHost?.ActiveFarming?.Session.Plan ?? _checkpoint?.Plan;
            bool locked=livePlan!=null && (livePlan.IsSavedClimb || livePlan.ClimbSeries ||
                livePlan.IsTeam && livePlan.Mode==FarmingMode.DeepProgression);
            if (locked)
            {
                Section(L10n.Text("循环探索","Repeat"));
                int completed=_ddHost?.FsdActive==true?_ddHost.CompletedLoops:_checkpoint?.CompletedCycles??0;
                string limit=livePlan!.Infinite ? L10n.Text("无限循环","Unlimited") :
                    L10n.Text($"共 {livePlan.TargetCycles} 轮",$"{livePlan.TargetCycles} total");
                WrapColor(SuccessText,L10n.Text($"{limit} · 已完成 {completed} 轮 · 本次计划已锁定",
                    $"{limit} · {completed} complete · Plan locked"));
                if(livePlan.IsSavedClimb)
                    WrapColor(MutedText,L10n.Text("本轮保留原档。","This save will be kept."));
            }
            else
            {
                DrawCycleOptions(preferences);
                if(f.TeamEnabled && farmingMode==FarmingMode.DeepProgression)
                    WrapColor(MutedText,PartyRepeatHint(preferences));
            }
        }
		ImGui.EndDisabled();

            if(!busy && !resumeLocked)
            {
                if(!(f.Mode==FarmingMode.Hoard && f.DirectedHoard) && !(f.TeamEnabled && f.Mode==FarmingMode.DeepProgression))
                    WrapColor(Gold,GuidedRun.Route(f));
                if(!quick) LobbyLinks();
                GuideLinks();
                if(!quick)
                {
                    float half=(ImGui.GetContentRegionAvail().X-ImGui.GetStyle().ItemSpacing.X)*.5f;
                    if(Bevel("##planBack",L10n.Text("上一步","Back"),half))GuideStep(0);
                    ImGui.SameLine();
                    if(Bevel("##planNext",L10n.Text("下一步 · 出发核对","Next · Review"),half,true))GuideStep(2);
                }
            }
        }
        bool showStart=GuidedRun.ShowAction(quick,renderedStep,busy,resumeLocked) && (allowed || busy || resumeLocked);
        ImGui.Spacing();
        if (!(f.TeamEnabled && f.Mode==FarmingMode.DeepProgression && !busy && !resumeLocked) &&
            !ManualInterventionActive) ImGui.Separator();
        string folderLabel = L10n.Text("打开快照目录", "Snapshots");
		float spacing = ImGui.GetStyle().ItemSpacing.X;
		float folderW = ImGui.CalcTextSize(folderLabel).X + ImGui.GetStyle().FramePadding.X * 2f;
		bool stackActions=ImGui.GetContentRegionAvail().X<folderW+spacing*3+Em*(L10n.English?22:18);
		float w = stackActions ? (ImGui.GetContentRegionAvail().X-spacing)*.5f :
			(ImGui.GetContentRegionAvail().X - folderW - spacing * 3f) / 3f;
		bool active = _ddHost?.FsdActive ?? false;
		bool emergencyTakeoverMode = !_configuration.Farming.TeamEnabled && !_configuration.Farming.IsRush(farmingMode) && farmingMode == FarmingMode.DeepProgression && _configuration.Farming.DeepProgressionEmergencyTakeoverEnabled && !ProgressionPauseLocked;
		bool travelStart = !active && !inDungeon && !emergencyTakeoverMode && !ProgressionPauseLocked;
        string palantirBlock = GetPalantirStartupBlockMessage();
		ImGui.Spacing();
		bool startDisabled = emergencyTakeoverMode
			? (active || !inDungeon || _bridgeLeaveDutyContext != null || _bridgeDeleteSaveContext != null || _bridgeDeleteSaveFlow != null || palantirBlock != null)
			: ((active | inDungeon) || _bridgeLeaveDutyContext != null || _bridgeDeleteSaveContext != null || _bridgeDeleteSaveFlow != null || palantirBlock != null);
        bool partyChoice=!busy && !resumeLocked && allowed && f.TeamEnabled &&
            farmingMode==FarmingMode.DeepProgression && (showStart || inDungeon);
        bool pairControls=partyChoice || showStart && active && (inDungeon || ManualInterventionActive);
        if (pairControls) w=(ImGui.GetContentRegionAvail().X-spacing)/2;
        if (partyChoice)
        {
            DrawPartyStart(inDungeon,ImGui.GetContentRegionAvail().X,palantirBlock);
            ImGui.Spacing();
        }
        else if(showStart)
        {
        if (pairControls)
        {
            DrawControlState();
            DrawManualControl(w);
        }
        else
        {
        ImGui.BeginDisabled(startDisabled);
		string primaryButtonLabel = ProgressionPauseLocked ? L10n.Text("继续探索", "Resume") : (emergencyTakeoverMode ? L10n.Text("紧急接手", "Take Over") : L10n.Text("开始探索", "Start"));
		if (Bevel("##fsf_start_top", primaryButtonLabel, w, true))
		{
			try
			{
				FsdControlResult fsdControlResult = ProgressionPauseLocked
					? ResumeProgression()
					: (emergencyTakeoverMode ? StartEmergencyTakeover() : StartSelectedFarming(new FsdStartRequest()));
                _farmingError = (fsdControlResult.Ok ? null : fsdControlResult.Error);
				if (!fsdControlResult.Ok)
				{
					Service.Log.Warning("[Necromancer] DDH start rejected: " + fsdControlResult.Error);
				}
			}
			catch (Exception value)
			{
				Service.Log.Error($"[Necromancer] FSF start failed: {value}");
			}
		}
		ImGui.EndDisabled();
		DrawClimbReminder(farmingMode,travelStart ? TravelTooltip() : null);
        }
		ImGui.SameLine();
		ImGui.BeginDisabled(!active);
		if (Bevel("##fsf_stop_top", L10n.Text("停止探索", "Stop"), w))
		{
			StopFullSelfDelving();
		}
		ImGui.EndDisabled();
		DrawStopWarning();
		if (!stackActions && !pairControls) ImGui.SameLine();
        }
        else
        {
            if(!ImGui.CollapsingHeader(L10n.Text("日志、快照与探索记录","Logs, snapshots and history")))
            {
                PollRunExport();
                if(!string.IsNullOrEmpty(_runLogExportNotice))ImGui.TextWrapped(_runLogExportNotice);
                if(!string.IsNullOrEmpty(_farmingError))WrapColor(ErrorText,_farmingError);
                else if(!inDungeon && !string.IsNullOrEmpty(_ddHost?.CurrentStatus))
                    ImGui.TextWrapped(_ddHost.CurrentStatus);
                return;
            }
        }
		PollRunExport();
        ImGui.BeginDisabled(_runExport!=null);
        if (Bevel("##fsf_export_logs_top",_runExport==null ? L10n.Text("导出日志","Export logs") : L10n.Text("正在打包","Packing"),w))
            BeginRunExport(null);
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip(L10n.Text("打包近 3 天最新 2 份运行日志和 5 份异常快照。道具决策说明在 ZIP 的 Items 目录。","Last 2 runs and 5 incident snapshots in 3 days. Item explanations are in Items/ when available."));
		ImGui.SameLine();
		bool openFolder=stackActions || pairControls ? Bevel("##fsf_open_incidents",folderLabel,w) : ImGui.SmallButton(folderLabel + "##fsf_open_incidents");
		if (openFolder)
		{
			OpenIncidentSnapshotDirectory();
		}
		if (ImGui.IsItemHovered())
		{
			ImGui.SetTooltip(L10n.Text("打开 DeepDungeonRuns/Incidents", "Open DeepDungeonRuns/Incidents"));
		}
		if (CanRequestProgressionPause)
		{
			if (ImGui.Button(L10n.Text("本组出本后暂停", "Pause after set")))
			{
				RequestProgressionPause();
			}
		}
		if (live != null)
		{
			if (CanRequestProgressionPause) ImGui.SameLine();
			live.UpdateExportStatus();
			ImGui.BeginDisabled(live.Exporting);
			if (ImGui.Button(L10n.Text("导出地图##fsf_export_maps_top", "Export map##fsf_export_maps_top")))
			{
				live.Export();
			}
			ImGui.EndDisabled();
		}
        if ((live!=null || CanRequestProgressionPause) && ImGui.GetContentRegionAvail().X>Em*27) ImGui.SameLine();
        DrawRunLogHistory();
		if (live != null)
		{
			string exportStatus = live.ExportStatus;
			if (exportStatus != null && exportStatus.Length > 0)
			{
				ImGui.TextWrapped(live.ExportStatus);
			}
		}
		if (palantirBlock != null)
		{
			ImGui.TextColored(GuideTheme.Light ? GuideTheme.Rgb(0x912e1b) : new Vector4(1f, 0.45f, 0.45f, 1f), palantirBlock);
		}
		if (!string.IsNullOrEmpty(_rotationPreflightError))
		{
			ImGui.TextColored(GuideTheme.Light ? GuideTheme.Rgb(0x912e1b) : new Vector4(1f, 0.55f, 0.35f, 1f), _rotationPreflightError);
		}
		if (!_vnavReady)
		{
			ImGui.PushTextWrapPos(0);
			try
			{
				ImGui.TextColored(GuideTheme.Light ? GuideTheme.Rgb(0x814311) : new Vector4(1f, 0.78f, 0.35f, 1f),
					_navigationReason.Length == 0 ? FsdStartupPolicy.VNavReminder : _navigationReason + L10n.Text(" 可手动走到入口 NPC 身边。", " You can walk to the entrance NPC."));
			}
			finally { ImGui.PopTextWrapPos(); }
		}
		if (!string.IsNullOrEmpty(_runLogExportNotice))
		{
			if (_runLogExportFailed)
			{
				ImGui.TextColored(GuideTheme.Light ? GuideTheme.Rgb(0x912e1b) : new Vector4(1f, 0.55f, 0.55f, 1f), _runLogExportNotice);
			}
			else
			{
                ImGui.TextWrapped(_runLogExportNotice);
			}
		}
		if (!string.IsNullOrEmpty(_incidentDirectoryNotice))
		{
			ImGui.TextColored(GuideTheme.Light ? GuideTheme.Rgb(0x912e1b) : new Vector4(1f, 0.55f, 0.55f, 1f), _incidentDirectoryNotice);
		}
		if (_fsdStartDenialNoticeProvider != null)
		{
			string text2 = _fsdStartDenialNoticeProvider();
			if (!string.IsNullOrEmpty(text2))
			{
				ImGui.TextColored(GuideTheme.Light ? GuideTheme.Rgb(0x912e1b) : new Vector4(1f, 0.55f, 0.55f, 1f), text2);
			}
		}
		ProgressionCheckpoint checkpoint = _checkpoint;
		if ((object)checkpoint != null)
		{
			string value3 = checkpoint.Plan.DungeonId switch
			{
				1u => L10n.Text("死者宫殿", "Palace of the Dead"),
				2u => L10n.Text("天之御柱", "Heaven-on-High"),
				EurekaOrthosPolicy.DungeonId => L10n.Text("正统优雷卡", "Eureka Orthos"),
				_ => L10n.Text("朝圣交错路", "Pilgrim's Traverse"),
			};
			ImU8String text3 = new ImU8String(24, 3);
			text3.AppendLiteral(HarvestRecord.Display(checkpoint.Plan.DisplayName) + L10n.Text("暂停记录 · ", " paused · "));
			text3.AppendFormatted(value3);
			text3.AppendLiteral(L10n.Text(" · 存档 ", " · Save "));
			text3.AppendFormatted(checkpoint.Slot.Index + 1);
			text3.AppendLiteral(L10n.Text(" · 第 ", " · Floor "));
			text3.AppendFormatted(checkpoint.Slot.StartFloor);
			text3.AppendLiteral(L10n.Text(" 层", " "));
			ImGui.TextWrapped(text3);
		}
		else if (_pausedHoard is { } paused)
        {
            if (paused.Held is { } held)
            {
                ImGui.TextWrapped(L10n.Text("定向挖宝已暂停。仅本次插件运行期间可续跑。","Target run paused until plugin unload."));
                DrawTargetProgress(held);
            }
            else ImGui.TextWrapped(L10n.Text($"挖宝已暂停 · 已完成 {paused.Completed} 组，继续后从第 {paused.Request.StartFloor} 层开始。仅本次插件运行期间保留。",
                $"Hoard paused after {paused.Completed} sets. Resume at floor {paused.Request.StartFloor}. Kept until plugin unload."));
            if (ImGui.Button(L10n.Text("清除暂停状态##hoardPause","Clear pause##hoardPause"))) _pausedHoard = null;
        }
        else if (HoardPausePending)
        {
            ImGui.TextWrapped(L10n.Text("本组出本并完成存档收尾后暂停。组队时请全员分别设置。","Pause after exit and save cleanup. Each party member must select pause."));
        }
        else if (_ddHost?.ActiveFarming?.Session.PersistPause != null)
		{
			ImGui.TextWrapped(L10n.Text("本组通关并回到入口后暂停。", "Pause after clearing this set and returning to the entrance."));
		}
		(string, bool)? checkpointIssue = _checkpointIssue;
		if (checkpointIssue.HasValue)
		{
			ImGui.TextWrapped(checkpointIssue.GetValueOrDefault().Item1);
		}
		if (!active && ((object)checkpoint != null || checkpointIssue.HasValue))
		{
			if (ImGui.Button(L10n.Text("清除暂停状态##fsf_clear_pause", "Clear pause##fsf_clear_pause")))
			{
				FsdControlResult clearResult = DiscardProgressionPauseCheckpoint();
				if (!clearResult.Ok)
				{
					_farmingError = clearResult.Error;
				}
			}
			if (ImGui.IsItemHovered())
			{
				ImGui.SetTooltip(L10n.Text("仅清除插件本地暂停记录（FsdProgressionPause.json），不会删除游戏内深宫存档。", "Clear the local pause record only. Your in-game save will be kept."));
			}
			ImGui.SameLine();
			ImGui.TextDisabled(L10n.Text("仅清除本地暂停记录，不删游戏存档", "Keep the in-game save"));
		}
		else if (active && (HoardPausePending || _ddHost?.ActiveFarming?.Session.PersistPause != null))
		{
			if (ImGui.Button(L10n.Text("取消本组暂停##fsf_cancel_pending_pause", "Cancel pause##fsf_cancel_pending_pause")))
			{
				_ddHost.ActiveFarming.Session.PauseHoard = null;
				_ddHost.ActiveFarming.Session.PersistPause = null;
				_farmingError = null;
			}
		}
		if (_ddHost?.FsdActive == true)
		{
            if (!ProgressionPauseLocked && EntranceActivity is { } travel && _ddHost.CurrentStatus!=travel &&
                _ddHost.ActiveFarming?.Session.Plan.IsSavedClimb!=true)
                ImGui.TextWrapped(_ddHost.CurrentStatus);
			if (ProgressionPauseLocked)
			{
				RunHost ddHost = _ddHost;
				if (ddHost != null && !string.IsNullOrEmpty(ddHost.CurrentStatus))
				{
					ImGui.TextWrapped(ddHost.CurrentStatus);
				}
			}
			if (_ddHost.ActiveFarming?.Session.Plan.IsSavedClimb == true)
			{
				if (!inDungeon && !ProgressionPauseLocked && !string.IsNullOrEmpty(_ddHost.CurrentStatus))
					ImGui.TextWrapped(_ddHost.CurrentStatus);
			}
			else if (_ddHost.ActiveFarming?.Session.Plan is not { Mode:FarmingMode.DeepProgression, IsTeam:true }
                and not { ClimbSeries:true })
			{
				ImU8String text = new ImU8String(6, 2);
				text.AppendLiteral(L10n.Text("完成循环：", "Loops "));
				text.AppendFormatted(_ddHost.CompletedLoops);
				text.AppendLiteral("/");
				text.AppendFormatted(_ddHost.Infinite ? "∞" : ((object)_ddHost.TargetLoops));
				ImGui.TextDisabled(text);
				if (farmingMode == FarmingMode.DeepProgression || farmingMode == FarmingMode.SpeedLeveling || farmingMode == FarmingMode.Hoard)
				{
					ImU8String text2 = new ImU8String(5, 1);
					text2.AppendLiteral(L10n.Text("失败重试：", "Retries "));
					text2.AppendFormatted(_ddHost.FarmingFailures);
					ImGui.TextDisabled(text2);
				}
			}
			if (farmingMode == FarmingMode.HoardDiscovery)
			{
				ImU8String text3 = new ImU8String(5, 1);
				text3.AppendLiteral(L10n.Text("宝藏发现：", "Hoards "));
				text3.AppendFormatted(_ddHost.HoardDiscoveries);
				ImGui.TextDisabled(text3);
			}
			RunContext? context = _ddHost.Context;
			if (context != null && context.FarmingPlan?.SaveUse == SaveUse.Prepared)
			{
				ImGui.TextDisabled(_ddHost.PreparedSaveDescription);
			}
		}
		object obj2 = _farmingError;
		if (obj2 == null)
		{
			RunHost ddHost2 = _ddHost;
			obj2 = ((ddHost2 != null && !ddHost2.FsdActive && ddHost2.LastStatusIsError) ? _ddHost.LastStatus : null);
		}
		string text4 = (string)obj2;
		if (!string.IsNullOrEmpty(text4))
		{
			ImGui.PushStyleColor(ImGuiCol.Text, GuideTheme.Light ? GuideTheme.Rgb(0x912e1b) : new Vector4(1f, 0.55f, 0.55f, 1f));
			ImGui.TextWrapped(text4);
			ImGui.PopStyleColor();
		}
		if (farmingMode == FarmingMode.Hoard) DrawSessionStats();
		else DrawClimbStats(farmingMode);
		DrawHarvestHistory();
	}

	// Solo, rush and fixed-party climbs share DeepProgression.
	private static void DrawClimbReminder(FarmingMode mode, string? travel = null)
	{
		if (!ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) return;
        if (mode != FarmingMode.DeepProgression)
        {
            if(travel!=null) ImGui.SetTooltip(travel);
            return;
        }
		ImGui.PushStyleColor(ImGuiCol.PopupBg, Rgb(0x102b36));
		ImGui.PushStyleColor(ImGuiCol.Border, Rgb(0x53c8c3));
		ImGui.PushStyleVar(ImGuiStyleVar.PopupBorderSize, 2f);
		ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(.9f, .7f) * Em);
		try
		{
			ImGui.BeginTooltip();
			try
			{
				if(travel!=null)
                {
                    ImGui.TextColored(Rgb(0x82efe2), travel);
                    ImGui.Separator();
                }
                ImGui.TextColored(Rgb(0x82efe2), L10n.Text("登顶建议 · 提前设置楼层通知", "Climb tip · Set an early floor alert"));
				ImGui.TextColored(Rgb(0xf2fbff), L10n.Text("建议在远程消息提醒中，将「即将进入指定楼层」设在高风险层段前几层。",
					"In Remote notifications, set “Approaching floor” a few floors before the risky section."));
				ImGui.TextColored(Rgb(0xf2fbff), L10n.Text("这样能给你留出时间值守或手动接管。死亡通知只能在倒下后发出。",
					"This gives you time to watch or take over. Death alerts arrive only after you fall."));
			}
			finally { ImGui.EndTooltip(); }
		}
		finally
		{
			ImGui.PopStyleVar(2);
			ImGui.PopStyleColor(2);
		}
	}

	private void DrawStopWarning(bool mini = false)
	{
		if (!ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) return;

		ImGui.PushStyleColor(ImGuiCol.PopupBg, Rgb(0x29191b));
		ImGui.PushStyleColor(ImGuiCol.Border, Rgb(0xff805f));
		ImGui.PushStyleVar(ImGuiStyleVar.PopupBorderSize, 2f);
		ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(.9f, .7f) * Em);
		try
		{
			ImGui.BeginTooltip();
			try
			{
				ImGui.TextColored(Rgb(0xff9773), L10n.Text("警告！停止探索会立即结束自动化", "Warning! Stop ends automation immediately"));
				ImGui.TextColored(Rgb(0xfff6ef), L10n.Text("临时操作请用「临时手动接管」。停止会结束本次任务，已有组队登顶存档可由原队重新接手。", "Take control to keep this run. Stop ends it. The original party can take over a climb save."));
				if (HoardPausePending || _ddHost?.ActiveFarming?.Session.PersistPause != null)
					ImGui.TextColored(Rgb(0xffdc73), L10n.Text("已申请出本后暂停。现在停止会取消暂停申请。", "Pause already requested. Stopping now will cancel it."));
				else if (CanRequestProgressionPause)
					ImGui.TextColored(Rgb(0xffdc73), mini
						? L10n.Text("如需暂停，请展开主窗口，点击「本组出本后暂停」。", "To pause, expand the window and select “Pause after set”.")
						: L10n.Text("如需暂停，请点击「本组出本后暂停」。", "To pause, select “Pause after set”."));
			}
			finally { ImGui.EndTooltip(); }
		}
		finally
		{
			ImGui.PopStyleVar(2);
			ImGui.PopStyleColor(2);
		}
	}

	private DateTime _sessionStatsCopiedUntilUtc;

	private string _incidentDirectoryNotice;

    private Task<string>? _runExport;
    private FileInfo[]? _runHistory;
    private readonly RunFloorIndex _runFloorIndex = new();
    private void BeginRunExport(string? selected)
    {
        if (_runExport!=null) return;
        string dir=DeepDungeonRunRecorder.GetLogDirectory();
        string host=_hostIdentity;
        _runLogExportNotice=L10n.Text("正在后台打包日志…","Packaging logs in the background…");
        _runLogExportFailed=false;
        _runExport=Task.Run(()=>DeepDungeonRunLogExporter.Export(dir,
            DeepDungeonRunLogExporter.ResolveSnapshotDirectory(dir),host,DateTime.UtcNow,selected));
    }

    private void PollRunExport()
    {
        if (_runExport is not {IsCompleted:true} result) return;
        _runExport=null;
        try
        {
            _runLogExportNotice=L10n.Text("日志置于 ","Logs in ")+result.GetAwaiter().GetResult().Replace('\\','/');
            _runLogExportFailed=false;
        }
        catch(Exception error)
        {
            _runLogExportFailed=true;
            _runLogExportNotice=error is FileNotFoundException or DirectoryNotFoundException ?
                L10n.Text("未找到对应日志，请在「历史日志」里选择其他记录。","No matching log. Try another run in History.") :
                L10n.Text("打包失败，请检查磁盘空间及文件权限。","Export failed. Check disk space and permissions.");
            Service.Log.Error($"[DDH] Log export: {error}");
        }
    }

    private void DrawRunLogHistory()
    {
        ImGui.SetNextItemWidth(Math.Min(Em*18,ImGui.GetContentRegionAvail().X));
        bool open=ImGui.BeginCombo("##ddhHistoryLogs",L10n.Text("历史日志 · 按层数导出","History · Floors & time"),ImGuiComboFlags.HeightLarge);
        if (!open)
        {
            _runHistory=null;
            if (ImGui.IsItemHovered()) ImGui.SetTooltip(L10n.Text("运行日志保留 7 天，最多 100 份，旧记录自动压缩，容量目标 1 GiB。","Run history: 7 days, 100 runs, 1 GiB target. Older runs are compressed."));
            return;
        }
        try
        {
            ImGui.TextColored(Gold,L10n.Text("选一条单独导出 · 本地时间","Select one run · Local time"));
            try
            {
                if (_runHistory==null)
                {
                    _runHistory=RunLogArchive.List(DeepDungeonRunRecorder.GetLogDirectory());
                    _runFloorIndex.Load(_runHistory);
                }
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException)
            {
                ImGui.TextWrapped(L10n.Text("无法读取日志目录","Cannot read log folder"));
                return;
            }
            if (_runHistory.Length==0) ImGui.TextDisabled(L10n.Text("暂无运行日志","No logs yet"));
            ImGui.BeginDisabled(_runExport!=null);
            try
            {
                foreach (var f in _runHistory)
                {
                    var name=RunLogArchive.RawName(f.Name);
                    DateTime start=DateTime.TryParseExact(name[..15],"yyyyMMdd-HHmmss",
                        System.Globalization.CultureInfo.InvariantCulture,System.Globalization.DateTimeStyles.AssumeUniversal,
                        out var result) ? result.ToLocalTime() : f.LastWriteTime;
                    var range=_runFloorIndex.Lookup(f);
                string floor=range.HasValue ? L10n.Chinese(range.Value.Display(L10n.English)) : "…";
                string label=$"{floor}  ·  {start:MM-dd HH:mm}–{f.LastWriteTime:HH:mm}   {f.Length/1048576.0:F2} MiB"+
                        (f.Extension==".gz" ? L10n.Text("  已压缩","  archived") : "");
                    if (ImGui.Selectable(label+"##"+name)) BeginRunExport(name);
                    if (ImGui.IsItemHovered()) ImGui.SetTooltip($"{floor}   {start:MM-dd HH:mm:ss} – {f.LastWriteTime:MM-dd HH:mm:ss}\n{name}");
                }
            }
            finally { ImGui.EndDisabled(); }
        }
        finally { ImGui.EndCombo(); }
    }

	private void OpenIncidentSnapshotDirectory()
	{
		if (FsdIncidentDirectory.TryOpen(DeepDungeonRunRecorder.GetIncidentDirectory(), FsdIncidentDirectory.LaunchExplorer, out string error))
		{
			_incidentDirectoryNotice = null;
		}
		else
		{
			_incidentDirectoryNotice = error;
			Service.Log.Warning($"[FsdEngine] Open incident directory failed: {error}");
		}
	}

	private void DrawSessionStats()
	{
		SessionStatsTracker? stats = _ddHost?.FloorController.SessionStats;
		var latest = _lastHarvest ?? (_history.Rows.Count > 0 ? _history.Rows[0] : null);
		bool manual = _configuration.ShowRunSummary && (latest != null || _ddHost?.FsdActive == true);
		if (stats == null && !manual) return;
		Section(manual ? L10n.Text("收获统计 · 查看结算", "Run stats · Summary") : L10n.Text("收获统计", "Run stats"));
		if (manual && ImGui.IsItemClicked())
		{
			var record = _ddHost?.FsdActive == true ? _ddHost.HarvestSnapshot("探索中") : latest;
			if (record != null) OpenHarvest(record);
		}
		if (stats == null) return;
		float width = ImGui.GetContentRegionAvail().X;
		Vector2 start = ImGui.GetCursorScreenPos();
		float rowHeight = Math.Max(ImGui.GetFrameHeight(), Em * 1.25f);
		int cols=width<Em*35 ? 2 : 3;
		float height = rowHeight * (cols==2?3:2) + Em * .44f;
		Vector2 end = start + new Vector2(width, height);
		var draw = ImGui.GetWindowDrawList();
		draw.AddRectFilled(start, end, ImGui.GetColorU32(StatBackground), Light ? 0 : Em * .35f);
		draw.AddRect(start, end, ImGui.GetColorU32(Gold), Light ? 0 : Em * .35f);
		(string Label, string Value)[] cells =
		{
			(L10n.Text("有效时长", "Active time"), stats.EffectiveTimeText),
			(L10n.Text("已挖宝藏", "Hoards"), stats.HoardsAcquired.ToString()),
			(L10n.Text("跳过宝藏", "Skipped"), stats.HoardsSkipped.ToString()),
			(L10n.Text("每小时宝藏", "Hoards/h"), stats.HoardsPerHourText),
			(L10n.Text("异常记录", "Errors"), stats.Incidents.ToString())
		};
		float left = start.X + Em * .55f;
		float top = start.Y + Em * .22f;
		float cellWidth = (width - Em * 1.1f) / cols;
		for (int i = 0; i < cells.Length; i++)
		{
			ImGui.SetCursorScreenPos(new Vector2(left + i % cols * cellWidth, top + i / cols * rowHeight));
			ImGui.AlignTextToFramePadding();
			ImGui.TextColored(Ivory, cells[i].Label);
			ImGui.SameLine();
			ImGui.TextColored(Gold, cells[i].Value);
		}
		float buttonY = top + (cols==2 ? 2 : 1)*rowHeight + ImGui.GetStyle().FramePadding.Y;
		ImGui.SetCursorScreenPos(new Vector2(left+(cols-1)*cellWidth,buttonY));
		if (ImGui.SmallButton(L10n.Text("重置统计##sessionStatsReset", "Reset##sessionStatsReset")))
		{
			stats.Reset();
			_sessionStatsCopiedUntilUtc = default(DateTime);
		}
		ImGui.SameLine();
		string copyLabel = DateTime.UtcNow < _sessionStatsCopiedUntilUtc ? L10n.Text("已复制", "Copied") : L10n.Text("复制战绩", "Copy stats");
		if (ImGui.SmallButton(copyLabel + "##sessionStatsCopy"))
		{
			ImGui.SetClipboardText(stats.FormatSummaryText());
			_sessionStatsCopiedUntilUtc = DateTime.UtcNow.AddSeconds(1.5);
		}
		ImGui.SetCursorScreenPos(new Vector2(start.X, end.Y + Em * .25f));
	}
}
