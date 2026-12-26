// Parchment theme contrast adjustment, 2026-12-26.
#nullable enable
#nullable disable warnings
// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-23.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;
using System.Collections.Generic;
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
		int currentItem = farming.DungeonId switch
		{
			1u => 1,
			2u => 2,
			EurekaOrthosPolicy.DungeonId => 3,
			_ => 0,
		};
		ImGui.BeginDisabled(running);
		DrawField("探索地宫", 7);
		if (ImGui.Combo("##fsdDungeon", ref currentItem, FarmingDungeonLabels, FarmingDungeonLabels.Length))
		{
			FarmingSettings farmingSettings = farming;
			uint newDungeonId = currentItem switch
			{
				1 => 1u,
				2 => 2u,
				3 => EurekaOrthosPolicy.DungeonId,
				_ => 4u,
			};
			farmingSettings.DungeonId = newDungeonId;
			if (farming.Mode == FarmingMode.SpeedLeveling)
			{
				farming.ResetSpeedLevelingEntranceOnDungeonChange();
			}
			else if (farming.Mode == FarmingMode.Hoard)
			{
				farming.ResetHoardEntranceOnDungeonChange(newDungeonId);
				if (newDungeonId == 4u)
				{
					_fsfScenarioIndex = 0;
					_configuration.NecromancerFsdScenarioIndex = 0;
				}
			}
			else if (farming.Mode == FarmingMode.HoardDiscovery)
			{
				// Supported across all 4 deep dungeons using a prepared save.
			}
			else if (farming.DungeonId != 4)
			{
				farming.Mode = FarmingMode.DeepProgression;
				_fsfScenarioIndex = 1;
				_configuration.NecromancerFsdScenarioIndex = 1;
			}
			_configuration.Save();
			ClearStalePauseFeedback();
		}
		ImGui.EndDisabled();
		FarmingMode[] availableModes = (farming.DungeonId == 4)
			? new[] { FarmingMode.Hoard, FarmingMode.Aetherpool, FarmingMode.HoardDiscovery, FarmingMode.DeepProgression, FarmingMode.SpeedLeveling }
			: new[] { FarmingMode.Hoard, FarmingMode.HoardDiscovery, FarmingMode.DeepProgression, FarmingMode.SpeedLeveling };
		string[] availableLabels = (farming.DungeonId == 4)
			? FarmingModeLabels
			: new[] { "挖宝藏", "宝藏发现成就", "死灵术士", "速刷练级" };
		int currentModeIndex = Array.IndexOf(availableModes, farming.Mode);
		if (currentModeIndex < 0)
		{
			currentModeIndex = 0;
			farming.Mode = availableModes[0];
		}
		FarmingMode farmingMode = farming.Mode;
		ImGui.BeginDisabled(running);
		DrawField("探索模式", 7);
		if (ImGui.Combo("##fsdMode", ref currentModeIndex, availableLabels, availableLabels.Length) & !running)
		{
			farming.Mode = availableModes[currentModeIndex];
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
		ImGui.BeginDisabled(running);
		switch (farmingMode)
		{
			case FarmingMode.Hoard:
				{
					if (farming.DungeonId == 4u)
					{
						int currentItem3 = _fsfScenarioIndex;
						DrawField("起始层段", 102);
						if (ImGui.Combo("##fsdFloorset", ref currentItem3, HoardFloorsetLabels, HoardFloorsetLabels.Length))
						{
							_fsfScenarioIndex = currentItem3;
							_configuration.NecromancerFsdScenarioIndex = currentItem3;
							farming.HoardStartFloor = currentItem3 switch { 0 => 21, 1 => 31, 2 => 71, _ => 21 };
							_configuration.Save();
							ClearStalePauseFeedback();
						}
						if (_fsfScenarioIndex == 2)
						{
							ImGui.PushStyleColor(ImGuiCol.Text, GuideTheme.Light ? GuideTheme.Rgb(0x814311) : new Vector4(1f, 0.65f, 0.15f, 1f));
							ImGui.TextWrapped("提示：71–80 层效率很差，非满强化翻车机率高，慎选。");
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
							hoardEntryLabels[i] = HoardEntryPolicy.GetEntryLabel(hoardEntries[i]);
							if (hoardEntries[i] == selectedHoardFloor)
							{
								currentHoardIndex = i;
							}
						}
						DrawField("起始层段", 102);
						if (ImGui.Combo("##fsdHoardEntry", ref currentHoardIndex, hoardEntryLabels, hoardEntryLabels.Length))
						{
							farming.HoardStartFloor = hoardEntries[currentHoardIndex];
							_configuration.Save();
							ClearStalePauseFeedback();
						}
						ImGui.TextWrapped("新建存档反复刷所选 10 层挖宝：使用 Palantir 地图点位盲踩并配合「感知宝藏」（可在「寻宝」页选择到手即用或原生常规判定）；通关后自动删档重开。");
						ImGui.PushStyleColor(ImGuiCol.Text, GuideTheme.Light ? GuideTheme.Rgb(0x665638) : new Vector4(.75f, .76f, .86f, 1f));
						ImGui.TextWrapped("全职业开放并走常规避障；使用近战职业时请勿开启偏移。");
						ImGui.PopStyleColor();
					}
					break;
				}
			case FarmingMode.Aetherpool:
				ImGui.TextWrapped("请准备一份备有较多跳层松杜香的存档，起始层段不限。");
				break;
			case FarmingMode.HoardDiscovery:
				ImGui.TextWrapped("请准备一份至少持有一个「感知宝藏」的存档（四宫通用，任意非 Boss 层段均可）。进本仅使用「感知宝藏」（必要时配合「魔法效果解除」和「全景」），不乱用其他魔陶器、不开普通箱、不打怪；踩出宝藏或确认无宝藏后自动退本重进循环。");
				break;
			case FarmingMode.DeepProgression:
				{
					bool emergencyEnabled = farming.DeepProgressionEmergencyTakeoverEnabled;
					if (ImGui.Checkbox("紧急接手模式（接管当前副本内手打/掉线存档）", ref emergencyEnabled))
					{
						farming.DeepProgressionEmergencyTakeoverEnabled = emergencyEnabled;
						_configuration.Save();
						ClearStalePauseFeedback();
					}
					if (farming.DeepProgressionEmergencyTakeoverEnabled)
					{
						if (_currentInDeepDungeon && _currentDeepDungeonState.IsValid && _currentDeepDungeonState.IsInDuty && _currentDeepDungeonState.Floor > 0)
						{
							string liveDungeonName = _currentDeepDungeonState.DungeonId switch
							{
								1u => "死者宫殿",
								2u => "天之御柱",
								3u => "正统优雷卡",
								_ => "朝圣交错路",
							};
							int segStart = EmergencyTakeoverPolicy.GetSegmentStartFloor(_currentDeepDungeonState.Floor);
							int segEnd = EmergencyTakeoverPolicy.GetSegmentEndFloor(_currentDeepDungeonState.Floor);
							ImGui.PushStyleColor(ImGuiCol.Text, GuideTheme.Light ? GuideTheme.Rgb(0x374327) : new Vector4(0.45f, 0.90f, 0.55f, 1f));
							ImGui.TextWrapped($"已检测到当前副本：{liveDungeonName} · 第 {_currentDeepDungeonState.Floor} 层（将按死灵术士逻辑打完 {segStart}–{segEnd} 层后自动退本停止，不删档、不自动进下一层）。");
							ImGui.PopStyleColor();
						}
						else
						{
							ImGui.PushStyleColor(ImGuiCol.Text, GuideTheme.Light ? GuideTheme.Rgb(0x665638) : new Vector4(.75f, .76f, .86f, 1f));
							ImGui.TextWrapped("请先手动从需要接管的存档进入深层迷宫副本内（普通层或 Boss 层均可），进入后再点击下方「紧急接手」；打完当前 10 层或 Boss 层后自动退本停止，不删档、不自动进入下一层。");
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
						entryLabels[i] = SpeedLevelingPolicy.GetEntryLabel(entries[i]);
						if (entries[i] == selectedEntryFloor)
						{
							currentEntryIndex = i;
						}
					}
					DrawField("起始层段", 102);
					if (ImGui.Combo("##fsdSpeedEntry", ref currentEntryIndex, entryLabels, entryLabels.Length))
					{
						farming.SpeedLevelingStartFloor = entries[currentEntryIndex];
						_configuration.Save();
						ClearStalePauseFeedback();
					}
					ImGui.Spacing();
					ImGui.BeginDisabled(running);
					bool fixedPartyEnabled = farming.SpeedLevelingFixedPartyEnabled;
					if (ImGui.Checkbox("固定队模式（仅速刷练级）", ref fixedPartyEnabled))
					{
						farming.SpeedLevelingFixedPartyEnabled = fixedPartyEnabled;
						_configuration.Save();
					}
					if (farming.SpeedLevelingFixedPartyEnabled)
					{
						int roleIndex = (int)farming.SpeedLevelingFixedPartyRole;
						string[] roleLabels = new[] { "队长", "队员" };
						DrawField("固定队身份", 102);
						if (ImGui.Combo("##fsdFixedPartyRole", ref roleIndex, roleLabels, roleLabels.Length))
						{
							farming.SpeedLevelingFixedPartyRole = (FixedPartyRole)roleIndex;
							_configuration.Save();
						}
						string fixedPartyItemTerm = DungeonTerminology.SpecialItemTerm(farming.DungeonId);
						ImGui.TextWrapped($"队长负责固定队排本、等待队员就绪并退本删档后循环；队员只确认进本、等待过层、退本删档后在大厅待命。队员禁用所有{fixedPartyItemTerm}的自动使用，保留个人回血药水。");
					}
					ImGui.EndDisabled();
					ImGui.TextWrapped("新建存档反复刷所选 10 层，不挖宝，金/银/铜箱可在「寻宝」页自由勾选（默认开金银箱）；打完或团灭自动删档重开（连续失败 3 次自动停止）。");
					ImGui.PushStyleColor(ImGuiCol.Text, GuideTheme.Light ? GuideTheme.Rgb(0x665638) : new Vector4(.75f, .76f, .86f, 1f));
					ImGui.TextWrapped("本模式不限制职业，全程走常规避障；使用近战职业时请勿开启偏移。");
					if (farming.DungeonId == 1u || farming.DungeonId == 2u)
					{
						ImGui.TextWrapped("死宫/天宫 10 层与 60 层首次实机建议留意 Boss 机制表现。");
					}
					ImGui.PopStyleColor();
					break;
				}
		}
		ImGui.EndDisabled();
	}

	private void DrawCycleOptions(FarmingPreferences preferences)
	{
		Section("循环探索");
		RunHost? ddHost = _ddHost;
		bool v = ((ddHost != null && ddHost.FsdActive) ? _ddHost.Infinite : preferences.Infinite);
		RunHost? ddHost2 = _ddHost;
		int data = ((ddHost2 != null && ddHost2.FsdActive) ? _ddHost.TargetLoops : preferences.Cycles);
		bool flag = ImGui.Checkbox("无限循环##fsf_inf", ref v);
		if (ImGui.GetContentRegionAvail().X >= 27 * Em) ImGui.SameLine(ImGui.GetCursorPosX() + Em * 10f);
		ImGui.BeginDisabled(v);
		ImGui.SetNextItemWidth(Em * 10f);
		bool num = flag | ImGui.InputInt("循环次数##fsf_loops", ref data);
		ImGui.EndDisabled();
		if (num)
		{
			data = (preferences.Cycles = Math.Max(1, data));
			preferences.Infinite = v;
			_configuration.Save();
			_ddHost?.SetCycleTargets(data, v);
		}
	}

	private void DrawExplore(bool running, bool inDungeon, ILiveFloorMaps live)
	{
		DrawRefreshCompanions();
		Section("探索计划");
		ImGui.TextDisabled("自动探索深层迷宫，请留意探索进度并在需要时接手。");
		DrawFarmingSelection(running || ProgressionPauseLocked);

		FarmingMode farmingMode = (_configuration.Farming.Mode == FarmingMode.SpeedLeveling || _configuration.Farming.Mode == FarmingMode.Hoard || _configuration.Farming.Mode == FarmingMode.HoardDiscovery)
			? _configuration.Farming.Mode
			: ((_configuration.Farming.DungeonId == 4) ? _configuration.Farming.Mode : FarmingMode.DeepProgression);
		FarmingPreferences preferences = _configuration.Farming.GetPreferences(_configuration, farmingMode);
		ImGui.BeginDisabled(ProgressionPauseLocked);
		DrawCycleOptions(preferences);
		ImGui.EndDisabled();
		ImGui.Spacing();
		ImGui.Separator();
		ImGui.Spacing();
		string folderLabel = "打开快照目录";
		float spacing = ImGui.GetStyle().ItemSpacing.X;
		float folderW = ImGui.CalcTextSize(folderLabel).X + ImGui.GetStyle().FramePadding.X * 2f;
		float w = (ImGui.GetContentRegionAvail().X - folderW - spacing * 3f) / 3f;
		bool active = _ddHost?.FsdActive ?? false;
		bool emergencyTakeoverMode = farmingMode == FarmingMode.DeepProgression && _configuration.Farming.DeepProgressionEmergencyTakeoverEnabled && !ProgressionPauseLocked;
		string palantirBlock = GetPalantirStartupBlockMessage();
		ImGui.Spacing();
		bool startDisabled = emergencyTakeoverMode
			? (active || !inDungeon || _bridgeLeaveDutyContext != null || _bridgeDeleteSaveContext != null || _bridgeDeleteSaveFlow != null || palantirBlock != null)
			: ((active | inDungeon) || _bridgeLeaveDutyContext != null || _bridgeDeleteSaveContext != null || _bridgeDeleteSaveFlow != null || palantirBlock != null);
		ImGui.BeginDisabled(startDisabled);
		string primaryButtonLabel = ProgressionPauseLocked ? "继续探索" : (emergencyTakeoverMode ? "紧急接手" : "开始探索");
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
					Service.Log.Warning("[Necromancer] FSD start rejected: " + fsdControlResult.Error);
				}
			}
			catch (Exception value)
			{
				Service.Log.Error($"[Necromancer] FSF start failed: {value}");
			}
		}
		ImGui.EndDisabled();
		ImGui.SameLine();
		ImGui.BeginDisabled(!active);
		if (Bevel("##fsf_stop_top", "停止探索", w))
		{
			StopFullSelfDelving();
		}
		ImGui.EndDisabled();
		ImGui.SameLine();
		if (Bevel("##fsf_export_logs_top", "导出日志", w))
		{
			try
			{
				string text = DeepDungeonRunLogExporter.ExportRecentToSnapshotDirectory(_hostIdentity);
				_runLogExportNotice = "日志置于 " + text.Replace('\\', '/');
				_runLogExportFailed = false;
			}
			catch (Exception value2)
			{
				_runLogExportNotice = "最近三天没有可导出的运行日志";
				_runLogExportFailed = true;
				Service.Log.Error($"[FsdEngine] Run-log export failed: {value2}");
			}
		}
		ImGui.SameLine();
		if (ImGui.SmallButton(folderLabel + "##fsf_open_incidents"))
		{
			OpenIncidentSnapshotDirectory();
		}
		if (ImGui.IsItemHovered())
		{
			ImGui.SetTooltip("打开 DeepDungeonRuns/Incidents");
		}
		if (CanRequestProgressionPause)
		{
			if (ImGui.Button("本组出本后暂停"))
			{
				RequestProgressionPause();
			}
		}
		if (live != null)
		{
			if (CanRequestProgressionPause) ImGui.SameLine();
			live.UpdateExportStatus();
			ImGui.BeginDisabled(live.Exporting);
			if (ImGui.Button("导出地图##fsf_export_maps_top"))
			{
				live.Export();
			}
			ImGui.EndDisabled();
		}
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
			ImGui.TextColored(GuideTheme.Light ? GuideTheme.Rgb(0x814311) : new Vector4(1f, 0.78f, 0.35f, 1f), FsdStartupPolicy.VNavReminder);
		}
		if (!string.IsNullOrEmpty(_runLogExportNotice))
		{
			if (_runLogExportFailed)
			{
				ImGui.TextColored(GuideTheme.Light ? GuideTheme.Rgb(0x912e1b) : new Vector4(1f, 0.55f, 0.55f, 1f), _runLogExportNotice);
			}
			else
			{
				ImGui.TextDisabled(_runLogExportNotice);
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
				1u => "死者宫殿",
				2u => "天之御柱",
				EurekaOrthosPolicy.DungeonId => "正统优雷卡",
				_ => "朝圣交错路",
			};
			ImU8String text3 = new ImU8String(24, 3);
			text3.AppendLiteral("死灵术士暂停纪录 · ");
			text3.AppendFormatted(value3);
			text3.AppendLiteral(" · 存档 ");
			text3.AppendFormatted(checkpoint.Slot.Index + 1);
			text3.AppendLiteral(" · 第 ");
			text3.AppendFormatted(checkpoint.Slot.StartFloor);
			text3.AppendLiteral(" 层");
			ImGui.TextWrapped(text3);
		}
		else if (_ddHost?.ActiveFarming?.Session.PersistPause != null)
		{
			ImGui.TextWrapped("本组通关并回到入口后暂停。");
		}
		(string, bool)? checkpointIssue = _checkpointIssue;
		if (checkpointIssue.HasValue)
		{
			ImGui.TextWrapped(checkpointIssue.GetValueOrDefault().Item1);
		}
		if (!active && ((object)checkpoint != null || checkpointIssue.HasValue))
		{
			if (ImGui.Button("清除暂停状态##fsf_clear_pause"))
			{
				FsdControlResult clearResult = DiscardProgressionPauseCheckpoint();
				if (!clearResult.Ok)
				{
					_farmingError = clearResult.Error;
				}
			}
			if (ImGui.IsItemHovered())
			{
				ImGui.SetTooltip("仅清除插件本地暂停记录（FsdProgressionPause.json），不会删除游戏内深宫存档。");
			}
			ImGui.SameLine();
			ImGui.TextDisabled("仅清除本地暂停记录，不删游戏存档");
		}
		else if (active && _ddHost?.ActiveFarming?.Session.PersistPause != null)
		{
			if (ImGui.Button("取消本组暂停##fsf_cancel_pending_pause"))
			{
				_ddHost.ActiveFarming.Session.PersistPause = null;
				_farmingError = null;
			}
		}
		if (_ddHost?.FsdActive == true)
		{
			if (ProgressionPauseLocked)
			{
				RunHost ddHost = _ddHost;
				if (ddHost != null && !string.IsNullOrEmpty(ddHost.CurrentStatus))
				{
					ImGui.TextWrapped(ddHost.CurrentStatus);
				}
			}
			ImU8String text = new ImU8String(6, 2);
			text.AppendLiteral("完成循环：");
			text.AppendFormatted(_ddHost.CompletedLoops);
			text.AppendLiteral("/");
			text.AppendFormatted(_ddHost.Infinite ? "∞" : ((object)_ddHost.TargetLoops));
			ImGui.TextDisabled(text);
			if (farmingMode == FarmingMode.DeepProgression || farmingMode == FarmingMode.SpeedLeveling || farmingMode == FarmingMode.Hoard)
			{
				ImU8String text2 = new ImU8String(5, 1);
				text2.AppendLiteral("失败重试：");
				text2.AppendFormatted(_ddHost.FarmingFailures);
				ImGui.TextDisabled(text2);
			}
			if (farmingMode == FarmingMode.HoardDiscovery)
			{
				ImU8String text3 = new ImU8String(5, 1);
				text3.AppendLiteral("宝藏发现：");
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
		DrawSessionStats();
	}

	private DateTime _sessionStatsCopiedUntilUtc;

	private string _incidentDirectoryNotice;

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
		if (stats == null)
		{
			return;
		}
		Section("收获统计");
		float width = ImGui.GetContentRegionAvail().X;
		Vector2 start = ImGui.GetCursorScreenPos();
		float height = Em * 2.8f;
		Vector2 end = start + new Vector2(width, height);
		var draw = ImGui.GetWindowDrawList();
		draw.AddRectFilled(start, end, 0xa92a1010, Em * .35f);
		draw.AddRect(start, end, 0xff897d77, Em * .35f);
		(string Label, string Value)[] cells =
		{
			("有效时长", stats.EffectiveTimeText),
			("已挖宝藏", stats.HoardsAcquired.ToString()),
			("跳过宝藏", stats.HoardsSkipped.ToString()),
			("每小时宝藏", stats.HoardsPerHourText),
			("异常记录", stats.Incidents.ToString())
		};
		float left = start.X + Em * .55f;
		float top = start.Y + Em * .22f;
		float cellWidth = (width - Em * 1.1f) / 3f;
		for (int i = 0; i < cells.Length; i++)
		{
			ImGui.SetCursorScreenPos(new Vector2(left + i % 3 * cellWidth, top + i / 3 * Em * .95f));
			ImGui.AlignTextToFramePadding();
			ImGui.TextDisabled(cells[i].Label);
			ImGui.SameLine();
			ImGui.TextColored(Gold, cells[i].Value);
		}
		float buttonY = top + Em * .95f;
		ImGui.SetCursorScreenPos(new Vector2(end.X - Em * 10.4f, buttonY));
		if (ImGui.SmallButton("重置统计##sessionStatsReset"))
		{
			stats.Reset();
			_sessionStatsCopiedUntilUtc = default(DateTime);
		}
		ImGui.SameLine();
		string copyLabel = DateTime.UtcNow < _sessionStatsCopiedUntilUtc ? "已复制" : "复制战绩";
		if (ImGui.SmallButton(copyLabel + "##sessionStatsCopy"))
		{
			ImGui.SetClipboardText(stats.FormatSummaryText());
			_sessionStatsCopiedUntilUtc = DateTime.UtcNow.AddSeconds(1.5);
		}
		ImGui.SetCursorScreenPos(new Vector2(start.X, end.Y + Em * .25f));
	}
}
