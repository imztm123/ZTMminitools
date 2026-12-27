// Theme preview modification, 2026-12-26. Original license applies.
// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-23.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
#nullable enable
using System;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using DeepDungeon.Fsd.Dalamud.Runtime;
using static DeepDungeon.Fsd.Dalamud.GuideTheme;

namespace DeepDungeon.Fsd.Dalamud;

internal partial class FsdEngine
{
	internal void DrawMiniStatus(Action expandToMain, Action stop)
	{
		using var theme = new GuideTheme.Scope();
		FsdActivitySnapshot snapshot = CurrentActivitySnapshot;
		SessionStatsTracker? stats = _ddHost?.FloorController.SessionStats;
		int? acquired = stats?.HoardsAcquired;
		int? skipped = stats?.HoardsSkipped;
		string floorText = FsdMiniPresenter.FormatFloor(in snapshot);
		string actionText = FsdActivityPresenter.Label(in snapshot);
		string statsText = FsdMiniPresenter.FormatStats(acquired, skipped);

		ImGui.BeginGroup();
		DrawMiniIcon(25997u);
		ImGui.AlignTextToFramePadding();
		ImGui.TextColored(Gold, floorText);
		ImGui.SameLine();
		ImGui.TextColored(ActivityToneColor(FsdActivityPresenter.Tone(in snapshot)), " · " + actionText);
		ImGui.SameLine();
		ImGui.TextDisabled(" │ " + statsText);
		ImGui.EndGroup();
		if (ImGui.IsItemHovered())
		{
			ImGui.SetTooltip(FsdActivityPresenter.Tooltip(in snapshot));
		}

		ImGui.SameLine();
		ImGui.BeginDisabled(!snapshot.CanStop);
		if (ImGui.SmallButton(L10n.Text("停止##fsdMiniStop", "Stop##fsdMiniStop")))
		{
			FsdMiniPresenter.TryStop(snapshot.CanStop, () =>
			{
				stop();
				PublishActivitySnapshot();
			});
		}
		ImGui.EndDisabled();
		if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
		{
			ImGui.SetTooltip(L10n.Text("停止当前探索", "Stop this run"));
		}
		ImGui.SameLine();
		if (ImGui.SmallButton(L10n.Text("展开##fsdMiniExpand", "Expand##fsdMiniExpand")))
		{
			expandToMain();
		}
		if (ImGui.IsItemHovered())
		{
			ImGui.SetTooltip(L10n.Text("展开主窗口", "Show main window"));
		}
	}

	private void DrawMiniIcon(uint icon)
	{
		Vector2 size = new Vector2(ImGui.GetFrameHeight());
		var image = GetIconTexture(icon);
		if (image != null && image.TryGetWrap(out var texture, out _) && texture != null)
		{
			Vector2 position = ImGui.GetCursorScreenPos();
			ImGui.GetWindowDrawList().AddImage(texture.Handle, position, position + size, Vector2.Zero, Vector2.One, ImGui.GetColorU32(Vector4.One));
			ImGui.Dummy(size);
		}
		else
		{
			ImGui.AlignTextToFramePadding();
			ImGui.TextColored(Gold, "◆");
		}
		ImGui.SameLine();
	}
}
