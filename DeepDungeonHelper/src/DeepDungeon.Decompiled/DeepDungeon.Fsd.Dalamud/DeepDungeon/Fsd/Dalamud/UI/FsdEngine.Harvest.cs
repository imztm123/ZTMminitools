#nullable enable
using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using DeepDungeon.Fsd.Dalamud.Runtime;
using DeepDungeon.Fsd.Runtime;
using static DeepDungeon.Fsd.Dalamud.GuideTheme;

namespace DeepDungeon.Fsd.Dalamud;

internal partial class FsdEngine
{
	private readonly HarvestHistory _history;
	private HarvestRecord? _summary, _lastHarvest;
	private int _historyPage;
	private bool _confirmClear;
	private string? _exportPath, _summaryNotice;

	private void FinishHarvest(HarvestRecord record)
	{
		_summary = null;
		_lastHarvest = record;
		_historyPage = 0;
		_confirmClear = false;
		if (!_history.Save(record)) Service.Log.Warning("[DDH] " + _history.Error);
		if (record.Result == "已完成" && _configuration.ShowRunSummary && _configuration.AutoShowRunSummary &&
			(!_configuration.SuppressBackgroundSummary || Win32WindowFlasher.GameInForeground()))
			OpenHarvest(record);
	}

	private void OpenHarvest(HarvestRecord record)
	{
		_summaryNotice = null;
		_summary = record;
	}

	private void DrawSummarySettings()
	{
		Section("探索结算");
		var s = _configuration;
		bool enabled = s.ShowRunSummary;
		if (ImGui.Checkbox("启用探索结算面板", ref enabled))
		{
			s.ShowRunSummary = enabled;
			if (!enabled) _summary = null;
			s.Save();
		}
		if (!enabled || !ImGui.CollapsingHeader("结算显示方式")) return;
		bool automatic = s.AutoShowRunSummary;
		if (ImGui.RadioButton("完成后自动显示", automatic)) { s.AutoShowRunSummary = true; s.Save(); }
		ImGui.SameLine();
		if (ImGui.RadioButton("仅点击收获统计时显示", !automatic)) { s.AutoShowRunSummary = false; s.Save(); }
		ImGui.BeginDisabled(!s.AutoShowRunSummary);
		bool quiet = s.SuppressBackgroundSummary;
		if (ImGui.Checkbox("后台运行时不自动弹出", ref quiet)) { s.SuppressBackgroundSummary = quiet; s.Save(); }
		ImGui.EndDisabled();
		ImGui.TextWrapped("在「探索」页点击「收获统计」可查看本次或最近一次结算。探索记录独立保存在本地。");
	}

	private void DrawHarvestHistory()
	{
		if (!ImGui.CollapsingHeader("探索记录##harvestHistory"))
		{
			_confirmClear = false;
			return;
		}
		if (ImGui.IsItemToggledOpen()) { _history.Load(); _historyPage = 0; }
		if (_history.Error != null) ImGui.TextColored(ErrorText, _history.Error);
		var rows = _history.Rows;
		if (rows.Count == 0) { ImGui.TextDisabled("暂无记录。探索结束后自动保存到本地。"); return; }
		const int pageSize = 8;
		int pages = (rows.Count + pageSize - 1) / pageSize;
		_historyPage = Math.Clamp(_historyPage, 0, pages - 1);
		if (ImGui.BeginTable("##harvestLog", 6, ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH))
		{
			try
			{
				ImGui.TableSetupColumn("日期", ImGuiTableColumnFlags.WidthStretch, 1.2f);
				ImGui.TableSetupColumn("区域 · 层段", ImGuiTableColumnFlags.WidthStretch, 2.8f);
				ImGui.TableSetupColumn("时长", ImGuiTableColumnFlags.WidthStretch, 1.5f);
				ImGui.TableSetupColumn("获得");
				ImGui.TableSetupColumn("跳过");
				ImGui.TableSetupColumn("每小时");
				ImGui.TableHeadersRow();
				for (int i = _historyPage * pageSize; i < Math.Min(rows.Count, (_historyPage + 1) * pageSize); ++i)
				{
					var r = rows[i];
					ImGui.TableNextRow();
					ImGui.TableSetColumnIndex(0);
					ImGui.TextUnformatted(r.StartedUtc.ToLocalTime().ToString("MM/dd"));
					ImGui.TableSetColumnIndex(1);
					ImGui.TextUnformatted(r.Area + " " + r.Segment);
					if (ImGui.IsItemHovered()) ImGui.SetTooltip($"{r.StartedUtc.ToLocalTime():yyyy-MM-dd HH:mm}  v{r.Version}\n{r.Mode} · {r.Result} · {r.Loops} 轮 · 异常 {r.Incidents} 次");
					ImGui.TableSetColumnIndex(2);
					ImGui.TextUnformatted(r.Clock);
					ImGui.TableSetColumnIndex(3);
					ImGui.TextColored(Gold, r.Found.ToString());
					ImGui.TableSetColumnIndex(4);
					ImGui.TextUnformatted(r.Skipped.ToString());
					ImGui.TableSetColumnIndex(5);
					ImGui.TextUnformatted(r.Rate);
				}
			}
			finally { ImGui.EndTable(); }
		}
		long found = _history.TotalFound;
		TimeSpan duration = _history.TotalDuration;
		ImGui.TextColored(Gold, $"累计宝藏 {found:N0} 个　有效时长 {(int)duration.TotalHours} 小时 {duration.Minutes} 分　平均 {SessionStatsTracker.Rate(found, duration)} 个/小时");
		if (pages > 1)
		{
			if (ImGui.SmallButton("上一页##history")) _historyPage = Math.Max(0, _historyPage - 1);
			ImGui.SameLine();
			ImGui.TextUnformatted($"{_historyPage + 1} / {pages}");
			ImGui.SameLine();
			if (ImGui.SmallButton("下一页##history")) _historyPage = Math.Min(pages - 1, _historyPage + 1);
			ImGui.SameLine();
		}
		if (ImGui.SmallButton("导出 CSV")) _exportPath = _history.Export();
		ImGui.SameLine();
		if (!_confirmClear)
		{
			if (ImGui.SmallButton("清空记录")) _confirmClear = true;
		}
		else
		{
			if (ImGui.SmallButton("确认清空全部历史") && _history.Save(null))
			{
				_confirmClear = false;
				_lastHarvest = _summary = null;
				_exportPath = null;
			}
			ImGui.SameLine();
			if (ImGui.SmallButton("取消##clearHistory")) _confirmClear = false;
		}
		if (_exportPath != null)
		{
			if (ImGui.SmallButton("复制导出路径")) ImGui.SetClipboardText(_exportPath);
			ImGui.TextWrapped(_exportPath);
		}
	}

	private static Vector4 StatBackground => Rgb(Block ? 0xd9dfd5 : Wild ? 0xf6e9cb : 0x202039);

	// Draw a theme-specific chest above the report without loading extra assets.
	private static void DrawHarvestEmblem()
	{
		var dl = ImGui.GetWindowDrawList();
		float w = ImGui.GetContentRegionAvail().X;
		var center = ImGui.GetCursorScreenPos() + new Vector2(w * .5f, 1.9f * Em);
		float u = Em / 6f;
		Vector2 P(float x, float y) => center + new Vector2(x, y) * u;
		uint C(int rgb) => ImGui.GetColorU32(Rgb(rgb));
		uint ink = C(Block ? 0x242921 : Wild ? 0x1c160f : 0x100f24);
		uint brass = C(Block ? 0xffd573 : Wild ? 0xe9cd91 : 0xffde83);
		uint wood = C(Block ? 0x99531f : Wild ? 0x99613b : 0x695599);
		float radius = Light ? 0 : u * 1.8f;
		void Rect(int x, int y, int x2, int y2, uint c) => dl.AddRectFilled(P(x,y), P(x2,y2), c, radius);
		for (int sign = -1; sign <= 1; sign += 2)
		{
			dl.AddLine(P(sign*16,0), P(sign*49,0), ImGui.GetColorU32(Gold), u*.48f);
			Diamond(P(sign*52,0), u*2.3f);
			if (Block)
			{
				for (int j = 0; j < 3; j++) Rect(sign*21-1+j*sign*5, -4, sign*21+1+j*sign*5, -2, C(0x487436));
			}
			else if (Wild)
			{
				for (int j = 0; j < 6; j++) dl.AddLine(P(sign*(18+j*3),2), P(sign*(20+j*3),-2-j%3), ink, 1);
				dl.AddLine(P(sign*13,-6), P(sign*18,-10), ink, 1.6f);
			}
			else
			{
				Diamond(P(sign*22,-5), u*2);
				Diamond(P(sign*36,4), u*1.5f);
				dl.AddCircleFilled(P(sign*42,-4), u*.75f, brass);
			}
		}
		Rect(-12,-8,12,9,ink);
		Rect(-11,-7,11,8,wood);
		Rect(-10,-7,10,-5,brass);
		Rect(-9,-6,-7,8,brass);
		Rect(7,-6,9,8,brass);
		Rect(-12,-2,12,0,ink);
		Rect(-3,-3,3,4,ink);
		Rect(-2,-2,2,3,brass);
		Rect(-1,-1,1,1,ink);
		ImGui.Dummy(new Vector2(w, Em * 3.7f));
	}

	internal void DrawRunSummary()
	{
		if (_summary is not { } r || !_configuration.ShowRunSummary) return;
		if (r.Result == "探索中" && _ddHost?.HarvestSnapshot("探索中") is { } live) r = live;
		using var colors = new GuideTheme.ColorScope();
		using var theme = new GuideTheme.Scope();
		var viewport = ImGui.GetMainViewport();
		ImGui.SetNextWindowPos(viewport.WorkPos + viewport.WorkSize * .5f, ImGuiCond.Appearing, new Vector2(.5f));
		ImGui.SetNextWindowSize(new Vector2(Em * 26, 0), ImGuiCond.Always);
		ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(1.3f, .85f) * Em);
		ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, Light ? 0f : Em * .55f);
		try
		{
			if (!ImGui.Begin("探索结算###DDHHarvest", ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize |
				ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.AlwaysAutoResize)) return;
			DrawHarvestEmblem();
			Ornament(r.Result == "已完成" ? "探 索 完 成" : r.Result == "探索中" ? "探 索 进 度" : "探 索 结 算", true);
			ImGui.Spacing();
			void Row(string key, string value, bool highlight = false)
			{
				ImGui.SetCursorPosX(ImGui.GetCursorPosX() + Em);
				ImGui.TextColored(Ivory, key);
				ImGui.SameLine(ImGui.GetWindowWidth() - ImGui.CalcTextSize(value).X - Em * 2.3f);
				ImGui.TextColored(highlight ? Gold : Ivory, value);
			}
			Row("探索区域", r.Area + " · " + r.Segment);
			Row("探索模式", r.Mode);
			Row("有效时长", r.Clock);
			Row("完成循环", $"{r.Loops} 次");
			ImGui.Separator();
			Row("获得宝藏", $"{r.Found} 个", true);
			Row("跳过宝藏", $"{r.Skipped} 个");
			Row("平均效率", r.Rate == "--" ? "不足 2 分钟" : r.Rate + " 个/小时", true);
			if (r.Incidents > 0) Row("异常记录", $"{r.Incidents} 次");
			if (r.Result is not ("已完成" or "探索中")) Row("结束状态", r.Result);
			ImGui.Spacing();
			Ornament("愿你此行满载而归。", false);
			ImGui.Spacing();
			float width = (ImGui.GetContentRegionAvail().X - ImGui.GetStyle().ItemSpacing.X) * .5f;
			RefreshCompanions(false);
			bool disabled = IsRunActive || _currentInDeepDungeon || ProgressionPauseLocked || _bridgeLeaveDutyContext != null ||
				_bridgeDeleteSaveContext != null || _bridgeDeleteSaveFlow != null || GetPalantirStartupBlockMessage() != null;
			ImGui.BeginDisabled(disabled);
			bool again = Bevel("##exploreAgain", "再次探索", width, true);
			ImGui.EndDisabled();
			if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip("按探索页当前设置重新开始。请先退本并结束当前任务。");
			ImGui.SameLine();
			if (Bevel("##dismissSummary", "关闭", width)) _summary = null;
			if (again && !disabled)
			{
				var result = StartSelectedFarming(new FsdStartRequest());
				if (result.Ok) _summary = null;
				else { _summary = r; _summaryNotice = result.Error; }
			}
			if (_summaryNotice != null) ImGui.TextWrapped(_summaryNotice);
		}
		finally { ImGui.End(); ImGui.PopStyleVar(2); }
	}
}
