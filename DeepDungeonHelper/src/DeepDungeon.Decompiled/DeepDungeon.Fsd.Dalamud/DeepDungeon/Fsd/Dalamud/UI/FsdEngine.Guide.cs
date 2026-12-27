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
	private static readonly string[] Pages = { "探索", "地图", "寻宝", "辅助", "设置", "说明" };
	private Page _guidePage;
	private DateTime _qqGroupCopiedUntilUtc;
	private const string DiscordInvite = "https://discord.gg/9p9yw6bqPb";
	private DateTime _discordCopiedUntilUtc;

	internal void DrawGuide(Action<Action<uint>> drawHeight)
	{
		bool applySavedTheme = false;
		using var theme = new GuideTheme.Scope();
		var p = ImGui.GetCursorScreenPos();
		var end = p + ImGui.GetContentRegionAvail();
		var dl = ImGui.GetWindowDrawList();
		if (Block) dl.AddRectFilled(p - new Vector2(9,5),end + new Vector2(9,4),0xffbfc5c3u);
        else if (Wild)
			dl.AddRectFilled(p - new Vector2(9,5), end + new Vector2(9,4), 0xffc6dfe9u);
		else dl.AddRectFilledMultiColor(p - new Vector2(9, 5), end + new Vector2(9, 4),
			0xba472f29, 0xc0442e28, 0xbb392020, 0xbb422925);
		dl.AddRect(p - new Vector2(10, 6), end + new Vector2(10, 5), Block ? 0xff606965u : Wild ? 0xff000000u : 0xff17121bu, Light ? 0 : 6);
		GuideWordmark.Draw();
		if (!Block) Ornament("深层迷宫探索助手", true);
		float width = (ImGui.GetContentRegionAvail().X - 5) / 6;
		for (int i = 0; i < Pages.Length; i++)
		{
			if (i > 0) ImGui.SameLine(0, 1);
			if (Bevel("##guide" + i, Pages[i], width, _guidePage == (Page)i, true)) _guidePage = (Page)i;
		}

		float height = Math.Max(Em * 3, ImGui.GetContentRegionAvail().Y - Em * 1.75f);
		bool visible = ImGui.BeginChild("##guideBody" + (int)_guidePage, new Vector2(0, height));
		try
		{
			if (visible)
			{
				ImGui.Indent(Em * .8f);
				try
				{
					if (_guidePage == Page.Help) DrawGuideHelp();
					else
					{
						DrawGuidePanel(_guidePage);
						if (_guidePage == Page.Settings)
						{
							applySavedTheme = GuideTheme.ThemePicker(_configuration);
							DrawDesktopOptions();
							drawHeight(DrawIcon);
							DrawMapOptions(Map.FloorMapSource.Live, _ddHost?.AssistModeActive ?? false);
							DrawQuickCommands();
							DrawNotificationSettings();
						}
						if (_guidePage == Page.Assist) DrawAssistant(false);
					}
				}
				finally
				{
					ImGui.Unindent(Em * .8f);
				}
			}
		}
		finally { ImGui.EndChild(); }
		Ornament("愿你此行满载而归。", false);
		if (applySavedTheme) GuideTheme.SelectTheme(_configuration.UiThemeId);
	}

	private void DrawIcon(uint icon)
	{
		var size = new Vector2(ImGui.GetFrameHeight());
		var image = GetIconTexture(icon);
		if (image != null && image.TryGetWrap(out var texture, out _) && texture != null)
		{
			var p = ImGui.GetCursorScreenPos();
			ImGui.GetWindowDrawList().AddImage(texture.Handle, p, p + size, Vector2.Zero, Vector2.One, ImGui.GetColorU32(Vector4.One));
		}
		ImGui.Dummy(size);
		ImGui.SameLine();
	}

	private void DrawField(string name, uint icon)
	{
		float start = ImGui.GetCursorPosX();
		ImGui.AlignTextToFramePadding();
		ImGui.TextUnformatted(name);
		ImGui.SameLine(start + Em * 6.6f);
		DrawIcon(icon);
		ImGui.SetNextItemWidth(-Em);
	}

	private void DrawQuickCommands()
	{
		Section("快捷指令");
		DrawQuickCommandTable("##fsdQuickCommandsCommon", FsdCommandCatalog.Common);
		if (ImGui.CollapsingHeader("高级与维护命令##fsdQuickCommandsAdvanced"))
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
					ImGui.TextColored(GuideTheme.Light ? GuideTheme.Rgb(0x912e1b) : new Vector4(1f, 0.55f, 0.35f, 1f), entry.Summary + " 危险命令：复制后请先填写占位符并确认。");
				}
				else
				{
					ImGui.TextDisabled(entry.Summary);
				}
				ImGui.TableSetColumnIndex(1);
				if (ImGui.SmallButton("复制##" + id + "_" + i))
				{
					ImGui.SetClipboardText(FsdCommandCatalog.CopyTemplate(entry));
				}
				if (ImGui.IsItemHovered())
				{
					ImGui.SetTooltip("复制命令模板");
				}
			}
		}
		finally
		{
			ImGui.EndTable();
		}
	}

	private void DrawGuideHelp()
	{
		Section("深宫引路人");
		DrawIcon(21);
		ImGui.TextWrapped("深层迷宫之中，机遇与危险往往只有一步之遥。无论是寻找埋藏的宝藏、强化聚魔装备，还是挑战「死灵术士」，深宫引路人都将为你的探索之旅提供帮助。");
		float qqIndent = ImGui.GetFrameHeight() + ImGui.GetStyle().ItemSpacing.X;
		ImGui.Indent(qqIndent);
		if (ImGui.BeginTable("##qqGroupGuide", 2, ImGuiTableFlags.SizingStretchProp | ImGuiTableFlags.NoPadOuterX | ImGuiTableFlags.NoPadInnerX))
		{
			ImGui.TableSetupColumn("##qqGroupText", ImGuiTableColumnFlags.WidthStretch, 1f);
			ImGui.TableSetupColumn("##qqGroupCopy", ImGuiTableColumnFlags.WidthFixed, Em * 8.8f);
			ImGui.TableNextRow();
			ImGui.TableSetColumnIndex(0);
			ImGui.AlignTextToFramePadding();
			ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + MathF.Max(1f, ImGui.GetContentRegionAvail().X));
			ImGui.TextWrapped("欢迎加入 QQ 群 1141438784，寻找队友、交流经验，一起排查卡点、提出新需求，抢先体验测试版。");
			ImGui.PopTextWrapPos();
			ImGui.TableSetColumnIndex(1);
			string copyLabel = DateTime.UtcNow < _qqGroupCopiedUntilUtc ? "已复制##copyDdhQqGroup" : "复制群号##copyDdhQqGroup";
			if (ImGui.SmallButton(copyLabel))
			{
				ImGui.SetClipboardText("1141438784");
				_qqGroupCopiedUntilUtc = DateTime.UtcNow.AddSeconds(2.0);
			}
			ImGui.TableNextRow();
			ImGui.TableSetColumnIndex(0);
			ImGui.AlignTextToFramePadding();
			ImGui.TextWrapped("欢迎加入 Discord，约队爬塔、交流攻略、反馈问题。  " + DiscordInvite);
			ImGui.TableSetColumnIndex(1);
			if (ImGui.SmallButton("加入 Discord##ddhDiscord"))
			{
				try { global::Dalamud.Utility.Util.OpenLink(DiscordInvite); }
				catch
				{
					ImGui.SetClipboardText(DiscordInvite);
					_discordCopiedUntilUtc = DateTime.UtcNow.AddSeconds(4);
				}
			}
			if (DateTime.UtcNow < _discordCopiedUntilUtc) ImGui.TextWrapped("打开失败，已复制链接。");
			ImGui.EndTable();
		}
		ImGui.Unindent(qqIndent);
		Section("出发前请确认");
		ImGui.PushTextWrapPos(ImGui.GetWindowWidth() - Em * 1.6f);
		ImGui.BulletText("请在自动输出插件中开启非战斗时主动攻击。");
		ImGui.BulletText("请关闭其他插件的自动选取目标功能。");
		ImGui.BulletText("请关闭其他插件的移动速度修正。");
		ImGui.BulletText("请关闭 BossMod 插件，防止抢控制权。");
		ImGui.BulletText("挑战「死灵术士」对电脑性能要求较高，请勿限制在低帧率。");
		ImGui.PopTextWrapPos();
		Section("探索配套");
		DrawCompanions(false);
		if (ImGui.CollapsingHeader("开源与协议##fsdOpenSourceLicense"))
		{
			ImGui.PushTextWrapPos(ImGui.GetWindowWidth() - Em * 1.6f);
			string releaseDateLine = string.IsNullOrWhiteSpace(_hostReleaseDate)
				? string.Empty
				: "；最近修改日期：" + _hostReleaseDate;
			ImGui.TextWrapped("本插件（深宫引路人 / Deep Dungeon Helper）基于开源项目 transparent-duck/NewFolder3 二次修改与扩展。修改者：LeftEarbud" + releaseDateLine + "。");
			ImGui.TextWrapped("本插件整体遵循 GNU GPLv3 协议发布，按现状（AS IS）提供，\n不提供任何形式的质保（NO WARRANTY），使用风险由使用者自行承担。");
			ImGui.TextWrapped("原项目：https://github.com/transparent-duck/NewFolder3");
			ImGui.TextWrapped("本插件源码仓库：https://github.com/imztm123/ZTMminitools");
			ImGui.TextWrapped("独立仓库：https://github.com/imztm123/DeepDungeonHelper");
			ImGui.PopTextWrapPos();
		}
	}
}
