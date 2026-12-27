#nullable enable
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;

namespace DeepDungeon.Fsd.Dalamud.Runtime;

// The owner thread runs its own message pump. It never calls Dalamud or ImGui.
// WS_EX_NOACTIVATE and manual dragging keep keyboard focus in the foreground app.
internal sealed partial class DesktopOverlay : IDisposable
{
	private const int Width = 336;
	private const int ExStyle = 0x08000000 | 0x80000 | 0x80 | 8; // no activate, layered, tool window, topmost
	private readonly Thread _thread;
	private readonly Func<bool> _foreground;
	private readonly WindowProc _proc;
	private volatile DesktopFrame _pending;
	private volatile bool _stopping;
	private volatile string? _fault;
	private DesktopPoint? _moved;
	private nint _window, _original;
	private DesktopFrame? _shown;
	private int _reset = -1, _dpi = 96;
	private bool _visible, _dragging, _stale;
	private Point _anchor;
	private int W => Scale(Width);
	private int H => Scale(_shown?.Height ?? 112);
	private int Scale(int value) => (value * _dpi + 48) / 96;

	internal DesktopOverlay(DesktopFrame initial, Func<bool> foreground)
	{
		_pending = initial;
		_foreground = foreground;
		_proc = Handle;
		_thread = new Thread(Pump) { Name = "DDH desktop", IsBackground = true };
		_thread.UnsafeStart();
	}

	internal string? Fault => _fault;
	internal void Publish(DesktopFrame frame) => _pending = frame;
	internal DesktopPoint? TakePosition() => Interlocked.Exchange(ref _moved, null);

	public void Dispose()
	{
		_stopping = true;
		var hwnd = Volatile.Read(ref _window);
		if (hwnd != 0) PostMessageW(hwnd, 0, 0, 0); // Wake the pump with WM_NULL.
		_thread.Join(1500);
	}

	private void Pump()
	{
		try
		{
			_window = CreateWindowExW(ExStyle, "STATIC", "DDH · 深宫引路人", 0x80000100u,
				_pending.X ?? 0, _pending.Y ?? 0, Width, 112, 0, 0, 0, 0);
			if (_window == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
			_original = SetWindowLongPtrW(_window, -4, Marshal.GetFunctionPointerForDelegate(_proc));
			if (_original == 0) throw new Win32Exception(Marshal.GetLastWin32Error());
			while (!_stopping)
			{
				while (!_stopping && PeekMessageW(out var message, 0, 0, 0, 1))
				{
					if (message.Id == 0x12) return;
					DispatchMessageW(ref message);
				}
				if (_stopping) break;
				Refresh();
				MsgWaitForMultipleObjectsEx(0, 0, 150, 0x04FF, 4);
			}
		}
		catch (Exception e) { _fault = e.Message; }
		finally
		{
			if (_original != 0) SetWindowLongPtrW(_window, -4, _original);
			var hwnd = Interlocked.Exchange(ref _window, 0);
			if (hwnd != 0) DestroyWindow(hwnd);
			GC.KeepAlive(_proc);
		}
	}

	private void Refresh()
	{
		var f = _pending;
		long now = Environment.TickCount64;
		bool show = f.Visible(now, f.BackgroundOnly && _foreground());
		if (!show)
		{
			if (_visible) { EndDrag(); ShowWindow(_window, 0); _visible = false; }
			return;
		}
		int dpi = (int)GetDpiForWindow(_window);
		bool stale = f.Stale(now);
		if (_visible && ReferenceEquals(f, _shown) && stale == _stale && _reset == f.Reset && dpi == _dpi) return;
		bool resize = !_visible || _reset != f.Reset || dpi != _dpi || _shown?.Height != f.Height;
		if (_shown?.ClickThrough != f.ClickThrough)
		{
			EndDrag();
			SetWindowLongPtrW(_window, -20, ExStyle | (f.ClickThrough ? 0x20 : 0));
			resize = true;
		}
		if (_shown?.Opacity != f.Opacity &&
			!SetLayeredWindowAttributes(_window, 0, (byte)(f.Opacity * 255 / 100), 2))
			throw new Win32Exception(Marshal.GetLastWin32Error());
		_shown = f;
		_stale = stale;
		_dpi = Math.Clamp(dpi, 96, 768);
		if (resize && !_dragging)
		{
			GetWindowRect(_window, out var rect);
			bool reset = _reset != f.Reset;
			Place(reset ? f.X : rect.Left, reset ? f.Y : rect.Top);
			_reset = f.Reset;
		}
		InvalidateRect(_window, 0, false);
		if (!_visible) { ShowWindow(_window, 4); _visible = true; }
	}

	private DesktopPoint Place(int? x, int? y)
	{
		var target = new Point(x ?? 0, y ?? 0);
		var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
		if (!GetMonitorInfoW(MonitorFromPoint(target, 2), ref info))
			throw new Win32Exception(Marshal.GetLastWin32Error());
		var work = info.Work;
		var point = new DesktopPoint(x ?? work.Right - W - Scale(24), y ?? work.Top + Scale(48))
			.Fit(work.Left, work.Top, work.Right, work.Bottom, W, H);
		if (!SetWindowPos(_window, -1, point.X, point.Y, W, H, 0x10 | 0x20))
			throw new Win32Exception(Marshal.GetLastWin32Error());
		return point;
	}

	private void EndDrag()
	{
		if (!_dragging) return;
		_dragging = false;
		ReleaseCapture();
		if (GetWindowRect(_window, out var r))
			Interlocked.Exchange(ref _moved, Place(r.Left, r.Top));
	}

	private nint Handle(nint hwnd, uint id, nint w, nint l)
	{
		try
		{
			switch (id)
			{
				case 0x21: return 3; // WM_MOUSEACTIVATE: MA_NOACTIVATE
				case 0x84: return _shown?.ClickThrough == true ? -1 : 1;
				case 0x201: // left button down
					if (_shown?.ClickThrough != true && GetCursorPos(out var p) && GetWindowRect(hwnd, out var rect))
					{
						_anchor = new(p.X - rect.Left, p.Y - rect.Top);
						_dragging = true;
						SetCapture(hwnd);
					}
					return 0;
				case 0x200:
					if (_dragging && GetCursorPos(out var cursor))
						SetWindowPos(hwnd, 0, cursor.X - _anchor.X, cursor.Y - _anchor.Y, 0, 0, 0x15);
					return 0;
				case 0x202: case 0x215: EndDrag(); return 0;
				case 0x7E: case 0x1A: _reset = -1; return 0;
				case 0x14: return 1;
				case 0x0F:
					nint dc = BeginPaint(hwnd, out var ps);
					try { if (_shown != null && dc != 0) Paint(dc, _shown); }
					finally { EndPaint(hwnd, ref ps); }
					return 0;
				case 0x10: _stopping = true; return 0;
			}
			return CallWindowProcW(_original, hwnd, id, w, l);
		}
		catch (Exception e) { _fault = e.Message; _stopping = true; return 0; }
	}

	[StructLayout(LayoutKind.Sequential)] private struct Point(int x, int y) { public int X = x, Y = y; }
	[StructLayout(LayoutKind.Sequential)] private struct Rect(int x, int y, int right, int bottom)
	{
		public int Left = x, Top = y, Right = right, Bottom = bottom;
	}
	[StructLayout(LayoutKind.Sequential)] private struct MonitorInfo
	{
		public int Size; public Rect Monitor, Work; public uint Flags;
	}
	[StructLayout(LayoutKind.Sequential)] private struct Message
	{
		public nint Window; public uint Id; public nint W, L; public uint Time; public Point Position; public uint Private;
	}
	[StructLayout(LayoutKind.Sequential, Size = 72)] private struct PaintStruct { public nint DC; }
	private delegate nint WindowProc(nint hwnd, uint id, nint w, nint l);
	private const string User = "user32.dll";
	[DllImport(User, CharSet = CharSet.Unicode, SetLastError = true)] private static extern nint CreateWindowExW(int ex, string cls, string name, uint style, int x, int y, int width, int height, nint parent, nint menu, nint module, nint param);
	[DllImport(User, SetLastError = true)] private static extern nint SetWindowLongPtrW(nint hwnd, int slot, nint value);
	[DllImport(User)] private static extern nint CallWindowProcW(nint proc, nint hwnd, uint id, nint w, nint l);
	[DllImport(User)] private static extern bool DestroyWindow(nint hwnd);
	[DllImport(User)] private static extern bool ShowWindow(nint hwnd, int show);
	[DllImport(User, SetLastError = true)] private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);
	[DllImport(User, SetLastError = true)] private static extern bool SetLayeredWindowAttributes(nint hwnd, uint key, byte alpha, uint flags);
	[DllImport(User)] private static extern bool PostMessageW(nint hwnd, uint id, nint w, nint l);
	[DllImport(User)] private static extern bool PeekMessageW(out Message msg, nint hwnd, uint first, uint last, uint remove);
	[DllImport(User)] private static extern nint DispatchMessageW(ref Message msg);
	[DllImport(User)] private static extern uint MsgWaitForMultipleObjectsEx(uint count, nint handles, uint timeout, uint mask, uint flags);
	[DllImport(User)] private static extern bool GetWindowRect(nint hwnd, out Rect rect);
	[DllImport(User)] private static extern uint GetDpiForWindow(nint hwnd);
	[DllImport(User)] private static extern nint MonitorFromPoint(Point point, uint flags);
	[DllImport(User, SetLastError = true)] private static extern bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);
	[DllImport(User)] private static extern bool GetCursorPos(out Point point);
	[DllImport(User)] private static extern nint SetCapture(nint hwnd);
	[DllImport(User)] private static extern bool ReleaseCapture();
	[DllImport(User)] private static extern bool InvalidateRect(nint hwnd, nint rect, bool erase);
	[DllImport(User)] private static extern nint BeginPaint(nint hwnd, out PaintStruct paint);
	[DllImport(User)] private static extern bool EndPaint(nint hwnd, ref PaintStruct paint);
}
