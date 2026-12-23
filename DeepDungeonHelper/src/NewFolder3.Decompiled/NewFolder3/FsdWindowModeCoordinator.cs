// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-23.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
#nullable enable
using Dalamud.Interface.Windowing;

namespace NewFolder3;

internal interface IFsdWindowOpenState
{
	bool IsOpen { get; set; }
}

internal sealed class FsdWindowModeCoordinator
{
	private readonly IFsdWindowOpenState _main;
	private readonly IFsdWindowOpenState _mini;

	internal FsdWindowModeCoordinator(IFsdWindowOpenState main, IFsdWindowOpenState mini)
	{
		_main = main;
		_mini = mini;
	}

	internal void ToggleFromMain()
	{
		_main.IsOpen = false;
		_mini.IsOpen = true;
	}

	internal void ToggleFromMini()
	{
		_mini.IsOpen = false;
		_main.IsOpen = true;
	}

	internal void ToggleMini()
	{
		if (_main.IsOpen)
		{
			_main.IsOpen = false;
			_mini.IsOpen = true;
		}
		else if (_mini.IsOpen)
		{
			_mini.IsOpen = false;
			_main.IsOpen = true;
		}
		else
		{
			_mini.IsOpen = true;
		}
	}

	internal void ToggleMain()
	{
		if (_main.IsOpen)
		{
			_main.IsOpen = false;
		}
		else
		{
			_mini.IsOpen = false;
			_main.IsOpen = true;
		}
	}

	internal void OpenMain()
	{
		_mini.IsOpen = false;
		_main.IsOpen = true;
	}
}

internal sealed class WindowOpenState : IFsdWindowOpenState
{
	private readonly Window _window;

	internal WindowOpenState(Window window)
	{
		_window = window;
	}

	public bool IsOpen
	{
		get => _window.IsOpen;
		set => _window.IsOpen = value;
	}
}
