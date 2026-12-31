#nullable enable
using System;
using System.Linq;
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
		if ((record.Result == "已完成" || record.Climb != null) && _configuration.ShowRunSummary && _configuration.AutoShowRunSummary &&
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
		Section(L10n.Text("探索结算", "Run summary"));
		var s = _configuration;
		bool enabled = s.ShowRunSummary;
		if (ImGui.Checkbox(L10n.Text("启用探索结算面板", "Enable run summary"), ref enabled))
		{
			s.ShowRunSummary = enabled;
			if (!enabled) _summary = null;
			s.Save();
		}
		if (!enabled || !ImGui.CollapsingHeader(L10n.Text("结算显示方式", "Display options"))) return;
		bool automatic = s.AutoShowRunSummary;
		if (ImGui.RadioButton(L10n.Text("完成后自动显示", "Show on completion"), automatic)) { s.AutoShowRunSummary = true; s.Save(); }
		InlineIfFits(Em*16);
		if (ImGui.RadioButton(L10n.Text("仅手动查看结算", "Only when clicking Run stats"), !automatic)) { s.AutoShowRunSummary = false; s.Save(); }
		ImGui.BeginDisabled(!s.AutoShowRunSummary);
		bool quiet = s.SuppressBackgroundSummary;
		if (ImGui.Checkbox(L10n.Text("后台运行时不自动弹出", "Keep hidden in the background"), ref quiet)) { s.SuppressBackgroundSummary = quiet; s.Save(); }
		ImGui.EndDisabled();
		ImGui.TextWrapped(L10n.Text("挖宝显示收获统计，其他模式显示探索战绩。可在「探索」页手动查看。探索记录独立保存在本地。", "Click Run stats on the Run tab for your current or latest summary. History is stored locally."));
	}

	private void DrawHarvestHistory()
	{
		if (!ImGui.CollapsingHeader(L10n.Text("探索记录##harvestHistory", "Run history##harvestHistory")))
		{
			_confirmClear = false;
			return;
		}
		if (ImGui.IsItemToggledOpen()) { _history.Load(); _historyPage = 0; }
		if (_history.Error != null) ImGui.TextColored(ErrorText, _history.Error);
		var rows = _history.Rows;
		if (rows.Count == 0) { WrapColor(MutedText,L10n.Text("暂无记录。探索结束后自动保存到本地。", "No records yet. Runs are saved locally on completion.")); return; }
		const int pageSize = 8;
		int pages = (rows.Count + pageSize - 1) / pageSize;
		_historyPage = Math.Clamp(_historyPage, 0, pages - 1);
		float minWidth=Em*(L10n.English ? 49 : 41);
		bool scroll=ImGui.GetContentRegionAvail().X<minWidth;
		var flags=ImGuiTableFlags.RowBg | ImGuiTableFlags.BordersInnerH;
		if (scroll) flags|=ImGuiTableFlags.ScrollX;
		if (ImGui.BeginTable("##harvestLog",7,flags,scroll ? new Vector2(0,Em*(Math.Min(pageSize,rows.Count)*2.1f+3)) : Vector2.Zero,scroll?minWidth:0))
		{
			try
			{
				ImGui.TableSetupColumn(L10n.Text("日期", "Date"), ImGuiTableColumnFlags.WidthStretch, 1.2f);
				ImGui.TableSetupColumn(L10n.Text("区域 · 层段", "Area · Floors"), ImGuiTableColumnFlags.WidthStretch, 2.8f);
				ImGui.TableSetupColumn(L10n.Text("模式", "Mode"), ImGuiTableColumnFlags.WidthStretch, 1.65f);
				ImGui.TableSetupColumn(L10n.Text("时长", "Time"), ImGuiTableColumnFlags.WidthStretch, 1.5f);
				ImGui.TableSetupColumn(L10n.Text("获得", "Found"));
				ImGui.TableSetupColumn(L10n.Text("跳过", "Missed"));
				ImGui.TableSetupColumn(L10n.Text("每小时", "Rate/h"));
				ImGui.TableHeadersRow();
				for (int i = _historyPage * pageSize; i < Math.Min(rows.Count, (_historyPage + 1) * pageSize); ++i)
				{
					var r = rows[i];
					ImGui.TableNextRow();
					ImGui.TableSetColumnIndex(0);
					ImGui.TextUnformatted(r.StartedUtc.ToLocalTime().ToString("MM/dd"));
					ImGui.TableSetColumnIndex(1);
					ImGui.TextWrapped(r.Area + " " + r.Segment);
					if (ImGui.IsItemHovered()) ImGui.SetTooltip((L10n.English ? $"{r.StartedUtc.ToLocalTime():yyyy-MM-dd HH:mm}  v{r.Version}\n{r.ModeLabel} · {r.Outcome} · {r.Loops} loops · {r.Incidents} errors" : L10n.Chinese($"{r.StartedUtc.ToLocalTime():yyyy-MM-dd HH:mm}  v{r.Version}\n{r.ModeLabel} · {r.Outcome} · {r.Loops} 轮 · 异常 {r.Incidents} 次")));
					ImGui.TableSetColumnIndex(2);
					if (r.Climb != null && _configuration.ShowRunSummary)
                {
                    if (ImGui.Selectable(r.ModeLabel + "##battle" + i)) OpenHarvest(r);
                }
                else ImGui.TextWrapped(r.ModeLabel);
					if (ImGui.IsItemHovered()) ImGui.SetTooltip(r.ModeLabel);
					ImGui.TableSetColumnIndex(3);
					ImGui.TextUnformatted(r.Clock);
					ImGui.TableSetColumnIndex(4);
					ImGui.TextColored(Gold, r.Found.ToString());
					ImGui.TableSetColumnIndex(5);
					ImGui.TextUnformatted(r.Skipped.ToString());
					ImGui.TableSetColumnIndex(6);
					ImGui.TextUnformatted(r.Found > 0 ? r.Rate : "—");
				}
			}
			finally { ImGui.EndTable(); }
		}
		long found = _history.TotalFound;
		TimeSpan total = _history.TotalDuration;
		TimeSpan duration = _history.HoardDuration;
		WrapColor(Gold, L10n.English
			? $"Total {found:N0} hoards   Average {SessionStatsTracker.Rate(found, duration)}/h"
			: L10n.Chinese($"累计宝藏 {found:N0} 个　平均 {SessionStatsTracker.Rate(found, duration)} 个/小时"));
		WrapColor(Gold, L10n.English
			? $"Hoard time {(int)duration.TotalHours} h {duration.Minutes} min   Total time {(int)total.TotalHours} h {total.Minutes} min"
			: L10n.Chinese($"挖宝有效时长 {(int)duration.TotalHours} 小时 {duration.Minutes} 分　总使用时长 {(int)total.TotalHours} 小时 {total.Minutes} 分"));
		if (ImGui.IsItemHovered()) ImGui.SetTooltip(L10n.Text("仅获得宝藏的记录计入挖宝有效时长和平均效率。总使用时长包含所有探索记录。", "Only runs with hoards count toward hoard time and the average. Total time includes all runs."));
		if (pages > 1)
		{
			if (ImGui.SmallButton(L10n.Text("上一页##history", "Previous##history"))) _historyPage = Math.Max(0, _historyPage - 1);
			ImGui.SameLine();
			ImGui.TextUnformatted($"{_historyPage + 1} / {pages}");
			ImGui.SameLine();
			if (ImGui.SmallButton(L10n.Text("下一页##history", "Next##history"))) _historyPage = Math.Min(pages - 1, _historyPage + 1);
			InlineIfFits(Em*7);
		}
		if (ImGui.SmallButton(L10n.Text("导出 CSV", "Export CSV"))) _exportPath = _history.Export();
		InlineIfFits(Em*11);
		if (!_confirmClear)
		{
			if (Danger(L10n.Text("清空记录", "Clear history"))) _confirmClear = true;
		}
		else
		{
			if (Danger(L10n.Text("确认清空全部历史", "Confirm clear all")) && _history.Save(null))
			{
				_confirmClear = false;
				_lastHarvest = _summary = null;
				_exportPath = null;
			}
			InlineIfFits(Em*6);
			if (ImGui.SmallButton(L10n.Text("取消##clearHistory", "Cancel##clearHistory"))) _confirmClear = false;
		}
		if (_exportPath != null)
		{
			if (ImGui.SmallButton(L10n.Text("复制导出路径", "Copy file path"))) ImGui.SetClipboardText(_exportPath);
			ImGui.TextWrapped(_exportPath);
		}
	}

	private static Vector4 StatBackground => Rgb(Block ? 0xd9dfd5 : Wild ? 0x302a25 : 0x202039);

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
		DrawPartyMonitor();
		if (_summary is not { } r || !_configuration.ShowRunSummary) return;
		if (r.Result == "探索中" && _ddHost?.HarvestSnapshot("探索中") is { } live) r = live;
		using var colors = new GuideTheme.ColorScope();
		using var theme = new GuideTheme.Scope();
		var viewport = ImGui.GetMainViewport();
		ImGui.SetNextWindowPos(viewport.WorkPos + viewport.WorkSize * .5f, ImGuiCond.Appearing, new Vector2(.5f));
		ImGui.SetNextWindowSize(new Vector2(Math.Min(viewport.WorkSize.X-2*Em,Em * (r.Climb == null ? 27 : 31)), 0), ImGuiCond.Always);
		ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(1.3f, .85f) * Em);
		ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, Light ? 0f : Em * .55f);
		try
		{
			if (!ImGui.Begin(L10n.Text("探索结算###DDHHarvest", "Run summary###DDHHarvest"), ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.NoResize |
				ImGuiWindowFlags.NoSavedSettings | ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.AlwaysAutoResize)) return;
			if (r.Climb == null) DrawHarvestEmblem();
			Ornament(r.Result == "已完成" ? L10n.Text("探 索 完 成", "Run complete") : r.Result == "探索中" ? L10n.Text("探 索 进 度", "In progress") : L10n.Text("探 索 结 算", "Run summary"), true);
			ImGui.Spacing();
			void Row(string key, string value, bool highlight = false)
			{
				ImGui.SetCursorPosX(ImGui.GetCursorPosX() + Em);
				ImGui.TextColored(Ivory, key);
				float right = ImGui.GetWindowWidth() - TextW(value) - Em * 2.3f;
				if (right > ImGui.GetItemRectMax().X - ImGui.GetWindowPos().X + Em*.5f) ImGui.SameLine(right);
				WrapColor(highlight ? Gold : Ivory, value);
			}
			Row(L10n.Text("探索区域", "Area"), r.Area + " · " + r.Segment);
			Row(L10n.Text("探索模式", "Mode"), r.ModeLabel);
			Row(L10n.Text("有效时长", "Active time"), r.Clock);
			Row(L10n.Text("完成循环", "Loops"), (L10n.English ? $"{r.Loops}" : L10n.Chinese($"{r.Loops} 次")));
			ImGui.Separator();
			if (r.Climb is { } climb)
        {
            var job = climb.Attempts.LastOrDefault()?.Job ?? 0;
            Row(L10n.Text("职业 · 楼层","Job · Floor"), $"{JobLabel(job)}   {climb.Floor} / {climb.Target}",true);
            Row(L10n.Text("平均每层","Per floor"),Elapsed(climb.Average(r.Ticks)));
            if (r.Result == "探索中") Row(climb.Mode is 4 or 6 or 8 && climb.Target == (r.Dungeon == 1 ? 200 : 100)
                        ? L10n.Text("预计登顶还需","Time to summit") : L10n.Text("预计剩余时间","Remaining"),Elapsed(climb.Estimate(r.Ticks)));
            Row(L10n.Text("击杀 · 开箱","Kills · Coffers"),$"{climb.Kills}  /  {climb.Chests}");
            Row(L10n.Text("魔陶器 · 恢复药","Items · Potions"),$"{climb.Items}  /  {climb.Potions}");
            Row(L10n.Text("触发陷阱 · 重生","Traps · Raises"),$"{climb.Traps}  /  {climb.Raises}");
            ImGui.Separator();
            var attempts = PastAttempts(r.Dungeon, climb.Mode).Where(a => a.Job == job).ToArray();
            Row(L10n.Text("个人最佳楼层","Personal best"),Math.Max(attempts.Select(a=>a.Best).DefaultIfEmpty().Max(),climb.Floor).ToString(),true);
            Row(L10n.Text("最快登顶","Fastest summit"),Fastest(attempts));
        }
        else
        {
        Row(L10n.Text("获得宝藏", "Hoards"), (L10n.English ? $"{r.Found}" : L10n.Chinese($"{r.Found} 个")), true);
			Row(L10n.Text("跳过宝藏", "Skipped"), (L10n.English ? $"{r.Skipped}" : L10n.Chinese($"{r.Skipped} 个")));
			Row(L10n.Text("平均效率", "Rate"), r.Rate == "--" ? L10n.Text("不足 2 分钟", "Under 2 min") : r.Rate + L10n.Text(" 个/小时", " / hour"), true);
			}
			if (r.Incidents > 0) Row(L10n.Text("异常记录", "Errors"), (L10n.English ? $"{r.Incidents}" : L10n.Chinese($"{r.Incidents} 次")));
			if (r.Result is not ("已完成" or "探索中")) Row(L10n.Text("结束状态", "Outcome"), r.Outcome);
			ImGui.Spacing();
			Ornament(L10n.Text("愿你此行满载而归。", "May you return laden with treasure."), false);
			ImGui.Spacing();
			float width = (ImGui.GetContentRegionAvail().X - ImGui.GetStyle().ItemSpacing.X) * .5f;
			RefreshCompanions(false);
			bool disabled = IsRunActive || _currentInDeepDungeon || ProgressionPauseLocked || _bridgeLeaveDutyContext != null ||
				_bridgeDeleteSaveContext != null || _bridgeDeleteSaveFlow != null || GetPalantirStartupBlockMessage() != null;
			ImGui.BeginDisabled(disabled);
			bool again = Bevel("##exploreAgain", L10n.Text("再次探索", "Run again"), width, true);
			ImGui.EndDisabled();
			if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled)) ImGui.SetTooltip(L10n.Text("按探索页当前设置重新开始。请先退本并结束当前任务。", "Restart with current settings. Leave the duty and finish the active run first."));
			ImGui.SameLine();
			if (Bevel("##dismissSummary", L10n.Text("关闭", "Disable"), width)) _summary = null;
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
