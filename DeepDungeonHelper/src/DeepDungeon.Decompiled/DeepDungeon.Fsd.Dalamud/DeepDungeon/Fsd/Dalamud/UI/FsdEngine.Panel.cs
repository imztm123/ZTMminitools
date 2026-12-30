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
				Section(page == Page.Map ? L10n.Text("楼层地图与特殊道具", "Deep dungeon map and items") : L10n.Text("当前状态", "Status"));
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
				if (!flag && EntranceActivity!=null) ImGui.TextColored(Gold,CurrentActivitySnapshot.DungeonName??L10n.Text("前往入口","Entrance"));
                    else if (!flag) ImGui.TextDisabled(L10n.Text("当前不在深宫或独立副本内", "Outside a deep dungeon or instance"));
				else if (ptr == null) ImGui.TextColored(GuideTheme.Light ? GuideTheme.Rgb(0x912e1b) : new Vector4(1f, .4f, .4f, 1), L10n.Text("游戏事件框架暂不可用", "Game event framework unavailable"));
				else if (ptr2 == null) ImGui.TextColored(GuideTheme.Light ? GuideTheme.Rgb(0x912e1b) : new Vector4(1f, .6f, .2f, 1), L10n.Text("未检测到深宫实例", "No deep dungeon detected"));
				else
				{
					ImGui.TextColored(Light ? Rgb(0x374327) : new Vector4(.58f, .95f, .7f, 1), L10n.Text("已进入深层迷宫", "In a deep dungeon"));
					if (_dutyState?.Floor is > 0)
					{
						ImGui.SameLine();
						ImGui.TextUnformatted((L10n.English ? $"   Floor {_dutyState.Floor}" : L10n.Chinese($"　 第 {_dutyState.Floor} 层")));
					}
				}
				float leftEnd = ImGui.GetItemRectMax().X;
				FsdActivitySnapshot activitySnapshot = CurrentActivitySnapshot;
				string activityLabel = EntranceActivity ?? FsdActivityPresenter.Label(in activitySnapshot);
				Vector2 activitySize = ImGui.CalcTextSize(activityLabel);
				float activityRight = edge.X - Em * 0.6f;
				float activityX = activityRight - activitySize.X;
				if (activityX >= leftEnd + Em * .45f)
				{
					ImGui.SetCursorScreenPos(new Vector2(activityX, origin.Y));
					ImGui.AlignTextToFramePadding();
				}
				WrapColor(ActivityToneColor(FsdActivityPresenter.Tone(in activitySnapshot)), activityLabel);
				if (ImGui.IsItemHovered())
				{
					ImGui.SetTooltip(EntranceActivity!=null ? _ddHost!.CurrentStatus : FsdActivityPresenter.Tooltip(in activitySnapshot));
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
					Section(L10n.Text("操作提示", "Controls"));
					ImGui.TextWrapped(L10n.Text("左键点击房间前往该处，右键查看房间详情。悬停查看道具说明，点击可用道具或魔石即可使用。", "Left-click a room to move there. Right-click for details. Hover over items for descriptions and click to use items or magicite."));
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
			text4.AppendLiteral(L10n.Text("深宫界面错误：", "Dungeon UI error: "));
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
			Section(L10n.Text("地图设置", "Map settings"));
			DrawField(L10n.Text("底图来源", "Map source"), GuideIcons.Layers);
			if (ImGui.Combo("##fsdFloorMapSource", ref currentItem, FloorMapSources, FloorMapSources.Length))
			{
				_configuration.UseBuiltInFloorMaps = currentItem == 1;
				_configuration.Save();
				FloorMapSource.Select(_configuration.UseBuiltInFloorMaps);
			}
			ImGui.EndDisabled();
			WrapColor(MutedText,L10n.Text("探索开始后，无法切换底图来源。", "Cannot switch maps during a run."));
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
		if (ImGui.Checkbox(L10n.Text("使用详细地图##fsdDetailedMap", "Detailed maps##fsdDetailedMap"), ref v))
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
				text = (_detailedMapHostOptions.ContributesAnonymousEvidence ? L10n.Text("深宫宝藏存在某些规律，使用这些经验以加速探索。启用该项目会下载该层级的详细地图，并上传深宫信息以共建。上传内容不含个人标识。", "Use shared patterns to find hoards faster. Downloads detailed floor maps and uploads dungeon data without personal identifiers.") : L10n.Text("深宫宝藏存在某些规律，使用这些经验以加速探索。", "Use known patterns to locate hoards faster."));
			}
			else
			{
				text = L10n.Text("此构建未配置详细地图服务。", "No map service configured for this build.");
			}
			ImGui.BeginTooltip();
			ImGui.PushTextWrapPos(ImGui.GetFontSize() * 32f);
			ImGui.TextUnformatted(text);
			if (!flag)
			{
				ImGui.Spacing();
				ImGui.TextDisabled(L10n.Text("所选场景尚未发布详细地图资料版本。", "No detailed map available for this area."));
			}
			ImGui.PopTextWrapPos();
			ImGui.EndTooltip();
		}
		if (v && detailedMapCatalogStatusSnapshot.HasValue && detailedMapCatalogStatusSnapshot.GetValueOrDefault().RetryAvailable)
		{
			ImGui.SameLine();
			if (ImGui.SmallButton(L10n.Text("重试下载##fsdDetailedMapRetry", "Retry##fsdDetailedMapRetry")))
			{
				_detailedMapCatalogManager.RetryUpdate(enabled: true, scenarioKey, runActive);
			}
		}
		if (!hasOnlineCatalogService)
		{
			ImGui.TextWrapped(L10n.Text("此构建未配置详细地图服务。", "No map service configured for this build."));
		}
		else if (flag && _configuration.UseDetailedMap)
		{
			DetailedMapCatalogStatusSnapshot value = detailedMapCatalogStatusSnapshot.Value;
			ImGui.TextDisabled((value.ReleaseId == null) ? L10n.Text("资料版本: 不可用", "Version unavailable") : (L10n.Text("数据版本: ", "Data version: ") + value.ReleaseId));
			if (value.CandidateCount > 0)
			{
				double value2 = (double)value.KnownSuccessorCount / (double)value.CandidateCount * 100.0;
				ImU8String text2 = new ImU8String(13, 3);
				text2.AppendLiteral(L10n.Text("详细宝藏数据: ", "Hoard data: "));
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
