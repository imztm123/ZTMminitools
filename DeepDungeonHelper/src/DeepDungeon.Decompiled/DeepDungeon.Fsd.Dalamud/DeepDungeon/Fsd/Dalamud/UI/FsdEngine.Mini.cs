// Theme preview modification, 2026-12-26. Original license applies.
// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-23.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
#nullable enable
using System;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;
using FFXIVClientStructs.FFXIV.Client.Game.Event;
using System.Numerics;
using Dalamud.Bindings.ImGui;
using DeepDungeon.Fsd.Dalamud.Runtime;
using static DeepDungeon.Fsd.Dalamud.GuideTheme;

namespace DeepDungeon.Fsd.Dalamud;

internal partial class FsdEngine
{
	private readonly FloorPanelTracker _floorTimes = new();
    private FloorPanel? _floorPanel;
    private long _nextFloorSample;
    private bool DetailedMini => (_ddHost?.ActiveFarming?.Session.Plan.Mode ?? _configuration.Farming.Mode)
        is not (FarmingMode.Hoard or FarmingMode.HoardDiscovery);

    private long _panelRetry;
    private void SampleFloorPanel()
    {
        if (!DetailedMini)
        {
            if (_floorPanel != null) _floorTimes.Reset();
            _floorPanel = null;
            return;
        }
        if (Environment.TickCount64 < _panelRetry) return;
        try { ReadFloorPanel(); }
        catch (Exception ex)
        {
            _floorTimes.Pause();
            _floorPanel = null;
            _panelRetry = Environment.TickCount64 + 10000;
            Service.Log.Warning(ex, "[DDH] Floor status unavailable");
        }
    }

    private unsafe void ReadFloorPanel()
    {
        var state = _currentDeepDungeonState;
        if (!state.IsValid || !state.IsInDuty || state.IsTransitioning || state.Floor == 0)
        {
            _floorTimes.Pause();
            if (!state.IsTransitioning && !state.IsInDuty && !state.IsInDeepDungeonTerritory)
            {
                _floorPanel = null;
                _floorTimes.Reset();
            }
            return;
        }
        long now = Environment.TickCount64;
        if (now < _nextFloorSample && _floorPanel?.Floor == state.Floor) return;
        _nextFloorSample = now+500;
        var framework = EventFramework.Instance();
        if (framework == null) return;
        var dd = framework->GetInstanceContentDeepDungeon();
        if (dd == null || dd->Floor != state.Floor || dd->DeepDungeonId != state.DungeonId || dd->Items.Length < 9) return;
        ReadOnlySpan<int> slots = [4,5,6,0,1,8];
        int effects=0;
        for (int i=0;i<slots.Length;i++) if (dd->Items[slots[i]].IsActive) effects |= 1<<i;
        _floorPanel = _floorTimes.Sample(state.DungeonId,state.Floor,dd->PassageProgress,effects,
            EnemyChaseHelper.CountAggroedHostiles(), now);
    }

    private static void DrawPanelRows(FloorPanel p)
    {
        ImGui.Separator();
        ImGui.TextUnformatted(L10n.Text("怪物重生 ","Respawn ")+p.Respawn);
        if (ImGui.IsItemHovered()) ImGui.SetTooltip(L10n.Text("按本层已观察时间估算，途中接手可能有偏差。","Estimated from observed time. Joining mid-floor can shift the timer."));
        ImGui.SameLine(); ImGui.TextUnformatted(L10n.Text("  陷阱 ","  Traps ")+p.Traps);
        ImGui.SameLine(); ImGui.TextColored(p.Open ? Gold : MutedText, L10n.Text("  传送门 ","  Gate ")+p.Passage);
        ImGui.SameLine(); ImGui.TextUnformatted(L10n.Text("  仇恨 ","  Aggro ")+p.Aggro);
        ImGui.Separator();
        ImGui.TextColored(Gold,L10n.Text("楼层计时","Floor times"));
        ImGui.SameLine(Em*18);
        ImGui.TextColored(Gold,L10n.Text("本层生效","Floor effects"));
        void Clock(int j)
        {
            if (p.IsCurrent(j)) ImGui.TextColored(Gold,p.TimeAt(j));
            else ImGui.TextUnformatted(p.TimeAt(j));
        }
        for (int i=0;i<6;i++)
        {
            if (i<5) { Clock(i); ImGui.SameLine(Em*9); Clock(i+5); }
            else ImGui.Dummy(new Vector2(1, ImGui.GetTextLineHeight()));
            ImGui.SameLine(Em*18);
            if (p.Enabled(i)) ImGui.TextColored(Gold,"+ "+p.Effects[i]);
            else ImGui.TextDisabled("– "+p.Effects[i]);
        }
    }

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
		ImGui.TextDisabled(" │ " + (DetailedMini ? stats?.EffectiveTimeText ?? "--:--" : statsText));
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
		DrawStopWarning(mini: true);
		ImGui.SameLine();
		if (ImGui.SmallButton(L10n.Text("展开##fsdMiniExpand", "Expand##fsdMiniExpand")))
		{
			expandToMain();
		}
		if (ImGui.IsItemHovered())
		{
			ImGui.SetTooltip(L10n.Text("展开主窗口", "Show main window"));
		}
        if (DetailedMini && _floorPanel is { } p) DrawPanelRows(p);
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
