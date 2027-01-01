// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-23.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
#nullable enable
using System;
using System.Runtime.InteropServices;
using DeepDungeon.Fsd.Dalamud;
using FFXIVClientStructs.FFXIV.Client.UI;

namespace DeepDungeon.Fsd.Dalamud.Runtime;

internal sealed class FFXIVSoundPlayer : IFsdSoundPlayer
{
	public bool TryPlay(uint soundId, out string error)
	{
		try
		{
			if (!Service.ClientState.IsLoggedIn)
			{
				error = L10n.Text("客户端尚未登录。", "Not logged in.");
				return false;
			}
			UIGlobals.PlayChatSoundEffect(soundId);
			error = string.Empty;
			return true;
		}
		catch (Exception ex)
		{
			error = ex.Message;
			return false;
		}
	}
}

internal sealed class Win32WindowFlasher : IFsdWindowFlasher
{
	private const uint FLASHW_TRAY = 2u;
	private const uint GW_OWNER = 4u;

	private readonly uint _processId;
	private readonly Func<IntPtr> _getForegroundWindow;
	private readonly Func<IntPtr, uint> _getWindowProcessId;
	private readonly Func<IntPtr, bool> _isWindow;
	private readonly Func<IntPtr, bool> _isWindowVisible;
	private readonly Func<IntPtr> _findOwnWindow;
	private readonly Action<IntPtr> _flash;

	internal Win32WindowFlasher(
		uint? processId = null,
		Func<IntPtr>? getForegroundWindow = null,
		Func<IntPtr, uint>? getWindowProcessId = null,
		Func<IntPtr, bool>? isWindow = null,
		Func<IntPtr, bool>? isWindowVisible = null,
		Func<IntPtr>? findOwnWindow = null,
		Action<IntPtr>? flash = null)
	{
		_processId = processId ?? (uint)Environment.ProcessId;
		_getForegroundWindow = getForegroundWindow ?? NativeGetForegroundWindow;
		_getWindowProcessId = getWindowProcessId ?? NativeGetWindowProcessId;
		_isWindow = isWindow ?? NativeIsWindow;
		_isWindowVisible = isWindowVisible ?? NativeIsWindowVisible;
		_findOwnWindow = findOwnWindow ?? (() => FindOwnVisibleTopLevelWindow(_processId));
		_flash = flash ?? NativeFlash;
	}

	public bool TryFlash(out string status)
	{
		try
		{
			IntPtr own = _findOwnWindow();
			if (own == IntPtr.Zero || !_isWindow(own) || !_isWindowVisible(own))
			{
				status = L10n.Text("未找到属于当前进程的有效可见窗口，已跳过闪烁", "No visible game window. Flash skipped.");
				return false;
			}
			if (_getWindowProcessId(own) != _processId)
			{
				status = L10n.Text("目标窗口不属于当前进程，已跳过闪烁", "Wrong window owner. Flash skipped.");
				return false;
			}
			IntPtr foreground = _getForegroundWindow();
			if (foreground == IntPtr.Zero)
			{
				status = L10n.Text("无法确认前台窗口，已跳过闪烁", "Foreground window unknown. Flash skipped.");
				return false;
			}
			if (!_isWindow(foreground))
			{
				status = L10n.Text("前台窗口无效，已跳过闪烁", "Invalid foreground window. Flash skipped.");
				return false;
			}
			if (foreground == own || _getWindowProcessId(foreground) == _processId)
			{
				status = L10n.Text("当前游戏位于前台，已跳过闪烁", "Game in foreground. Flash skipped.");
				return false;
			}
			_flash(own);
			status = L10n.Text("已触发后台闪烁", "Taskbar flashed");
			return true;
		}
		catch (Exception ex)
		{
			status = L10n.Text("后台闪烁失败：", "Flash failed: ") + ex.Message;
			return false;
		}
	}

	private static IntPtr FindOwnVisibleTopLevelWindow(uint processId)
	{
		IntPtr result = IntPtr.Zero;
		EnumWindows((window, _) =>
		{
			if (!NativeIsWindowVisible(window))
			{
				return true;
			}
			if (GetWindow(window, GW_OWNER) != IntPtr.Zero)
			{
				return true;
			}
			GetWindowThreadProcessId(window, out uint windowProcessId);
			if (windowProcessId != processId)
			{
				return true;
			}
			result = window;
			return false;
		}, IntPtr.Zero);
		return result;
	}

	private static void NativeFlash(IntPtr window)
	{
		FLASHWINFO info = new FLASHWINFO
		{
			cbSize = (uint)Marshal.SizeOf<FLASHWINFO>(),
			hwnd = window,
			dwFlags = FLASHW_TRAY,
			uCount = 3u,
			dwTimeout = 0u
		};
		// FlashWindowEx returns whether the window was active before the call, not success/failure.
		FlashWindowEx(ref info);
	}

	internal static bool GameInBackground()
	{
		var window=NativeGetForegroundWindow();
		if (window==IntPtr.Zero) return false;
		var owner=NativeGetWindowProcessId(window);
		return owner!=0 && owner!=(uint)Environment.ProcessId;
	}

	internal static bool GameInForeground()
	{
		var window = NativeGetForegroundWindow();
		return window != IntPtr.Zero && NativeGetWindowProcessId(window) == (uint)Environment.ProcessId;
	}

	private static IntPtr NativeGetForegroundWindow()
	{
		return GetForegroundWindow();
	}

	private static uint NativeGetWindowProcessId(IntPtr window)
	{
		GetWindowThreadProcessId(window, out uint processId);
		return processId;
	}

	private static bool NativeIsWindow(IntPtr window)
	{
		return IsWindow(window);
	}

	private static bool NativeIsWindowVisible(IntPtr window)
	{
		return IsWindowVisible(window);
	}

	private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

	[StructLayout(LayoutKind.Sequential)]
	private struct FLASHWINFO
	{
		public uint cbSize;

		public IntPtr hwnd;

		public uint dwFlags;

		public uint uCount;

		public uint dwTimeout;
	}

	[DllImport("user32.dll")]
	private static extern bool FlashWindowEx(ref FLASHWINFO pwfi);

	[DllImport("user32.dll")]
	private static extern IntPtr GetForegroundWindow();

	[DllImport("user32.dll")]
	private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);

	[DllImport("user32.dll")]
	private static extern bool IsWindow(IntPtr hWnd);

	[DllImport("user32.dll")]
	private static extern bool IsWindowVisible(IntPtr hWnd);

	[DllImport("user32.dll")]
	private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

	[DllImport("user32.dll")]
	private static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);
}
