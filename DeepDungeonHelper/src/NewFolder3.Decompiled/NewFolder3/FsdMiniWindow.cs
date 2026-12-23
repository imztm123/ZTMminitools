// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-23.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
#nullable enable
using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using DeepDungeon.Fsd.Dalamud;

namespace NewFolder3;

internal sealed class FsdMiniWindow : Window
{
	private readonly FsdApplication _application;
	private readonly Action _expandToMain;

	public FsdMiniWindow(FsdApplication application, Action expandToMain)
		: base(ProductIdentity.DisplayName + " 迷你状态条###" + ProductIdentity.InternalName + ".Mini",
			ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoCollapse)
	{
		_application = application ?? throw new ArgumentNullException(nameof(application));
		_expandToMain = expandToMain ?? throw new ArgumentNullException(nameof(expandToMain));
		Size = new Vector2(480, 80);
		SizeCondition = ImGuiCond.FirstUseEver;
	}

	public override void PreDraw()
	{
		ImGui.PushStyleColor(ImGuiCol.TitleBg, new Vector4(.12f, .13f, .23f, 1));
		ImGui.PushStyleColor(ImGuiCol.TitleBgActive, new Vector4(.18f, .2f, .33f, 1));
		ImGui.PushStyleColor(ImGuiCol.WindowBg, new Vector4(.095f, .1f, .2f, .95f));
		ImGui.PushStyleColor(ImGuiCol.Border, new Vector4(.85f, .83f, .78f, 1));
		ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 2f);
		ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 10f);
		ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(10, 7));
	}

	public override void PostDraw()
	{
		ImGui.PopStyleVar(3);
		ImGui.PopStyleColor(4);
	}

	public override void Draw()
	{
		ClampToViewport();
		_application.DrawMiniStatus(_expandToMain);
	}

	private static void ClampToViewport()
	{
		Vector2 position = ImGui.GetWindowPos();
		Vector2 size = ImGui.GetWindowSize();
		var viewport = ImGui.GetMainViewport();
		Vector2 min = viewport.Pos + new Vector2(4);
		Vector2 max = Vector2.Max(min, viewport.Pos + viewport.Size - size - new Vector2(4));
		Vector2 clamped = Vector2.Clamp(position, min, max);
		if (clamped != position)
		{
			ImGui.SetWindowPos(clamped);
		}
	}
}
