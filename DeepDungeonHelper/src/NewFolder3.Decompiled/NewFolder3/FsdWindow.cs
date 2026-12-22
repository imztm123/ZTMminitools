using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using Dalamud.Interface.Windowing;
using DeepDungeon.Fsd.Dalamud;

namespace NewFolder3;

internal sealed class FsdWindow : Window
{
	private readonly FsdApplication _application;
	private readonly Action<Action<uint>> _drawHeight;

	public FsdWindow(FsdApplication application, YAxisAdjustController yAxis)
		: base(ProductIdentity.DisplayName + "###" + ProductIdentity.InternalName, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse)
	{
		_application = application ?? throw new ArgumentNullException(nameof(application));
		_drawHeight = (yAxis ?? throw new ArgumentNullException(nameof(yAxis))).DrawSettings;
		Size = new Vector2(720, 650);
		SizeCondition = ImGuiCond.FirstUseEver;
		TitleBarButtons.Add(new TitleBarButton
		{
			Icon = Dalamud.Interface.FontAwesomeIcon.Heart,
			ShowTooltip = () => ImGui.SetTooltip("在爱发电支持 LeftEarbud"),
			Click = button =>
			{
				if (button == ImGuiMouseButton.Left)
					Dalamud.Utility.Util.OpenLink("https://ifdian.net/a/LeftEarbud");
			}
		});
		SizeConstraints = new WindowSizeConstraints
		{
			MinimumSize = new Vector2(600, 425), MaximumSize = new Vector2(float.MaxValue)
		};
	}

	public override void PreDraw()
	{
		ImGui.PushStyleColor(ImGuiCol.TitleBg, new Vector4(.12f,.13f,.23f,1));
		ImGui.PushStyleColor(ImGuiCol.TitleBgActive, new Vector4(.18f,.2f,.33f,1));
		ImGui.PushStyleColor(ImGuiCol.WindowBg, new Vector4(.095f,.1f,.2f,.95f));
		ImGui.PushStyleColor(ImGuiCol.Border, new Vector4(.85f,.83f,.78f,1));
		ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 2f);
		ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 10f);
		ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(14,9));
	}

	public override void PostDraw()
	{
		ImGui.PopStyleVar(3);
		ImGui.PopStyleColor(4);
	}

	public override void Draw() => _application.DrawGuide(_drawHeight);
}
