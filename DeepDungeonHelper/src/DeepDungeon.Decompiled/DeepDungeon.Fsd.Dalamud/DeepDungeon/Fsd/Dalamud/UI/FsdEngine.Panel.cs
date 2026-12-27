// Theme preview modification, 2026-12-26. Original license applies.
// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-23.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Map;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;
using static DeepDungeon.Fsd.Dalamud.GuideTheme;

namespace DeepDungeon.Fsd.Dalamud;

internal partial class FsdEngine
{
	public void DrawDeepDungeonFormalPanel()
	{
		using var colors = new GuideTheme.ColorScope();
		DrawGuidePanel(Page.Combined);
	}

	private static Vector4 ActivityToneColor(FsdActivityTone tone)
	{
		if (Light) return tone switch
		{
			FsdActivityTone.Error => Rgb(0x912e1b),
			FsdActivityTone.Waiting or FsdActivityTone.Combat => Rgb(0x78430e),
			FsdActivityTone.Muted => MutedText,
			_ => Rgb(0x374327)
		};
		return tone switch
		{
			FsdActivityTone.Error => new Vector4(1f, 0.45f, 0.45f, 1f),
			FsdActivityTone.Waiting => new Vector4(1f, 0.78f, 0.35f, 1f),
			FsdActivityTone.Combat => new Vector4(1f, 0.6f, 0.3f, 1f),
			FsdActivityTone.Complete => new Vector4(0.58f, 0.95f, 0.7f, 1f),
			FsdActivityTone.Muted => new Vector4(0.7f, 0.68f, 0.64f, 1f),
			_ => new Vector4(0.58f, 0.95f, 0.7f, 1f)
		};
	}

	private unsafe void DrawGuidePanel(Page page)
	{
		try
		{
			bool flag = DeepDungeonHelper.IsInDeepDungeon();
			EventFramework* ptr = EventFramework.Instance();
			InstanceContentDeepDungeon* ptr2 = null;
			if (flag && ptr != null)
			{
				ptr2 = ptr->GetInstanceContentDeepDungeon();
			}
			ILiveFloorMaps live = FloorMapSource.Live;
			bool running = _ddHost?.AssistModeActive ?? false;
			if (page != Page.Explore && page != Page.Combined) live?.UpdateExportStatus();
			if (page is Page.Explore or Page.Map or Page.Combined)
			{
				Section(page == Page.Map ? "楼层地图与特殊道具" : "当前状态");
				var origin = ImGui.GetCursorScreenPos();
				float available = ImGui.GetContentRegionAvail().X;
				var edge = origin + new Vector2(available - Em, ImGui.GetFrameHeight());
				var draw = ImGui.GetWindowDrawList();
				draw.AddRectFilled(origin, edge, Block ? 0xffc6d4c7u : Wild ? 0xff82b4cbu : 0xa92a1010u, Em * .35f);
				draw.AddRect(origin, edge, Light ? 0xff000000u : 0xff897d77u, Em * .35f);
				draw.AddCircleFilled(origin + new Vector2(Em, ImGui.GetFrameHeight() / 2), Em * .29f,
					ptr2 != null ? 0xffacf79a : 0xffb2a99e);
				float left = ImGui.GetCursorPosX();
				ImGui.SetCursorPosX(left + 1.85f * Em);
				ImGui.AlignTextToFramePadding();
				if (!flag) ImGui.TextDisabled("当前不在深宫或独立副本内");
				else if (ptr == null) ImGui.TextColored(GuideTheme.Light ? GuideTheme.Rgb(0x912e1b) : new Vector4(1f, .4f, .4f, 1), "游戏事件框架暂不可用");
				else if (ptr2 == null) ImGui.TextColored(GuideTheme.Light ? GuideTheme.Rgb(0x912e1b) : new Vector4(1f, .6f, .2f, 1), "未检测到深宫实例");
				else
				{
					ImGui.TextColored(Light ? Rgb(0x374327) : new Vector4(.58f, .95f, .7f, 1), "已进入深层迷宫");
					if (_dutyState?.Floor is > 0)
					{
						ImGui.SameLine();
						ImGui.TextUnformatted($"　 第 {_dutyState.Floor} 层");
					}
				}
				float leftEnd = ImGui.GetItemRectMax().X;
				FsdActivitySnapshot activitySnapshot = CurrentActivitySnapshot;
				string activityLabel = FsdActivityPresenter.Label(in activitySnapshot);
				Vector2 activitySize = ImGui.CalcTextSize(activityLabel);
				float activityRight = edge.X - Em * 0.6f;
				float activityX = Math.Max(leftEnd + Em * 0.45f, activityRight - activitySize.X);
				ImGui.SetCursorScreenPos(new Vector2(activityX, origin.Y));
				ImGui.AlignTextToFramePadding();
				ImGui.TextColored(ActivityToneColor(FsdActivityPresenter.Tone(in activitySnapshot)), activityLabel);
				if (ImGui.IsItemHovered())
				{
					ImGui.SetTooltip(FsdActivityPresenter.Tooltip(in activitySnapshot));
				}
			}
			if (page is Page.Map or Page.Combined)
			{
				if (ptr2 != null)
				{
					DrawDeepDungeonMiniMap(ptr2, showActions: false);
					DrawSelectedRoomPresentation(ptr2);
				}
				if (page == Page.Map)
				{
					Section("操作提示");
					ImGui.TextWrapped("左键点击房间前往该处，右键查看房间详情。悬停查看道具说明，点击可用道具或魔石即可使用。");
				}
			}
			if (page is Page.Explore or Page.Combined) DrawExplore(running, flag, live);
			if (page == Page.Combined) DrawMapOptions(live, running);
			if (page is Page.Treasure or Page.Combined) DrawFarmingOptions();
			try
			{
				bool flag4 = _ddHost?.AssistModeActive ?? false;
				if (((live != null) & flag4) && ptr2 != null)
				{
					FloorWorkDebugSnapshot floorWorkDebugSnapshot = _ddHost?.FloorController?.GetDebugSnapshot();
					if ((object)floorWorkDebugSnapshot != null && floorWorkDebugSnapshot.Work.Count > 0)
					{
						DrawFloorWorkOverlay(floorWorkDebugSnapshot.Work);
					}
				}
			}
			catch
			{
			}
		}
		catch (Exception ex)
		{
			Vector4 col = ErrorText;
			ImU8String text4 = new ImU8String(25, 1);
			text4.AppendLiteral("深宫界面错误：");
			text4.AppendFormatted(ex.Message);
			ImGui.TextColored(in col, text4);
		}
		ImGui.Spacing();
	}

	private void DrawMapOptions(ILiveFloorMaps live, bool running)
	{
		if (live != null)
		{
			int currentItem = (_configuration.UseBuiltInFloorMaps ? 1 : 0);
			ImGui.BeginDisabled(running || ProgressionPauseLocked);
			Section("地图设置");
			DrawField("底图来源", 7);
			if (ImGui.Combo("##fsdFloorMapSource", ref currentItem, FloorMapSources, FloorMapSources.Length))
			{
				_configuration.UseBuiltInFloorMaps = currentItem == 1;
				_configuration.Save();
				FloorMapSource.Select(_configuration.UseBuiltInFloorMaps);
			}
			ImGui.EndDisabled();
			ImGui.TextDisabled("探索开始后，无法切换底图来源。");
		}
		DrawDetailedMapSettings(running);
	}

	private void DrawDetailedMapSettings(bool runActive)
	{
		if (!IsFixedFloorsetHoard)
		{
			return;
		}
		if (!_detailedMapHostOptions.HasOnlineCatalogService)
		{
			return;
		}
		string scenarioKey = DetailedMapCatalogManager.GetScenarioKey(_fsfScenarioIndex);
		bool flag = scenarioKey != null;
		bool hasOnlineCatalogService = _detailedMapHostOptions.HasOnlineCatalogService;
		bool v = (flag & hasOnlineCatalogService) && _configuration.UseDetailedMap;
		DetailedMapCatalogStatusSnapshot? detailedMapCatalogStatusSnapshot = (((flag & hasOnlineCatalogService) && _configuration.UseDetailedMap) ? new DetailedMapCatalogStatusSnapshot?(_detailedMapCatalogManager.GetStatus(enabled: true, scenarioKey)) : ((DetailedMapCatalogStatusSnapshot?)null));
		ImGui.Spacing();
		ImGui.BeginDisabled(!flag || !hasOnlineCatalogService || ProgressionPauseLocked);
		if (ImGui.Checkbox("使用详细地图##fsdDetailedMap", ref v))
		{
			_configuration.UseDetailedMap = v;
			_configuration.Save();
			_detailedMapCatalogManager.Update(v, scenarioKey, runActive);
		}
		ImGui.EndDisabled();
		ImGui.SameLine();
		ImGui.TextDisabled("(?)");
		if (ImGui.IsItemHovered())
		{
			string text;
			if (hasOnlineCatalogService)
			{
				text = (_detailedMapHostOptions.ContributesAnonymousEvidence ? "深宫宝藏存在某些规律，使用这些经验以加速探索。启用该项目会下载该层级的详细地图，并上传深宫信息以共建。上传内容不含个人标识。" : "深宫宝藏存在某些规律，使用这些经验以加速探索。");
			}
			else
			{
				text = "此构建未配置详细地图服务。";
			}
			ImGui.BeginTooltip();
			ImGui.PushTextWrapPos(ImGui.GetFontSize() * 32f);
			ImGui.TextUnformatted(text);
			if (!flag)
			{
				ImGui.Spacing();
				ImGui.TextDisabled("所选场景尚未发布详细地图资料版本。");
			}
			ImGui.PopTextWrapPos();
			ImGui.EndTooltip();
		}
		if (v && detailedMapCatalogStatusSnapshot.HasValue && detailedMapCatalogStatusSnapshot.GetValueOrDefault().RetryAvailable)
		{
			ImGui.SameLine();
			if (ImGui.SmallButton("重试下载##fsdDetailedMapRetry"))
			{
				_detailedMapCatalogManager.RetryUpdate(enabled: true, scenarioKey, runActive);
			}
		}
		if (!hasOnlineCatalogService)
		{
			ImGui.TextWrapped("此构建未配置详细地图服务。");
		}
		else if (flag && _configuration.UseDetailedMap)
		{
			DetailedMapCatalogStatusSnapshot value = detailedMapCatalogStatusSnapshot.Value;
			ImGui.TextDisabled((value.ReleaseId == null) ? "资料版本: 不可用" : ("数据版本: " + value.ReleaseId));
			if (value.CandidateCount > 0)
			{
				double value2 = (double)value.KnownSuccessorCount / (double)value.CandidateCount * 100.0;
				ImU8String text2 = new ImU8String(13, 3);
				text2.AppendLiteral("详细宝藏数据: ");
				text2.AppendFormatted(value.KnownSuccessorCount);
				text2.AppendLiteral("/");
				text2.AppendFormatted(value.CandidateCount);
				text2.AppendLiteral(" (");
				text2.AppendFormatted(value2, "F1");
				text2.AppendLiteral("%)");
				ImGui.TextDisabled(text2);
			}
			if (!value.HasValidCatalog || value.Checking || value.Message.Contains("failed", StringComparison.OrdinalIgnoreCase) || value.Message.Contains("invalid", StringComparison.OrdinalIgnoreCase))
			{
				ImGui.TextWrapped(value.Message);
			}
		}
	}
}
