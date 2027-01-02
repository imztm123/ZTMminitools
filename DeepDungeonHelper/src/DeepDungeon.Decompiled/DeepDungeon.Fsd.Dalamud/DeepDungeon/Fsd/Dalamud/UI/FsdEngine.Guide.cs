// Theme preview modification, 2026-12-26. Original license applies.
// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-23.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using static DeepDungeon.Fsd.Dalamud.GuideTheme;

namespace DeepDungeon.Fsd.Dalamud;

internal partial class FsdEngine
{
	private enum Page { Explore, Map, Treasure, Assist, Settings, Help, Combined }
	private static string[] Pages => L10n.Labels(PagesZh, PagesEn);
	private static readonly string[] PagesZh = { "探索", "地图", "寻宝", "辅助", "设置", "说明" };
	private static readonly string[] PagesEn = { "Run", "Map", "Loot", "Assist", "Settings", "Guide" };
	private Page _guidePage;
#if !DDH_GLOBAL
	private DateTime _qqGroupCopiedUntilUtc;
#endif
	private const string DiscordInvite = "https://discord.gg/9p9yw6bqPb";
	private DateTime _discordCopiedUntilUtc;

    internal static ImGuiWindowFlags BodyScrollFlags(bool map) =>
        map ? ImGuiWindowFlags.AlwaysVerticalScrollbar : ImGuiWindowFlags.None;

	internal void DrawGuide(Action<Action<uint>> drawHeight, Action drawPrivacy = null)
	{
		bool applySavedTheme = false;
		using var theme = new GuideTheme.Scope();
		var p = ImGui.GetCursorScreenPos();
		var end = p + ImGui.GetContentRegionAvail();
		var dl = ImGui.GetWindowDrawList();
		if (Block) dl.AddRectFilled(p - new Vector2(9,5),end + new Vector2(9,4),0xffbfc5c3u);
        else if (Wild)
			dl.AddRectFilled(p - new Vector2(9,5), end + new Vector2(9,4), 0xff151719u);
		else dl.AddRectFilledMultiColor(p - new Vector2(9, 5), end + new Vector2(9, 4),
			0xba472f29, 0xc0442e28, 0xbb392020, 0xbb422925);
		dl.AddRect(p - new Vector2(10, 6), end + new Vector2(10, 5), Block ? 0xff606965u : Wild ? 0xff000000u : 0xff17121bu, Light ? 0 : 6);
        if (GuideArt.ShowBanner(ImGui.GetContentRegionAvail().Y, Em))
            GuideArt.Banner();
        DrawFeatureSearch();
		float width = (ImGui.GetContentRegionAvail().X - 5) / 6;
		for (int i = 0; i < Pages.Length; i++)
		{
			if (i > 0) ImGui.SameLine(0, 1);
			if (Bevel("##guide" + i, Pages[i], width, _guidePage == (Page)i, true)) Show((Page)i);
		}

        float height = Math.Max(Em * 3, ImGui.GetContentRegionAvail().Y);
        // Map and item size depend on available width. Auto-hiding the bar
        // can otherwise add enough height to bring it back on every other frame.
        var scroll = BodyScrollFlags(_guidePage==Page.Map);
        bool visible = ImGui.BeginChild("##guideBody" + (int)_guidePage, new Vector2(0, height),false,scroll);
		try
		{
			if (visible)
			{
				ImGui.Indent(Em * .8f);
				try
				{
                    if (_resetScroll) { ImGui.SetScrollY(0); _resetScroll=false; }
                    GuideBody(drawHeight,drawPrivacy,ref applySavedTheme);
				}
				finally
				{
					ImGui.Unindent(Em * .8f);
				}
			}
		}
		finally { ImGui.EndChild(); ScrollToSection = null; }

		DrawEntranceNotice(ImGui.IsWindowAppearing(),_currentInDeepDungeon || IsRunActive);
        if (applySavedTheme) GuideTheme.SelectTheme(_configuration.UiThemeId);
	}

	private void DrawIcon(uint icon)
	{
		float size = ImGui.GetFrameHeight();
		PaintIcon(icon, ImGui.GetCursorScreenPos(), size);
		ImGui.Dummy(new Vector2(size));
		ImGui.SameLine();
	}

	private void DrawField(string name, uint icon)
	{
		float start = ImGui.GetCursorPosX();
		ImGui.AlignTextToFramePadding();
		ImGui.TextUnformatted(name);
		SameLineAt(start + Math.Max(Em * (L10n.English ? 7.6f : 6f), ImGui.CalcTextSize(name).X + Em * .6f));
		DrawIcon(icon);
		ImGui.SetNextItemWidth(-Em);
	}

	private void DrawQuickCommands()
	{
        if (DrawManualBinding!=null)
        {
            Section(L10n.Text("临时手动接管","Manual control"));
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(L10n.Text("接管 / 继续","Pause / resume"));
            InlineIfFits(Em*12);
            DrawManualBinding();
            WrapColor(MutedText,L10n.Text("仅自动探索入本后生效。按一次接管，再按一次继续。组队只暂停本机，倒计时仍在继续。",
                "During an automatic run, press once to take control and again to resume. Only this client pauses. The duty timer keeps running."));
        }
		Section(L10n.Text("快捷指令", "Commands"));
		DrawQuickCommandTable("##fsdQuickCommandsCommon", FsdCommandCatalog.Common);
		if (ImGui.CollapsingHeader(L10n.Text("高级与维护命令##fsdQuickCommandsAdvanced", "Advanced and maintenance##fsdQuickCommandsAdvanced")))
		{
			DrawQuickCommandTable("##fsdQuickCommandsAdvancedTable", FsdCommandCatalog.AdvancedCommands);
		}
	}

	private static void DrawQuickCommandTable(string id, FsdCommandEntry[] entries)
	{
		if (!ImGui.BeginTable(id, 2, ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.BordersInnerH))
		{
			return;
		}
		try
		{
			ImGui.TableSetupColumn("##command", ImGuiTableColumnFlags.WidthStretch, 1f);
			ImGui.TableSetupColumn("##copy", ImGuiTableColumnFlags.WidthFixed, Em * 4.5f);
			for (int i = 0; i < entries.Length; i++)
			{
				FsdCommandEntry entry = entries[i];
				ImGui.TableNextRow();
				ImGui.TableSetColumnIndex(0);
				ImGui.TextUnformatted(entry.Syntax);
				if (FsdCommandCatalog.IsDangerous(entry))
				{
					ImGui.TextColored(GuideTheme.Light ? GuideTheme.Rgb(0x912e1b) : new Vector4(1f, 0.55f, 0.35f, 1f), entry.Summary + L10n.Text(" 危险命令：复制后请先填写占位符并确认。", " Review risky commands and replace placeholders before use."));
				}
				else
				{
					ImGui.TextDisabled(entry.Summary);
				}
				ImGui.TableSetColumnIndex(1);
				if (ImGui.SmallButton(L10n.Text("复制##", "Copy##") + id + "_" + i))
				{
					ImGui.SetClipboardText(FsdCommandCatalog.CopyTemplate(entry));
				}
				if (ImGui.IsItemHovered())
				{
					ImGui.SetTooltip(L10n.Text("复制命令模板", "Copy template"));
				}
			}
		}
		finally
		{
			ImGui.EndTable();
		}
	}

	private static void DrawAcknowledgements()
	{
		Section(L10n.Text("致谢", "Acknowledgements"));
		const string quote = "We stand on the shoulders of giants.";
		string thanks = L10n.Text("感谢每一位分享经验、反馈问题的玩家。你们的智慧，让 DDH 不断成长。",
			"To everyone who has helped shape DDH: this project is better because of you.");
		float width = ImGui.GetContentRegionAvail().X;
		float left = ImGui.GetCursorPosX();

		void CenterLine(string text, bool emphasize = false)
		{
			var size = ImGui.CalcTextSize(text);
			if (size.X > width)
			{
				WrapColor(emphasize ? Gold : Ivory,text);
				return;
			}
			float margin = MathF.Max(0, (width - size.X) * .5f);
			ImGui.SetCursorPosX(left + margin);
			var pos = ImGui.GetCursorScreenPos();
			ImGui.TextColored(emphasize ? Gold : Ivory, text);
			if (!emphasize) return;

			// Thicken the lettering without switching fonts or changing the page scale.
			ImGui.GetWindowDrawList().AddText(pos + Vector2.UnitX, ImGui.GetColorU32(Gold), text);
			if (margin >= Em * 1.6f)
			{
				var mid = pos + Vector2.UnitY * (size.Y * .5f);
				Diamond(mid - Vector2.UnitX * Em, Em * .28f);
				Diamond(mid + Vector2.UnitX * (size.X + Em), Em * .28f);
			}
		}

		CenterLine(quote, true);
		int split = thanks.IndexOf(L10n.English ? ':' : '。') + 1;
		if (split > 0 && ImGui.CalcTextSize(thanks).X > width)
		{
			CenterLine(thanks[..split]);
			CenterLine(thanks[split..].TrimStart());
		}
		else CenterLine(thanks);
		ImGui.Spacing();
	}

	private void DrawGuideChecks()
    {
		Section(L10n.Text("出发前请确认", "Before you start"));
		ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + MathF.Max(1,ImGui.GetContentRegionAvail().X - Em * .8f));
		ImGui.BulletText(L10n.Text("请在自动输出插件中开启非战斗时主动攻击。", "Allow your rotation plugin to initiate attacks out of combat."));
        ImGui.BulletText(FsdStartupPolicy.CastMovementCheck);
		ImGui.BulletText(L10n.Text("请关闭其他插件的自动选取目标功能。", "Disable automatic targeting in other plugins."));
		ImGui.BulletText(L10n.Text("请关闭其他插件的移动速度修正。", "Disable movement speed changes in other plugins."));
		ImGui.BulletText(L10n.Text("请关闭 BossMod 插件，防止抢控制权。", "Disable BossMod to avoid conflicting controls."));
		ImGui.BulletText(L10n.Text("挑战「死灵术士」对电脑性能要求较高，请勿限制在低帧率。", "For solo climbs, avoid low frame rate caps. Good performance is essential."));
		ImGui.PopTextWrapPos();
        LobbyLinks();
		Section(L10n.Text("探索配套", "Companion plugins"));
		DrawCompanions(false);
		if (Bevel("##reviewStartup", L10n.Text("查看审查报告", "Review setup"), ImGui.GetContentRegionAvail().X))
			RequestStartupReport();
    }

    private static void CommunityLine(string text)
    {
        // The guide's outer wrap boundary extends underneath the action
        // column. Limit each line to this nested cell, with a small gutter.
        float right=ImGui.GetCursorPosX()+MathF.Max(1,ImGui.GetContentRegionAvail().X-Em*.7f);
        ImGui.PushTextWrapPos(right);
        try { ImGui.TextUnformatted(text); }
        finally { ImGui.PopTextWrapPos(); }
    }

	private void DrawGuideHelp()
	{
		Section(L10n.Text("深宫引路人", "Deep Dungeon Helper"));
		DrawIcon(GuideIcons.Guide);
		ImGui.TextWrapped(L10n.Text("深层迷宫之中，机遇与危险往往只有一步之遥。无论是寻找埋藏的宝藏、强化聚魔装备，还是挑战「死灵术士」，深宫引路人都将为你的探索之旅提供帮助。", "Hunt for the Accursed Hoard, strengthen your aetherpool gear or take on the Necromancer challenge with Deep Dungeon Helper."));
		float qqIndent = ImGui.GetFrameHeight() + ImGui.GetStyle().ItemSpacing.X;
		ImGui.Indent(qqIndent);
		if (ImGui.BeginTable("##qqGroupGuide", 2, ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoPadOuterX | ImGuiTableFlags.NoPadInnerX))
		{
			ImGui.TableSetupColumn("##qqGroupText", ImGuiTableColumnFlags.WidthStretch, 1f);
			float joinWidth=TextW(L10n.Text("加入 Discord","Join Discord"))+2*ImGui.GetStyle().FramePadding.X;
            ImGui.TableSetupColumn("##qqGroupCopy", ImGuiTableColumnFlags.WidthFixed, MathF.Max(joinWidth+2,Em*6));
#if !DDH_GLOBAL
			ImGui.TableNextRow();
			ImGui.TableSetColumnIndex(0);
			ImGui.AlignTextToFramePadding();
			CommunityLine(L10n.Text("欢迎加入 QQ 群 1141438784，寻找队友、交流经验，一起排查卡点、提出新需求，抢先体验测试版。", "Join QQ group 1141438784 to find teammates, share tips, troubleshoot and try beta builds."));
			ImGui.TableSetColumnIndex(1);
			string copyLabel = DateTime.UtcNow < _qqGroupCopiedUntilUtc ? L10n.Text("已复制##copyDdhQqGroup", "Copied##copyDdhQqGroup") : L10n.Text("复制群号##copyDdhQqGroup", "Copy ID##copyDdhQqGroup");
			if (ImGui.SmallButton(copyLabel))
			{
				ImGui.SetClipboardText("1141438784");
				_qqGroupCopiedUntilUtc = DateTime.UtcNow.AddSeconds(2.0);
			}
#endif
			ImGui.TableNextRow();
			ImGui.TableSetColumnIndex(0);
			ImGui.AlignTextToFramePadding();
			CommunityLine(L10n.Text("加入 Discord，自查常见问题、发帖求助、获取或分享预设。", "Join Discord to troubleshoot common issues, ask for help and share presets."));
			ImGui.TableSetColumnIndex(1);
			if (ImGui.SmallButton(L10n.Text("加入 Discord##ddhDiscord", "Join Discord##ddhDiscord")))
			{
				try { global::Dalamud.Utility.Util.OpenLink(DiscordInvite); }
				catch
				{
					ImGui.SetClipboardText(DiscordInvite);
					_discordCopiedUntilUtc = DateTime.UtcNow.AddSeconds(4);
				}
			}
			if (ImGui.IsItemHovered()) ImGui.SetTooltip(DiscordInvite);
			if (DateTime.UtcNow < _discordCopiedUntilUtc) ImGui.TextWrapped(L10n.Text("打开失败，已复制链接。", "Could not open browser. Link copied."));
			ImGui.EndTable();
		}
		ImGui.Unindent(qqIndent);
		DrawAcknowledgements();
		if (ImGui.CollapsingHeader(L10n.Text("开源与协议##fsdOpenSourceLicense", "Source and license##fsdOpenSourceLicense")))
		{
			ImGui.PushTextWrapPos(ImGui.GetWindowWidth() - Em * 1.6f);
			string releaseDateLine = string.IsNullOrWhiteSpace(_hostReleaseDate)
				? string.Empty
				: L10n.Text("；最近修改日期：", ". Updated ") + _hostReleaseDate;
			ImGui.TextWrapped(L10n.Text("本插件（深宫引路人 / Deep Dungeon Helper）基于开源项目 transparent-duck/NewFolder3 二次修改与扩展。修改者：LeftEarbud", "Deep Dungeon Helper is based on transparent-duck/NewFolder3. Modified and extended by LeftEarbud") + releaseDateLine + L10n.Text("。", "."));
			ImGui.TextWrapped(L10n.Text("本插件整体遵循 GNU GPLv3 协议发布，按现状（AS IS）提供，\n不提供任何形式的质保（NO WARRANTY），使用风险由使用者自行承担。", "Released under GNU GPLv3, provided AS IS with NO WARRANTY.\nUse at your own risk."));
			ImGui.TextWrapped(L10n.Text("原项目：https://github.com/transparent-duck/NewFolder3", "Upstream https://github.com/transparent-duck/NewFolder3"));
			ImGui.TextWrapped(L10n.Text("本插件源码仓库：https://github.com/imztm123/ZTMminitools", "Source https://github.com/imztm123/ZTMminitools"));
			ImGui.TextWrapped(L10n.Text("独立仓库：https://github.com/imztm123/DeepDungeonHelper", "Standalone https://github.com/imztm123/DeepDungeonHelper"));
			ImGui.PopTextWrapPos();
		}
		DrawSupporters();
	}
}
