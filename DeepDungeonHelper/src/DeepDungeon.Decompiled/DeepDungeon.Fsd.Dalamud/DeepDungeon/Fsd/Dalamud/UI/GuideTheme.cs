using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;

namespace DeepDungeon.Fsd.Dalamud;

public static class GuideTheme
{
	internal static float Em => ImGui.GetFontSize();
	internal static readonly Vector4 Gold = new(1f, .85f, .44f, 1f);
	internal static readonly Vector4 Ivory = new(.99f, .975f, .92f, 1f);
	private static readonly (ImGuiCol Slot, Vector4 Color)[] Palette =
	{
		(ImGuiCol.Text, Ivory), (ImGuiCol.TextDisabled, new(.75f,.76f,.86f,1)),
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
		(ImGuiCol.CheckMark, Gold), (ImGuiCol.SliderGrab, new(.88f,.86f,.91f,1)),
		(ImGuiCol.SliderGrabActive, Gold), (ImGuiCol.ScrollbarBg,new(.05f,.05f,.14f,.5f)),
		(ImGuiCol.ScrollbarGrab,new(.48f,.49f,.64f,1))
	};

	internal readonly struct Scope : IDisposable
	{
		public Scope()
		{
			foreach (var entry in Palette) ImGui.PushStyleColor(entry.Slot, entry.Color);
			ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, .27f * Em);
			ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 1f);
			ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(.54f, .26f) * Em);
			ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(.55f, .4f) * Em);
			ImGui.PushStyleVar(ImGuiStyleVar.CellPadding, new Vector2(.42f, .24f) * Em);
		}

		public void Dispose()
		{
			ImGui.PopStyleVar(5);
			ImGui.PopStyleColor(Palette.Length);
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
		float radius = .44f * em;
		dl.AddRectFilled(p - Vector2.One, end + new Vector2(1, 2), 0xb5150d0c, radius);
		dl.AddRectFilled(p, end, 0xed39201c, radius);
		dl.AddRect(p, end, 0xffc2bebc, radius);
		dl.AddRect(p + new Vector2(2), end - new Vector2(2), 0x805c4846, radius * .8f);
		Diamond(dl, p + new Vector2(.72f * em, size.Y / 2), .38f * em);
		var text = p + new Vector2(1.34f, .3f) * em;
		dl.AddText(text, 0xfff4f2fa, label);
		dl.AddText(text + new Vector2(caption.X + .55f * em, 0), 0xff70daff, value);
	}

	internal static void Diamond(Vector2 p, float r) => Diamond(ImGui.GetWindowDrawList(), p, r);

	private static void Diamond(ImDrawListPtr dl, Vector2 p, float r)
	{
		var x = new Vector2(r, 0);
		var y = new Vector2(0, r);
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
		dl.AddLine(start + Vector2.UnitY, end + Vector2.UnitY, 0xff1c1322, 2);
		dl.AddLine(start, end, 0xffafaab8);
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
		dl.AddLine(new Vector2(x, y), new Vector2(x + width, y), ImGui.GetColorU32(new Vector4(.06f, .05f, .12f, 1)), 2);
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
		dl.AddText(pos + new Vector2(1, 2), 0xff120c18, text);
		dl.AddText(pos, ImGui.GetColorU32(Ivory), text);
		for (int side = -1; side <= 1; side += 2)
		{
			var dx = Vector2.UnitX * side;
			var gem = center + dx * (size.X * .5f + .94f * Em);
			dl.AddLine(gem, gem + dx * Math.Min(5 * Em, (width - size.X) * .38f), 0xffb4adbc, 1.5f);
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
		var top = gold ? new Vector4(.64f, .46f, .21f, 1) : new Vector4(.33f, .36f, .53f, 1);
		var bottom = gold ? new Vector4(.28f, .16f, .09f, 1) : new Vector4(.09f, .10f, .21f, 1);
		if (ImGui.IsItemActive()) (bottom, top) = (top, bottom);
		else if (ImGui.IsItemHovered()) top = Vector4.Lerp(top, Ivory, .27f);
		float r = Em * .31f;
		uint a = ImGui.GetColorU32(top), b = ImGui.GetColorU32(bottom);
		dl.AddRectFilled(p, end, b, r);
		dl.AddRectFilledMultiColor(p + new Vector2(2), end - new Vector2(2), a, a, b, b);
		dl.AddRect(p, end, ImGui.GetColorU32(new Vector4(.05f, .04f, .09f, 1)), r, ImDrawFlags.RoundCornersAll, 2);
		dl.AddRect(p + Vector2.One, end - Vector2.One, ImGui.GetColorU32(gold ? Gold : new Vector4(.67f, .68f, .8f, 1)), r);
		if (gold && tab) dl.AddLine(new(p.X + 2, end.Y - 2), end - new Vector2(2), ImGui.GetColorU32(Gold), 2.5f);
		var t = p + (size - ImGui.CalcTextSize(label)) * .5f;
		dl.AddText(t + Vector2.One, ImGui.GetColorU32(new Vector4(0, 0, 0, 1)), label);
		dl.AddText(t, ImGui.GetColorU32(gold ? Gold : Ivory), label);
		return pressed;
	}
}
