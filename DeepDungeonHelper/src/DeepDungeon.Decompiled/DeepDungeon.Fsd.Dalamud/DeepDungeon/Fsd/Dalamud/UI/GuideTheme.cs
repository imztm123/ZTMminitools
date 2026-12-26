// Theme preview modification, 2026-12-26. Original license applies.
using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using DeepDungeon.Fsd.Runtime;

namespace DeepDungeon.Fsd.Dalamud;

public static class GuideTheme
{
	internal static float Em => ImGui.GetFontSize();
	public const string DefaultId = "starlight-gold", PaperId = "wildfire", BlockId = "block-ruins";
	public static string CurrentId { get; private set; } = DefaultId;
	public static bool Wild => CurrentId == PaperId;
	public static bool Block => CurrentId == BlockId;
	public static bool Light => Wild || Block;
	public static void SelectTheme(string? id) => CurrentId = id is PaperId or BlockId ? id : DefaultId;
	private static readonly (string Id, string Button, string Label)[] Themes =
	{
		(DefaultId, "##ddhStar", "落星矿井"),
		(PaperId, "##ddhWild", "荒野烛火"),
		(BlockId, "##ddhBlock", "方块遗迹")
	};

	// Only manual choices belong in UiThemeId. A random pick lives for one plugin session.
	internal static void StartSession(FsdSettings settings, Random random)
	{
		SelectTheme(settings.UseFixedUiTheme ? settings.UiThemeId : Themes[random.Next(Themes.Length)].Id);
	}

	private static readonly Vector4 DefaultGold = new(1f, .85f, .44f, 1f);
	private static readonly Vector4 DefaultIvory = new(.99f, .975f, .92f, 1f);
	public static Vector4 Rgb(int c) => new((c >> 16 & 255)/255f, (c >> 8 & 255)/255f, (c & 255)/255f, 1);
	public static Vector4 Gold => Block ? Rgb(0x215425) : Wild ? Rgb(0x674019) : DefaultGold;
	internal static Vector4 Ivory => Block ? Rgb(0x252922) : Wild ? Rgb(0x221b12) : DefaultIvory;
	private static readonly (ImGuiCol Slot, Vector4 Color)[] Palette =
	{
		(ImGuiCol.Text, DefaultIvory), (ImGuiCol.TextDisabled, new(.75f,.76f,.86f,1)),
		(ImGuiCol.FrameBg, new(.055f,.063f,.15f,.95f)),
		(ImGuiCol.FrameBgHovered, new(.18f,.21f,.39f,1)),
		(ImGuiCol.FrameBgActive, new(.24f,.26f,.45f,1)),
		(ImGuiCol.Border, new(.67f,.65f,.73f,.88f)),
		(ImGuiCol.Separator, new(.72f,.7f,.8f,.55f)),
		(ImGuiCol.PopupBg, new(.105f,.11f,.22f,.99f)),
		(ImGuiCol.Button, new(.21f,.24f,.39f,1)),
		(ImGuiCol.ButtonHovered, new(.36f,.39f,.57f,1)),
		(ImGuiCol.ButtonActive, new(.29f,.21f,.14f,1)),
		(ImGuiCol.Header, new(.24f,.25f,.42f,.86f)),
		(ImGuiCol.HeaderHovered, new(.45f,.37f,.22f,1)),
		(ImGuiCol.HeaderActive, new(.57f,.42f,.23f,1)),
		(ImGuiCol.CheckMark, DefaultGold), (ImGuiCol.SliderGrab, new(.88f,.86f,.91f,1)),
		(ImGuiCol.SliderGrabActive, DefaultGold), (ImGuiCol.ScrollbarBg,new(.05f,.05f,.14f,.5f)),
		(ImGuiCol.ScrollbarGrab,new(.48f,.49f,.64f,1))
	};

	private static readonly (ImGuiCol Slot, Vector4 Color)[] Camp =
	{
		(ImGuiCol.Text, Rgb(0x221b12)),
		(ImGuiCol.TextDisabled, Rgb(0x665638)),
		(ImGuiCol.FrameBg, Rgb(0xcbb482)),
		(ImGuiCol.FrameBgHovered, Rgb(0xefdbab)),
		(ImGuiCol.FrameBgActive, Rgb(0xf7e7a8)),
		(ImGuiCol.Border, Rgb(0x000000)),
		(ImGuiCol.Separator, Rgb(0xae9563)),
		(ImGuiCol.PopupBg, Rgb(0xe9dfc6)),
		(ImGuiCol.Button, Rgb(0xe6ce97)),
		(ImGuiCol.ButtonHovered, Rgb(0xf4e3b0)),
		(ImGuiCol.ButtonActive, Rgb(0xceb574)),
		(ImGuiCol.Header, Rgb(0xdfc998)),
		(ImGuiCol.HeaderHovered, Rgb(0xecd8a9)),
		(ImGuiCol.HeaderActive, Rgb(0xf6e3a4)),
		(ImGuiCol.CheckMark, Rgb(0x20180f)),
		(ImGuiCol.SliderGrab, Rgb(0x392b1a)),
		(ImGuiCol.SliderGrabActive, Rgb(0x674019)),
		(ImGuiCol.ScrollbarBg, Rgb(0xcbb482)),
		(ImGuiCol.ScrollbarGrab, Rgb(0x836a40))
	};

	private static readonly (ImGuiCol Slot, Vector4 Color)[] Stone =
    {
        (ImGuiCol.Text, Rgb(0x252922)),
        (ImGuiCol.TextDisabled, Rgb(0x414640)),
        (ImGuiCol.FrameBg, Rgb(0xa6aba3)),
        (ImGuiCol.FrameBgHovered, Rgb(0xbcc7b4)),
        (ImGuiCol.FrameBgActive, Rgb(0x9abc83)),
        (ImGuiCol.Border, Rgb(0x202323)),
        (ImGuiCol.Separator, Rgb(0x83877f)),
        (ImGuiCol.PopupBg, Rgb(0xc3c5bf)),
        (ImGuiCol.Button, Rgb(0xa3aaa0)),
        (ImGuiCol.ButtonHovered, Rgb(0xb6ca9c)),
        (ImGuiCol.ButtonActive, Rgb(0x89ad6e)),
        (ImGuiCol.Header, Rgb(0xa6aba3)),
        (ImGuiCol.HeaderHovered, Rgb(0xb6ca9c)),
        (ImGuiCol.HeaderActive, Rgb(0x89ad6e)),
        (ImGuiCol.CheckMark, Rgb(0x215425)),
        (ImGuiCol.SliderGrab, Rgb(0x394737)),
        (ImGuiCol.SliderGrabActive, Rgb(0x215425)),
        (ImGuiCol.ScrollbarBg, Rgb(0x8e928e)),
        (ImGuiCol.ScrollbarGrab, Rgb(0x414640))
    };
	// The title bar is drawn outside Scope. Pair its foreground and popup background
	// so that both Dalamud and custom title-bar tooltips inherit readable colors.
	internal static Vector4 LightPopupBackground => Rgb(Block ? 0xc3c5bf : 0xe9dfc6);

	public static int PushWindowColors()
	{
		ImGui.PushStyleColor(ImGuiCol.TitleBg, Block ? Rgb(0xa2a49e) : Wild ? Rgb(0xe9dfc6) : new Vector4(.12f,.13f,.23f,1));
		ImGui.PushStyleColor(ImGuiCol.TitleBgActive, Block ? Rgb(0xc3c5bf) : Wild ? Rgb(0xd4bf92) : new Vector4(.18f,.2f,.33f,1));
		ImGui.PushStyleColor(ImGuiCol.WindowBg, Light ? LightPopupBackground : new Vector4(.095f,.1f,.2f,.95f));
		ImGui.PushStyleColor(ImGuiCol.Border, Block ? Rgb(0x131719) : Wild ? Rgb(0x000000) : new Vector4(.85f,.83f,.78f,1));
		if (!Light) return 4;
		ImGui.PushStyleColor(ImGuiCol.Text, Ivory);
		ImGui.PushStyleColor(ImGuiCol.PopupBg, LightPopupBackground);
		return 6;
	}

	internal static bool ThemePicker(FsdSettings settings)
	{
		Section("界面主题");
		float space = ImGui.GetContentRegionAvail().X - Em;
		float gap = ImGui.GetStyle().ItemSpacing.X;
		bool stack = space < Em * 16 + gap * (Themes.Length - 1);
		float width = Math.Max(1f, stack ? space : (space - gap * (Themes.Length - 1)) / Themes.Length);
		bool apply = false;
		string saved = Themes[0].Label;
		for (int i = 0; i < Themes.Length; i++)
		{
			if (i > 0 && !stack) ImGui.SameLine();
			var (id, button, label) = Themes[i];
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
		if (ImGui.Checkbox("固定主题（关闭启动随机）##ddhFixedTheme", ref useFixed))
		{
			settings.UseFixedUiTheme = useFixed;
			settings.Save();
			apply = useFixed;
		}
		if (!useFixed)
		{
			ImGui.TextDisabled($"每次启动随机选择主题。勾选后使用「{saved}」。");
		}
		return apply;
	}

    internal readonly struct Scope : IDisposable
	{
		private readonly int count;
        public Scope()
		{
			var palette = Block ? Stone : Wild ? Camp : Palette;
            count = palette.Length;
            foreach (var entry in palette) ImGui.PushStyleColor(entry.Slot, entry.Color);
			ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, Light ? 0f : .27f * Em);
			ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 1f);
			ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(.54f, .26f) * Em);
			ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(.55f, .4f) * Em);
			ImGui.PushStyleVar(ImGuiStyleVar.CellPadding, new Vector2(.42f, .24f) * Em);
		}

		public void Dispose()
		{
			ImGui.PopStyleVar(5);
			ImGui.PopStyleColor(count);
		}
	}

	public static void DrawHeightBadge(Vector3 anchor, string value)
	{
		if (!Service.GameGui.WorldToScreen(anchor, out var screen)) return;
		var dl = ImGui.GetBackgroundDrawList();
		var viewport = ImGui.GetMainViewport();
		const string label = "高度偏移";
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
		dl.AddRectFilled(p, end, Block ? 0xffbfc5c3u : Wild ? 0xffc6dfe9u : 0xed39201cu, radius);
		dl.AddRect(p, end, Block ? 0xff191713u : Wild ? 0xff000000u : 0xffc2bebcu, radius);
		dl.AddRect(p + new Vector2(2), end - new Vector2(2), Block ? 0xffe8f8f8u : Wild ? 0xff6395aeu : 0x805c4846u, radius * .8f);
		Diamond(dl, p + new Vector2(.72f * em, size.Y / 2), .38f * em);
		var text = p + new Vector2(1.34f, .3f) * em;
		dl.AddText(text, Block ? 0xff222925u : Wild ? 0xff121b22u : 0xfff4f2fau, label);
		dl.AddText(text + new Vector2(caption.X + .55f * em, 0), Block ? 0xff255421u : Wild ? 0xff194067u : 0xff70daffu, value);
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

	public static void Section(string label)
	{
		ImGui.Spacing();
		var p = ImGui.GetCursorScreenPos();
		var width = ImGui.GetContentRegionAvail().X;
		Diamond(p + new Vector2(.48f, .52f) * Em, .46f * Em);
		ImGui.SetCursorPosX(ImGui.GetCursorPosX() + 1.34f * Em);
		ImGui.TextColored(Gold, label);
		var start = new Vector2(ImGui.GetItemRectMax().X + Em * .6f, p.Y + Em * .55f);
		var end = new Vector2(p.X + width, start.Y);
		if (end.X <= start.X) return;
		var dl = ImGui.GetWindowDrawList();
		dl.AddLine(start + Vector2.UnitY, end + Vector2.UnitY, Block ? 0xffe4eeebu : Wild ? 0xff0c1115u : 0xff1c1322u, 2);
		dl.AddLine(start, end, Block ? 0xff7e8885u : Wild ? 0xff406a83u : 0xffafaab8u);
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
        dl.AddLine(new Vector2(x, y), new Vector2(x + width, y), ImGui.GetColorU32(Wild ? Rgb(0xcbb482) : new Vector4(.06f, .05f, .12f, 1)), 2);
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
			dl.AddLine(gem, gem + dx * Math.Min(5 * Em, (width - size.X) * .38f), Block ? 0xff7e8885u : Wild ? 0xff406a83u : 0xffb4adbcu, 1.5f);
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
		bool pressed = ImGui.Button(id, size);
		ImGui.PopStyleColor();
		ImGui.PopStyleVar();
		var dl = ImGui.GetWindowDrawList();
		var end = p + size;
		if (Block) { GuideBlock.Button(dl,p,size,label,gold); return pressed; }
        var top = gold ? new Vector4(.64f, .46f, .21f, 1) : new Vector4(.33f, .36f, .53f, 1);
		var bottom = gold ? new Vector4(.28f, .16f, .09f, 1) : new Vector4(.09f, .10f, .21f, 1);
		if (Wild)
		{
			top = Rgb(gold ? 0xfff5b0 : 0xe6ce97);
			bottom = Rgb(gold ? 0xedd184 : 0xcbb482);
		}
		if (ImGui.IsItemActive()) (bottom, top) = (top, bottom);
		else if (ImGui.IsItemHovered()) top = Vector4.Lerp(top, Wild ? Rgb(0xfff6cd) : Ivory, .27f);
		float r = Wild ? 0 : Em * .31f;
		uint a = ImGui.GetColorU32(top), b = ImGui.GetColorU32(bottom);
		dl.AddRectFilled(p, end, b, r);
		dl.AddRectFilledMultiColor(p + new Vector2(2), end - new Vector2(2), a, a, b, b);
		dl.AddRect(p, end, ImGui.GetColorU32(Wild ? Rgb(0) : new Vector4(.05f, .04f, .09f, 1)), r, ImDrawFlags.RoundCornersAll, 2);
		dl.AddRect(p + Vector2.One, end - Vector2.One, ImGui.GetColorU32(Wild ? Rgb(0x000000) : gold ? Gold : new Vector4(.67f, .68f, .8f, 1)), r);
		if (Wild)
		{
			for (int x = 4; x < width - 4; x += 4)
			{
				float drift = MathF.Sin(x * .76f);
				dl.AddLine(p + new Vector2(x, 2), p + new Vector2(x + drift, size.Y-2),
					x % 12 == 0 ? 0x34f4ffffu : 0x16103965u, 1.4f);
			}
			for (int x = 2; x < width - 2; x += 9)
			{
				float next = Math.Min(width - 2, x + 9);
				dl.AddLine(p + new Vector2(x, 1.6f + MathF.Sin(x)), p + new Vector2(next, 1.6f + MathF.Sin(next)), 0xff000000u, 1.6f);
				dl.AddLine(p + new Vector2(x, size.Y - 1.7f + MathF.Cos(x)), p + new Vector2(next, size.Y - 1.7f + MathF.Cos(next)), 0xff000000u, 1.6f);
			}
		}
		if (gold && tab && !Wild) dl.AddLine(new(p.X + 2, end.Y - 2), end - new Vector2(2), ImGui.GetColorU32(Gold), 2.5f);
		var t = p + (size - ImGui.CalcTextSize(label)) * .5f;
		if (!Wild) dl.AddText(t + Vector2.One, ImGui.GetColorU32(new Vector4(0, 0, 0, 1)), label);
		dl.AddText(t, ImGui.GetColorU32(Wild ? Rgb(0x171209) : gold ? Gold : Ivory), label);
		return pressed;
	}
}
