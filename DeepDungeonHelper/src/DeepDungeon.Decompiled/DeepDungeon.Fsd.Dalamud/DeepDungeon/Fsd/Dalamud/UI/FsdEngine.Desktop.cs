#nullable enable
using System;
using DeepDungeon.Fsd.Runtime;
using Dalamud.Bindings.ImGui;
using DeepDungeon.Fsd.Dalamud.Runtime;
using static DeepDungeon.Fsd.Dalamud.GuideTheme;

namespace DeepDungeon.Fsd.Dalamud;

internal partial class FsdEngine
{
	private DesktopOverlay? _desktop;
	private long _nextDesktopSample, _previewUntil, _desktopErrorUntil;
	private int _desktopReset;
	private bool _desktopActive;
	private string? _desktopFault;

	private void SaveDesktopPosition()
	{
		if (_desktop?.TakePosition() is not { } position) return;
		_configuration.DesktopX = position.X;
		_configuration.DesktopY = position.Y;
		_configuration.Save();
	}

	private void CloseDesktop()
	{
		var overlay = _desktop;
		_desktop = null;
		overlay?.Dispose();
		_desktopActive = false;
		_previewUntil = _desktopErrorUntil = 0;
	}

	private void UpdateDesktop()
	{
		var s = _configuration;
		if (!s.DesktopOverlayEnabled && _desktop == null) return;
		long now = Environment.TickCount64;
		var activity = CurrentActivitySnapshot;
		if (now < _nextDesktopSample && activity.IsActive == _desktopActive && s.DesktopOverlayEnabled) return;
		_nextDesktopSample = now + 1000;
		try
		{
			SaveDesktopPosition();
			if (!s.DesktopOverlayEnabled) { CloseDesktop(); return; }
			if (_desktopFault != null) return;
			if (_desktop?.Fault is { } failure) throw new InvalidOperationException(failure);
			bool error = activity.Kind == FsdActivityKind.ErrorStopped;
			if (_desktopActive && !activity.IsActive && error) _desktopErrorUntil = now + 15000;
			if (activity.IsActive || !error) _desktopErrorUntil = 0;
			_desktopActive = activity.IsActive;

			var stats = _ddHost?.FloorController.SessionStats.CurrentRun;
			var last = activity.IsActive ? null : _lastHarvest;
			string area = activity.DungeonName ?? L10n.Text("深宫引路人", "Deep Dungeon Helper");
			if (activity.HasValidFloor) area += "  ·  " + FsdMiniPresenter.FormatFloor(activity);
			else if (last != null) area = last.Area + "  ·  " + last.Segment;
			var elapsed = stats?.EffectiveTime ?? TimeSpan.Zero;
			var frame = new DesktopFrame(now, _previewUntil, _desktopErrorUntil, Service.ClientState.IsLoggedIn,
				activity.IsActive, s.DesktopBackgroundOnly, s.DesktopRunningOnly, s.DesktopClickThrough,
				s.DesktopShowTime, s.DesktopShowRate, Math.Clamp(s.DesktopOpacity, 35, 100),
				s.DesktopX, s.DesktopY, _desktopReset, CurrentId, area, EntranceActivity ?? FsdActivityPresenter.Label(activity), error,
				last?.Found ?? stats?.HoardsAcquired ?? 0, last?.Skipped ?? stats?.HoardsSkipped ?? 0,
				last?.Loops ?? _ddHost?.CompletedLoops ?? 0,
				last?.Clock ?? $"{(int)elapsed.TotalHours:00}:{elapsed.Minutes:00}:{elapsed.Seconds:00}",
				last?.Rate ?? stats?.HoardsPerHourText ?? "--") { Panel = DetailedMini ? _floorPanel : null };
			if (_desktop == null) _desktop = new DesktopOverlay(frame, Win32WindowFlasher.GameInForeground);
			else _desktop.Publish(frame);
		}
		catch (Exception ex)
		{
			CloseDesktop();
			_desktopFault = ex.Message;
			Service.Log.Warning(ex, "[DDH] 桌面悬浮窗已停止");
		}
	}

	private void DrawDesktopOptions()
	{
		Section(L10n.Text("游戏内悬浮图标", "In-game launcher"));
		var s = _configuration;
		void Toggle(string label, bool value, Action<bool> set)
		{
			if (!ImGui.Checkbox(label, ref value)) return;
			set(value);
			_nextDesktopSample = 0;
			s.Save();
		}
		Toggle(L10n.Text("显示 DDH 悬浮图标","Show DDH icon"), s.LauncherEnabled,
            v => { s.LauncherEnabled=v; _launcher.Cancel(); });
        if (s.LauncherEnabled)
        {
            float gap=ImGui.GetStyle().ItemSpacing.X;
            float width=ImGui.GetContentRegionAvail().X;
            string resetPosition=L10n.Text("重置位置","Reset position");
            string resetSize=L10n.Text("恢复大小","Reset size");
            float button=MathF.Max(TextW(resetPosition),TextW(resetSize))+Em*1.6f;
            string caption=L10n.Text("图标大小","Icon size");
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted(caption);
            if(width>=TextW(caption)+gap+Em*7) ImGui.SameLine();
            int scale=s.LauncherScalePercent;
            ImGui.SetNextItemWidth(MathF.Max(1,ImGui.GetContentRegionAvail().X));
            if (ImGui.SliderInt("##ddhLauncherSize",ref scale,FsdSettings.MinLauncherScale,FsdSettings.MaxLauncherScale,"%d%%"))
            {
                _launcher.Cancel();
                s.LauncherScalePercent=scale;
            }
            if (ImGui.IsItemDeactivatedAfterEdit()) s.Save();
            bool row=width>=button*2+gap;
            float w=row?(width-gap)*.5f:width;
            if(Bevel("##resetIconPosition",resetPosition,w,false,true))
            {
                _launcher.Cancel();
                s.LauncherX=s.LauncherY=-1;
                s.Save();
            }
            if(row) ImGui.SameLine();
            if(Bevel("##resetIconSize",resetSize,w,false,true))
            {
                _launcher.Cancel();
                s.LauncherScalePercent=100;
                s.Save();
            }
            ImGui.TextWrapped(L10n.Text("单击图标开关主面板，拖动调整位置。截图模式下自动隐藏。",
                "Click to toggle the main panel. Drag to move. Hidden in screenshot mode."));
        }
        Section(L10n.Text("桌面悬浮窗", "Desktop overlay"));
        Toggle(L10n.Text("启用桌面悬浮窗", "Enable desktop overlay"), s.DesktopOverlayEnabled, v => { s.DesktopOverlayEnabled = v; _desktopFault = null; });
		if (!s.DesktopOverlayEnabled) return;
		InlineIfFits(Em*7);
		if (ImGui.SmallButton(L10n.Text("预览 10 秒", "Preview 10 s")))
		{
			_previewUntil = Environment.TickCount64 + 10000;
			_nextDesktopSample = 0;
			_desktopFault = null;
		}
		InlineIfFits(Em*9);
		if (ImGui.SmallButton(L10n.Text("重置窗口位置", "Reset position")))
		{
			_desktop?.TakePosition();
			s.DesktopX = s.DesktopY = null;
			_desktopReset++;
			_nextDesktopSample = 0;
			s.Save();
		}
		if (_desktopFault != null) ImGui.TextColored(ErrorText, L10n.Text("悬浮窗启动失败：", "Overlay failed to start. ") + _desktopFault);
		Toggle(L10n.Text("仅游戏在后台时显示", "Only in background"), s.DesktopBackgroundOnly, v => s.DesktopBackgroundOnly = v);
		InlineIfFits(Em*12);
		Toggle(L10n.Text("仅探索运行时显示", "Only during runs"), s.DesktopRunningOnly, v => s.DesktopRunningOnly = v);
		Toggle(L10n.Text("显示有效时长", "Show time"), s.DesktopShowTime, v => s.DesktopShowTime = v);
		InlineIfFits(Em*10);
		Toggle(L10n.Text("显示每小时宝藏", "Show hoards/h"), s.DesktopShowRate, v => s.DesktopShowRate = v);
		InlineIfFits(Em*9);
		Toggle(L10n.Text("鼠标穿透", "Click through"), s.DesktopClickThrough, v => s.DesktopClickThrough = v);
		int opacity = s.DesktopOpacity;
		ImGui.SetNextItemWidth(Em * 15);
		if (ImGui.SliderInt(L10n.Text("窗口不透明度", "Opacity"), ref opacity, 35, 100, "%d%%"))
		{
			s.DesktopOpacity = Math.Clamp(opacity, 35, 100);
			_nextDesktopSample = 0;
		}
		if (ImGui.IsItemDeactivatedAfterEdit()) s.Save();
		ImGui.TextWrapped(L10n.Text("关闭鼠标穿透后可拖动悬浮窗。异常停止时保留红色提示 15 秒。效率按本次探索的有效时长计算，满 2 分钟后显示。", "Disable click-through to drag. Errors stay visible for 15 seconds. Rates appear after two active minutes."));
	}
}
