// Theme preview modification, 2026-12-26. Original license applies.
using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using DeepDungeon.Fsd.Runtime;

namespace DeepDungeon.Fsd.Dalamud;

public static class GuideTheme
{
	internal static float Em => ImGui.GetFontSize();

    // GetCursorPosX already includes a table cell's origin. Passing that
    // value to SameLine(offset) would add the column offset a second time.
    public static void SameLineAt(float windowX)
    {
        ImGui.SameLine();
        if (windowX>ImGui.GetCursorPosX()) ImGui.SetCursorPosX(windowX);
    }
    internal static int FitThreeColumns(float available,float itemWidth,float gap)
    {
        // Keep a couple of pixels per item for fractional UI scaling.
        float cell=MathF.Ceiling(itemWidth)+2;
        return available>=3*cell+2*gap ? 3 : available>=2*cell+gap ? 2 : 1;
    }

    public static bool NextItemFits(float width)
    {
        var previous=ImGui.GetItemRectMax();
        float right=ImGui.GetCursorScreenPos().X+ImGui.GetContentRegionAvail().X;
        return previous.X+ImGui.GetStyle().ItemSpacing.X+width+1<=right;
    }

	public const string DefaultId = "starlight-gold", PaperId = "wildfire", BlockId = "block-ruins";
	public static string CurrentId { get; private set; } = DefaultId;
	public static bool Wild => CurrentId == PaperId;
	public static bool Block => CurrentId == BlockId;
	public static bool Light => Block;
	public static void SelectTheme(string? id) => CurrentId = id is PaperId or BlockId ? id : DefaultId;
	private static readonly string[] LanguageNames = ["简体中文", "繁體中文", "English"];

	private static readonly (string Id, string Button, string Label, string English)[] Themes =
	{
		(DefaultId, "##ddhStar", "落星矿井", "Starfall Mine"),
		(PaperId, "##ddhWild", "永夜荒原", "Evernight Wilds"),
		(BlockId, "##ddhBlock", "方块遗迹", "Block Ruins")
	};

	// Only manual choices belong in UiThemeId. A random pick lives for one plugin session.
	internal static void StartSession(FsdSettings settings, Random random)
	{
		SelectTheme(settings.UseFixedUiTheme ? settings.UiThemeId : Themes[random.Next(Themes.Length)].Id);
	}

	public static Vector4 Rgb(int c) => new((c >> 16 & 255)/255f, (c >> 8 & 255)/255f, (c & 255)/255f, 1);
	private static Vector4 Tint(int rgb, float alpha) => Rgb(rgb) with { W = alpha };
	public static Vector4 Gold => Block ? Rgb(0x18461d) : Wild ? Rgb(0xf3cf8b) : Rgb(0xffdb74);
	internal static Vector4 Ivory => Colors[(int)ImGuiCol.Text];
	internal static Vector4 MutedText => Colors[(int)ImGuiCol.TextDisabled];
	internal static Vector4 LightPopupBackground => Colors[(int)ImGuiCol.PopupBg];
	internal static Vector4 SuccessText => Light ? Rgb(0x174a26) : Wild ? Rgb(0xb6d492) : Rgb(0x8fe9a9);
	internal static Vector4 WarningText => Light ? Rgb(0x6b390c) : Rgb(0xffcd74);
	internal static Vector4 ErrorText => Light ? Rgb(0x812115) : Wild ? Rgb(0xffa68a) : Rgb(0xff8880);

	private static readonly Vector4[] Mine = BuildColors(DefaultId);
	private static readonly Vector4[] Camp = BuildColors(PaperId);
	private static readonly Vector4[] Stone = BuildColors(BlockId);
	private static Vector4[] Colors => Block ? Stone : Wild ? Camp : Mine;

	private static Vector4[] BuildColors(string id)
	{
		var colors = new Vector4[(int)ImGuiCol.Count];
		void Set(ImGuiCol slot, int mine, int camp, int stone, float alpha = 1f)
			=> colors[(int)slot] = Tint(id == BlockId ? stone : id == PaperId ? camp : mine, alpha);

		//                              落星矿井   永夜荒原   方块遗迹
		Set(ImGuiCol.Text,              0xfffcf1, 0xf1e9d8, 0x191d18);
		Set(ImGuiCol.TextDisabled,      0xc5c9df, 0xc5bcab, 0x393e37);
		Set(ImGuiCol.WindowBg,          0x181a33, 0x191715, 0xc3c5bf);
		Set(ImGuiCol.ChildBg,           0x23233e, 0x191715, 0xc3c5bf);
		Set(ImGuiCol.PopupBg,           0x1b1d38, 0x26221f, 0xc3c5bf);
		Set(ImGuiCol.Border,            0xb6b3c8, 0x786858, 0x191d19);
		colors[(int)ImGuiCol.BorderShadow] = Vector4.Zero;
		Set(ImGuiCol.FrameBg,           0x101229, 0x25211f, 0xb2b8ae);
		Set(ImGuiCol.FrameBgHovered,    0x2e3563, 0x463a30, 0xc5cfbf);
		Set(ImGuiCol.FrameBgActive,     0x3b4170, 0x624635, 0xb0ca9e);
		Set(ImGuiCol.TitleBg,           0x1f213b, 0x211e1c, 0xa2a49e);
		Set(ImGuiCol.TitleBgActive,     0x2e3354, 0x332d28, 0xc3c5bf);
		colors[(int)ImGuiCol.TitleBgCollapsed] = colors[(int)ImGuiCol.TitleBg];
		colors[(int)ImGuiCol.MenuBarBg] = colors[(int)ImGuiCol.TitleBgActive];
		Set(ImGuiCol.ScrollbarBg,       0x14152c, 0x1b1816, 0x93988f);
		Set(ImGuiCol.ScrollbarGrab,     0x7a7da3, 0x7c7060, 0x414640);
		Set(ImGuiCol.ScrollbarGrabHovered, 0xa4a7cf, 0x9b8765, 0x303b30);
		Set(ImGuiCol.ScrollbarGrabActive,  0xffdb74, 0xd3b781, 0x204e24);
		Set(ImGuiCol.CheckMark,         0xffdb74, 0xeac983, 0x18461d);
		// Slider values are drawn over both the track and the moving grab.
		Set(ImGuiCol.SliderGrab,        0x555e99, 0xd4b571, 0xedf4e7);
		Set(ImGuiCol.SliderGrabActive,  0x865a22, 0xf9dd98, 0x87d75d);
		Set(ImGuiCol.Button,            0x363d63, 0x3b352e, 0xa3aaa0);
		Set(ImGuiCol.ButtonHovered,     0x555b88, 0x564833, 0xb6ca9c);
		Set(ImGuiCol.ButtonActive,      0x4a3624, 0x715136, 0x89ad6e);
		Set(ImGuiCol.Header,            0x3d406b, 0x37312d, 0xa6aba3);
		Set(ImGuiCol.HeaderHovered,     0x735e38, 0x534233, 0xb6ca9c);
		Set(ImGuiCol.HeaderActive,      0x805c32, 0x704934, 0x89ad6e);
		Set(ImGuiCol.Separator,         0x777693, 0x756252, 0x777d74);
		Set(ImGuiCol.SeparatorHovered,  0xccc6de, 0xa99973, 0x414640);
		Set(ImGuiCol.SeparatorActive,   0xffdb74, 0xf3cf8b, 0x215425);
		Set(ImGuiCol.ResizeGrip,        0xaaa7c1, 0xc9ad79, 0x414640, .55f);
		colors[(int)ImGuiCol.ResizeGripHovered] = colors[(int)ImGuiCol.SeparatorHovered];
		colors[(int)ImGuiCol.ResizeGripActive] = colors[(int)ImGuiCol.SeparatorActive];
		colors[(int)ImGuiCol.Tab] = colors[(int)ImGuiCol.Button];
		colors[(int)ImGuiCol.TabHovered] = colors[(int)ImGuiCol.ButtonHovered];
		colors[(int)ImGuiCol.TabActive] = colors[(int)ImGuiCol.HeaderActive];
		colors[(int)ImGuiCol.TabUnfocused] = colors[(int)ImGuiCol.FrameBg];
		colors[(int)ImGuiCol.TabUnfocusedActive] = colors[(int)ImGuiCol.Header];
		Set(ImGuiCol.DockingPreview,    0xffdb74, 0x836a40, 0x215425, .5f);
		colors[(int)ImGuiCol.DockingEmptyBg] = colors[(int)ImGuiCol.WindowBg];
		colors[(int)ImGuiCol.PlotLines] = colors[(int)ImGuiCol.TextDisabled];
		colors[(int)ImGuiCol.PlotLinesHovered] = colors[(int)ImGuiCol.CheckMark];
		Set(ImGuiCol.PlotHistogram,     0x585889, 0xf5d886, 0x8fc274);
		colors[(int)ImGuiCol.PlotHistogramHovered] = colors[(int)ImGuiCol.HeaderHovered];
		colors[(int)ImGuiCol.TableHeaderBg] = colors[(int)ImGuiCol.Header];
		colors[(int)ImGuiCol.TableBorderStrong] = colors[(int)ImGuiCol.Border];
		colors[(int)ImGuiCol.TableBorderLight] = colors[(int)ImGuiCol.Separator];
		colors[(int)ImGuiCol.TableRowBg] = Vector4.Zero;
		Set(ImGuiCol.TableRowBgAlt,     0xffffff, 0x593813, 0x182419, .065f);
		Set(ImGuiCol.TextSelectedBg,    0x526292, 0x765332, 0x8bc37a);
		colors[(int)ImGuiCol.DragDropTarget] = colors[(int)ImGuiCol.SeparatorActive];
		colors[(int)ImGuiCol.NavHighlight] = colors[(int)ImGuiCol.SeparatorActive];
		colors[(int)ImGuiCol.NavWindowingHighlight] = colors[(int)ImGuiCol.Text];
		Set(ImGuiCol.NavWindowingDimBg, 0x0a0918, 0x271a0e, 0x111511, .35f);
		Set(ImGuiCol.ModalWindowDimBg,  0x0a0918, 0x271a0e, 0x111511, .55f);
		return colors;
	}

	public static int PushWindowColors()
	{
		var colors = Colors;
		for (int i = 0; i < colors.Length; i++)
			ImGui.PushStyleColor((ImGuiCol)i, colors[i]);
		return colors.Length;
	}

	// Enter before Begin so title buttons, tooltips and child windows share the same palette.
	public struct ColorScope : IDisposable
	{
		private int count;

		public ColorScope()
		{
			ImGui.PushStyleVar(ImGuiStyleVar.Alpha, 1f);
			ImGui.PushStyleVar(ImGuiStyleVar.DisabledAlpha, .82f);
			count = PushWindowColors();
		}

		public void Dispose()
		{
			if (count == 0) return;
			ImGui.PopStyleColor(count);
			ImGui.PopStyleVar(2);
			count = 0;
		}
	}

	internal static bool ThemePicker(FsdSettings settings)
	{
		Section(L10n.Text("界面主题", "Theme"));
		float space = ImGui.GetContentRegionAvail().X - Em;
		float gap = ImGui.GetStyle().ItemSpacing.X;
		bool stack = space < Em * (L10n.English ? 25f : 16f) + gap * (Themes.Length - 1);
		float width = Math.Max(1f, stack ? space : (space - gap * (Themes.Length - 1)) / Themes.Length);
		bool apply = false;
		string saved = L10n.Text(Themes[0].Label, Themes[0].English);
		for (int i = 0; i < Themes.Length; i++)
		{
			if (i > 0 && !stack) ImGui.SameLine();
			var (id, button, zh, en) = Themes[i];
			string label = L10n.Text(zh, en);
			if (settings.UiThemeId == id) saved = label;
			if (Bevel(button, label, width, CurrentId == id))
			{
				// The random theme may already be highlighted but not yet saved.
				if (settings.UiThemeId != id)
				{
					settings.UiThemeId = id;
					saved = label;
					settings.Save();
				}
				apply = true;
			}
		}
		bool useFixed = settings.UseFixedUiTheme;
		if (ImGui.Checkbox(L10n.Text("固定主题（关闭启动随机）##ddhFixedTheme", "Lock theme##ddhFixedTheme"), ref useFixed))
		{
			settings.UseFixedUiTheme = useFixed;
			settings.Save();
			apply = useFixed;
		}
		if (ImGui.GetItemRectSize().X+Em*9 < space) ImGui.SameLine();
		int language = (int)L10n.Current;
		ImGui.SetNextItemWidth(Em * 8f);
		if (ImGui.Combo("##ddhLanguage", ref language, LanguageNames, LanguageNames.Length))
		{
			L10n.Select(settings, (UiLanguage)language);
			settings.Save();
		}
		if (!useFixed)
		{
			ImGui.TextDisabled((L10n.English ? $"Random on startup. Lock to use {saved}." : L10n.Chinese($"每次启动随机选择主题。勾选后使用「{saved}」。")));
		}
		return apply;
	}

	internal readonly struct Scope : IDisposable
	{
		public Scope()
		{
			ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, Light ? 0f : .27f * Em);
			ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 1f);
			ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(.54f, .26f) * Em);
			ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(.55f, .4f) * Em);
			ImGui.PushStyleVar(ImGuiStyleVar.CellPadding, new Vector2(.42f, .24f) * Em);
		}

		public void Dispose()
		{
			ImGui.PopStyleVar(5);
		}
	}

	public static void DrawHeightBadge(Vector3 anchor, string value)
	{
		if (!Service.GameGui.WorldToScreen(anchor, out var screen)) return;
		var dl = ImGui.GetBackgroundDrawList();
		var viewport = ImGui.GetMainViewport();
		string label = L10n.Text("高度偏移", "Height offset");
		float em = Em;
		var caption = ImGui.CalcTextSize(label);
		var number = ImGui.CalcTextSize(value);
		var size = new Vector2(caption.X + number.X + 2.45f * em, Math.Max(caption.Y, number.Y) + .6f * em);
		// Leave room for the native nameplate and health bar below the badge.
		var p = screen - new Vector2(size.X / 2, size.Y + 3.25f * em);
		var min = viewport.Pos + new Vector2(4);
		var max = Vector2.Max(min, viewport.Pos + viewport.Size - size - new Vector2(4));
		p = Vector2.Clamp(p, min, max);
		p = new Vector2(MathF.Round(p.X), MathF.Round(p.Y));
		var end = p + size;
		float radius = Block ? 0 : .44f * em;
		dl.AddRectFilled(p - Vector2.One, end + new Vector2(1, 2), 0xb5150d0c, radius);
		dl.AddRectFilled(p, end, Block ? 0xffbfc5c3u : Wild ? 0xff211c19u : 0xed39201cu, radius);
		dl.AddRect(p, end, Block ? 0xff191713u : Wild ? 0xff8a8578u : 0xffc2bebcu, radius);
		dl.AddRect(p + new Vector2(2), end - new Vector2(2), Block ? 0xffe8f8f8u : Wild ? 0xff6395aeu : 0x805c4846u, radius * .8f);
		Diamond(dl, p + new Vector2(.72f * em, size.Y / 2), .38f * em);
		var text = p + new Vector2(1.34f, .3f) * em;
		dl.AddText(text, ImGui.ColorConvertFloat4ToU32(Ivory), label);
		dl.AddText(text + new Vector2(caption.X + .55f * em, 0), ImGui.ColorConvertFloat4ToU32(Gold), value);
	}

	internal static void Diamond(Vector2 p, float r) => Diamond(ImGui.GetWindowDrawList(), p, r);

	private static void Diamond(ImDrawListPtr dl, Vector2 p, float r)
	{
		if (Block) { GuideBlock.Gem(dl,p,r); return; }
        var x = new Vector2(r, 0);
		var y = new Vector2(0, r);
		if (Wild)
		{
			uint c = ImGui.GetColorU32(Gold);
			dl.AddQuadFilled(p-x, p-y*.32f, p+x, p+y*.32f, c);
			dl.AddQuadFilled(p-x*.33f, p-y, p+x*.33f, p+y, c);
			return;
		}
		dl.AddQuadFilled(p - x, p - y, p + x, p + y, 0xff331e29);
		dl.AddTriangleFilled(p - x * .82f, p - y * .82f, p + x * .82f, 0xffedb8cd);
		dl.AddTriangleFilled(p - x * .82f, p + y * .82f, p + x * .82f, 0xff9c5791);
		dl.AddTriangleFilled(p - x * .76f, p - y * .76f, p, 0xffffebff);
	}

	internal static string? ScrollToSection;
    private static string _found=string.Empty;
    private static double _foundUntil;
    internal static bool Highlight(string label)
    {
        if (ScrollToSection == label)
        {
            ImGui.SetScrollFromPosY(Math.Max(0,ImGui.GetCursorPosY()-Em*.55f),0);
            ScrollToSection = null;
            _found=label;
            _foundUntil=ImGui.GetTime()+2.6;
        }
        return label==_found && ImGui.GetTime()<_foundUntil;
    }

    public static void Section(string label)
    {
        bool found=Highlight(label);
        ImGui.Spacing();
		var p = ImGui.GetCursorScreenPos();
		var width = ImGui.GetContentRegionAvail().X;
        if (found)
        {
            var d=ImGui.GetWindowDrawList();
            var min=p-new Vector2(3,2);
            var max=p+new Vector2(width,Em+3);
            d.AddRectFilled(min,max,ImGui.GetColorU32(Gold with { W=.18f }));
            d.AddRectFilled(min,new Vector2(p.X-1,max.Y),ImGui.GetColorU32(Gold));
        }
        if (!GuideArt.Draw(GuideArt.Glyph.Section, p - new Vector2(.08f, .03f)*Em, 1.12f*Em))
            Diamond(p + new Vector2(.48f, .52f) * Em, .46f * Em);
		ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 1.34f * Em);
		ImGui.TextColored(Gold, label);
		var start = new Vector2(ImGui.GetItemRectMax().X + Em * .6f, p.Y + Em * .55f);
		var end = new Vector2(p.X + width, start.Y);
		if (end.X <= start.X) return;
		var dl = ImGui.GetWindowDrawList();
		dl.AddLine(start + Vector2.UnitY, end + Vector2.UnitY, Block ? 0xffe4eeebu : Wild ? 0xff0c1115u : 0xff1c1322u, 2);
		dl.AddLine(start, end, Block ? 0xff7e8885u : Wild ? 0xff4f5b66u : 0xffafaab8u);
	}

	// Preserve native slider input, keyboard focus and Ctrl-click editing.
	public static void DrawFill(float value, float min, float max, float trackWidth)
	{
		if (!float.IsFinite(value) || max <= min || !ImGui.IsItemVisible()) return;
		var a = ImGui.GetItemRectMin();
		float y = ImGui.GetItemRectMax().Y - 3;
		float width = trackWidth - 8;
		float x = a.X + 4;
		if (width <= 0) return;
		var dl = ImGui.GetWindowDrawList();
		float stop = x + width * Math.Clamp((value - min) / (max - min), 0, 1);
		if (Block)
        {
            float thickness = Math.Max(3f, Em*.2f);
            y -= thickness*.5f;
            dl.AddLine(new Vector2(x,y), new Vector2(x+width,y), 0xff424642u, thickness);
            if (stop>x) dl.AddLine(new Vector2(x,y), new Vector2(stop,y), 0xff4cc786u, thickness);
            return;
        }
        dl.AddLine(new Vector2(x, y), new Vector2(x + width, y), ImGui.GetColorU32(Wild ? Rgb(0x1b1611) : new Vector4(.06f, .05f, .12f, 1)), 2);
		if (stop > x) dl.AddLine(new Vector2(x, y), new Vector2(stop, y), ImGui.GetColorU32(Gold), 2);
	}

	internal static void Ornament(string text, bool header)
	{
		var p = ImGui.GetCursorScreenPos();
		var width = ImGui.GetContentRegionAvail().X;
		var size = ImGui.CalcTextSize(text);
		var center = p + new Vector2(width * .5f, Em * .56f);
		var dl = ImGui.GetWindowDrawList();
		var pos = center - size * .5f;
		if (!Light) dl.AddText(pos + new Vector2(1, 2), 0xff120c18, text);
		dl.AddText(pos, ImGui.GetColorU32(Ivory), text);
		for (int side = -1; side <= 1; side += 2)
		{
			var dx = Vector2.UnitX * side;
			var gem = center + dx * (size.X * .5f + .94f * Em);
			dl.AddLine(gem, gem + dx * Math.Min(5 * Em, (width - size.X) * .38f), Block ? 0xff7e8885u : Wild ? 0xff4f5b66u : 0xffb4adbcu, 1.5f);
			Diamond(gem, .36f * Em);
			if (header)
			{
				Diamond(gem + dx * .62f * Em - Vector2.UnitY * .19f * Em, .41f * Em);
				Diamond(gem + dx * 1.23f * Em, .32f * Em);
			}
		}
		ImGui.Dummy(new Vector2(width, Em * 1.14f));
	}

	public static bool Bevel(string id, string label, float width, bool gold = false, bool tab = false)
	{
		var p = ImGui.GetCursorScreenPos();
		var size = new Vector2(width, Em * (tab ? 1.85f : 2.08f));
		ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 0f);
		ImGui.PushStyleColor(ImGuiCol.Button, Vector4.Zero);
		bool pressed;
		try { pressed = ImGui.Button(id, size); }
		finally
		{
			ImGui.PopStyleColor();
			ImGui.PopStyleVar();
		}
		var dl = ImGui.GetWindowDrawList();
		var end = p + size;
		if (Block) { GuideBlock.Button(dl,p,size,label,gold); return pressed; }
        var top = gold ? Rgb(0x805a26) : Rgb(0x4d537d);
		var bottom = gold ? new Vector4(.28f, .16f, .09f, 1) : new Vector4(.09f, .10f, .21f, 1);
		if (Wild)
		{
			top = Rgb(gold ? 0xffdc94 : 0xd7ccba);
			bottom = Rgb(gold ? 0xe4b97d : 0xb9ad98);
		}
		if (ImGui.IsItemActive()) (bottom, top) = (top, bottom);
		else if (ImGui.IsItemHovered()) top = Vector4.Lerp(top, Wild ? Rgb(0xfff6cd) : Ivory, Wild ? .27f : .15f);
		float r = Wild ? 0 : Em * .31f;
		uint a = ImGui.GetColorU32(top), b = ImGui.GetColorU32(bottom);
		dl.AddRectFilled(p, end, b, r);
		dl.AddRectFilledMultiColor(p + new Vector2(2), end - new Vector2(2), a, a, b, b);
		dl.AddRect(p, end, ImGui.GetColorU32(Wild ? Rgb(0) : new Vector4(.05f, .04f, .09f, 1)), r, ImDrawFlags.RoundCornersAll, 2);
		dl.AddRect(p + Vector2.One, end - Vector2.One, ImGui.GetColorU32(Wild ? Rgb(0x000000) : gold ? Gold : new Vector4(.67f, .68f, .8f, 1)), r);
		if (Wild)
		{
			for (int x = 4; x < width - 4; x += 12)
			{
				float drift = MathF.Sin(x * .76f)*3f;
				dl.AddLine(p + new Vector2(x, 2), p + new Vector2(x + drift, size.Y-2),
					x % 12 == 0 ? 0x10f4ffffu : 0x11103965u, 1.4f);
			}
			for (int x = 2; x < width - 2; x += 9)
			{
				float next = Math.Min(width - 2, x + 9);
				dl.AddLine(p + new Vector2(x, 1.6f + MathF.Sin(x)), p + new Vector2(next, 1.6f + MathF.Sin(next)), 0xff000000u, 1.6f);
				dl.AddLine(p + new Vector2(x, size.Y - 1.7f + MathF.Cos(x)), p + new Vector2(next, size.Y - 1.7f + MathF.Cos(next)), 0xff000000u, 1.6f);
			}
		}
		if (gold && tab && Wild)
		{
			// A bookmark between the hand-drawn edge and the caption.
			float x=p.X+size.X*.5f;
			dl.AddTriangleFilled(new(x-Em*.29f,p.Y+2),new(x+Em*.29f,p.Y+2),new(x,p.Y+Em*.37f),ImGui.GetColorU32(Rgb(0x863818)));
		}
		if (gold && tab && !Wild) dl.AddLine(new(p.X + 2, end.Y - 2), end - new Vector2(2), ImGui.GetColorU32(Gold), 2.5f);
		var t = p + (size - ImGui.CalcTextSize(label)) * .5f;
		if (!Wild) dl.AddText(t + Vector2.One, ImGui.GetColorU32(new Vector4(0, 0, 0, 1)), label);
		dl.AddText(t, ImGui.GetColorU32(Wild ? Rgb(0x171209) : gold ? Gold : Ivory), label);
		return pressed;
	}
}
