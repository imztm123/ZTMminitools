// Theme preview modification, 2026-12-26. Original license applies.
// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-23.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using DeepDungeon.Fsd.Dalamud;

namespace NewFolder3;

internal sealed class FsdWindow : Window
{
#if DDH_GLOBAL || DDH_TW
	internal const string SupportUrl = "https://www.patreon.com/17395251/join";
	internal static string SupportTooltip => L10n.Text("在 Patreon 支持 LeftEarbud", "Support LeftEarbud on Patreon");
#else
	internal const string SupportUrl = "https://ifdian.net/a/LeftEarbud";
	internal static string SupportTooltip => L10n.Text("在爱发电支持 LeftEarbud", "Support LeftEarbud on Afdian");
#endif
	private readonly FsdApplication _application;
	private readonly Action<Action<uint>> _drawHeight;
	private readonly Action _drawPrivacy;

	public FsdWindow(FsdApplication application, YAxisAdjustController yAxis, GuideShortcuts shortcuts, ScreenshotControls screenshots, Action toggleMini = null)
		: base(ProductIdentity.DisplayName + "###" + ProductIdentity.InternalName, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse)
	{
		_application = application ?? throw new ArgumentNullException(nameof(application));
		ArgumentNullException.ThrowIfNull(yAxis);
		_drawPrivacy = screenshots.DrawSettings;
		_drawHeight = icon => yAxis.DrawSettings(icon, shortcuts);
		Size = new Vector2(720, 650);
		SizeCondition = ImGuiCond.FirstUseEver;
		TitleBarButtons.Add(new TitleBarButton
		{
			Icon = Dalamud.Interface.FontAwesomeIcon.Heart,
			ShowTooltip = () => ImGui.SetTooltip(SupportTooltip),
			Click = button =>
			{
				if (button == ImGuiMouseButton.Left)
					Dalamud.Utility.Util.OpenLink(SupportUrl);
			}
		});
		TitleBarButtons.Add(new TitleBarButton
		{
			Icon = Dalamud.Interface.FontAwesomeIcon.Compress,
			ShowTooltip = () => ImGui.SetTooltip(L10n.Text("切换为迷你状态条", "Switch to mini bar")),
			Click = button =>
			{
				if (button == ImGuiMouseButton.Left)
					toggleMini?.Invoke();
			}
		});
		SizeConstraints = new WindowSizeConstraints
		{
			MinimumSize = new Vector2(600, 425), MaximumSize = new Vector2(float.MaxValue)
		};
	}

	private GuideTheme.ColorScope _windowColors;

	public override void PreDraw()
	{
		WindowName = L10n.Text(ProductIdentity.DisplayName + "###" + ProductIdentity.InternalName, "Deep Dungeon Helper###" + ProductIdentity.InternalName);
		_windowColors = new GuideTheme.ColorScope();
		ImGui.SetNextWindowBgAlpha(1f);
		ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 2f);
		ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, GuideTheme.Light ? 0f : 10f);
		ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(14,9));
	}

	public override void PostDraw()
	{
		ImGui.PopStyleVar(3);
		_windowColors.Dispose();
	}

	public override void Draw() => _application.DrawGuide(_drawHeight, _drawPrivacy);
}
