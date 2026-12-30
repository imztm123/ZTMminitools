// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-23.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;
using System.Collections.Generic;
using DeepDungeon.Fsd.Dalamud.Runtime;

namespace DeepDungeon.Fsd.Dalamud;

internal readonly record struct FsdCommandEntry(string Syntax, string Summary, bool Advanced);

internal static class FsdCommandCatalog
{
	internal static FsdCommandEntry[] Common => new FsdCommandEntry[]
	{
		new FsdCommandEntry("/ddh", L10n.Text("打开或关闭主窗口。", "Toggle main window."), Advanced: false),
		new FsdCommandEntry("/ddh mini", L10n.Text("切换主窗口与迷你状态条。", "Toggle mini bar."), Advanced: false),
		new FsdCommandEntry("/ddh start", L10n.Text("使用首页当前选择开始探索。", "Start with current settings."), Advanced: false),
		new FsdCommandEntry("/ddh stop", L10n.Text("停止当前探索。", "Stop current run."), Advanced: false),
		new FsdCommandEntry("/ddh status", L10n.Text("查看当前探索状态。", "Show status."), Advanced: false),
		new FsdCommandEntry("/ddh help", L10n.Text("查看命令帮助。", "Show help."), Advanced: false)
	};

	internal static FsdCommandEntry[] AdvancedCommands => new FsdCommandEntry[]
	{
		new FsdCommandEntry("/ddh start [stopAfterFloor=10..200] [startFloor=1..191] [resumeSlot=0|1] [holdOnFailure=true|false] [holdAfterClear=true|false]", L10n.Text("带参启动探索。", "Start with parameters."), Advanced: true),
		new FsdCommandEntry(L10n.Text("/ddh los [y=<绝对世界 Y> | yOffset=<相对射线偏移>]", "/ddh los [y=<world Y> or yOffset=<relative offset>]"), L10n.Text("查看当前目标视线。", "Check target line of sight."), Advanced: true),
		new FsdCommandEntry("/ddh los hover=true|false", L10n.Text("实时视线与施法起点记录。", "Track line of sight and cast origins."), Advanced: true),
		new FsdCommandEntry(L10n.Text("/ddh terrain-capture output=<目录> | enabled=false", "/ddh terrain-capture output=<folder> or enabled=false"), L10n.Text("捕获地图地形数据。", "Capture terrain."), Advanced: true),
		new FsdCommandEntry("/ddh terrain-export", L10n.Text("导出地图地形数据。", "Export terrain."), Advanced: true),
		new FsdCommandEntry("/ddh nav-debug [goto=x,z|stop]", L10n.Text("导航调试。", "Debug navigation."), Advanced: true),
		new FsdCommandEntry("/ddh preflight [startFloor=21|31|71]", L10n.Text("城前检查。", "Check entry requirements."), Advanced: true),
		new FsdCommandEntry("/ddh close-entry", L10n.Text("关闭入口窗口。", "Close entry window."), Advanced: true),
		new FsdCommandEntry("/ddh leave confirm=leave-deep-dungeon", L10n.Text("强制离开当前深层迷宫。", "Force leave deep dungeon."), Advanced: true),
		new FsdCommandEntry("/ddh delete-save slotNumber=1|2 confirm=delete-pt-save-slot", L10n.Text("删除指定深层迷宫存档。", "Delete a specific save."), Advanced: true),
		new FsdCommandEntry("/ddh start-pt startFloor=21|31|71 confirm=start-pt-ddh [targetLoops=1..] [infinite=true|false] [leaveMode=default|finish|hoard|immediate|boss|minutes]", L10n.Text("启动朝圣交错路专用探索。", "Start Pilgrim's Traverse."), Advanced: true),
#if !DDH_TW
		new FsdCommandEntry("/ddh smart-tp x=<x> y=<y> z=<z> [force=true]", L10n.Text("野外智能潜水TP（仅野外，副本内禁用）。", "Overworld Smart Dive TP (overworld only; blocked in duties)."), Advanced: true)
#endif
	};

	internal static string[] KnownOperations =
	{
		"help", "status", "start", "stop", "mini", "los", "terrain-capture", "terrain-export",
		"nav-debug", "preflight", "close-entry", "leave", "delete-save", "start-pt"
#if !DDH_TW
		, "smart-tp"
#endif
	};

	internal static string[] CommandLines
	{
		get
		{
			List<string> list = new List<string>();
			foreach (FsdCommandEntry entry in Common) list.Add(entry.Syntax);
			foreach (FsdCommandEntry entry in AdvancedCommands) list.Add(entry.Syntax);
			return list.ToArray();
		}
	}

	internal static bool IsKnownOperation(string operation)
	{
		foreach (string known in KnownOperations)
		{
			if (string.Equals(known, operation, StringComparison.OrdinalIgnoreCase))
			{
				return true;
			}
		}
		return false;
	}

	internal static bool IsDangerous(FsdCommandEntry entry)
	{
		return entry.Syntax.StartsWith("/ddh leave ", StringComparison.Ordinal)
			|| entry.Syntax.StartsWith("/ddh delete-save ", StringComparison.Ordinal)
			|| entry.Syntax.StartsWith("/ddh start-pt ", StringComparison.Ordinal);
	}

	internal static string CopyTemplate(FsdCommandEntry entry)
	{
		if (entry.Syntax.StartsWith("/ddh leave ", StringComparison.Ordinal))
		{
			return L10n.Text("/ddh leave confirm=<填写 leave-deep-dungeon>", "/ddh leave confirm=<enter leave-deep-dungeon>");
		}
		if (entry.Syntax.StartsWith("/ddh delete-save ", StringComparison.Ordinal))
		{
			return L10n.Text("/ddh delete-save slotNumber=<填写 1 或 2> confirm=<填写 delete-pt-save-slot>", "/ddh delete-save slotNumber=<1 or 2> confirm=<enter delete-pt-save-slot>");
		}
		if (entry.Syntax.StartsWith("/ddh start-pt ", StringComparison.Ordinal))
		{
			return L10n.Text("/ddh start-pt startFloor=<填写 21、31 或 71> confirm=<填写 start-pt-ddh>", "/ddh start-pt startFloor=<21, 31 or 71> confirm=<enter start-pt-ddh>");
		}
		return entry.Syntax;
	}

	internal static string[] BuildHelpLines()
	{
		List<string> lines = new List<string> { L10n.Text("[深宫引路人] 常用指令：", "[DDH] Commands") };
		foreach (FsdCommandEntry entry in Common)
		{
			lines.Add((entry.Syntax + " - " + entry.Summary).Replace("\r", string.Empty, StringComparison.Ordinal));
		}
		lines.Add(L10n.Text("高级与维护指令：", "Advanced commands"));
		foreach (FsdCommandEntry entry in AdvancedCommands)
		{
			lines.Add((entry.Syntax + " - " + entry.Summary).Replace("\r", string.Empty, StringComparison.Ordinal));
		}
		return lines.ToArray();
	}

	internal static string BuildHelpText()
	{
		return string.Join("\n", BuildHelpLines());
	}
}

internal readonly record struct FsdCommandInvocation(bool ToggleWindow, bool ToggleMini, string Operation, string[] Arguments);

internal static class FsdCommandParser
{
	internal static bool TryParse(string arguments, out FsdCommandInvocation invocation, out string error)
	{
		string[] args = (arguments ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
		if (args.Length == 0)
		{
			invocation = new FsdCommandInvocation(ToggleWindow: true, ToggleMini: false, string.Empty, Array.Empty<string>());
			error = string.Empty;
			return true;
		}
		string operation = args[0].ToLowerInvariant();
		if (!FsdCommandCatalog.IsKnownOperation(operation))
		{
			invocation = default;
			error = L10n.Text("未知命令。使用 /ddh help 查看帮助。", "Unknown command. Type /ddh help.");
			return false;
		}
		string normalized = operation;
		string[] normalizedArgs = new string[args.Length];
		normalizedArgs[0] = normalized;
		Array.Copy(args, 1, normalizedArgs, 1, args.Length - 1);
		if (!ValidateOptions(operation, normalizedArgs, out error))
		{
			invocation = default;
			return false;
		}
		invocation = new FsdCommandInvocation(ToggleWindow: false, ToggleMini: operation == "mini", operation, normalizedArgs);
		error = string.Empty;
		return true;
	}

	private static bool ValidateOptions(string operation, string[] args, out string error)
	{
		string? positionalName = null;
		string[] allowed;
		switch (operation)
		{
			case "help":
			case "status":
			case "stop":
			case "mini":
			case "terrain-export":
			case "close-entry":
				allowed = Array.Empty<string>();
				break;
			case "start":
				allowed = new[] { "stopAfterFloor", "startFloor", "resumeSlot", "holdOnFailure", "holdAfterClear" };
				break;
			case "los":
				positionalName = "y";
				allowed = new[] { "y", "yOffset", "hover" };
				break;
			case "terrain-capture":
				allowed = new[] { "compiler", "sqpack", "output", "enabled" };
				break;
			case "nav-debug":
				positionalName = "goto";
				allowed = new[] { "goto" };
				break;
			case "preflight":
				positionalName = "startFloor";
				allowed = new[] { "startFloor" };
				break;
			case "leave":
				allowed = new[] { "confirm" };
				break;
			case "delete-save":
				positionalName = "slotNumber";
				allowed = new[] { "slotNumber", "confirm" };
				break;
			case "start-pt":
				allowed = new[] { "startFloor", "targetLoops", "infinite", "confirm", "leaveMode" };
				break;
#if !DDH_TW
			case "smart-tp":
				positionalName = "action";
				allowed = new[] { "action", "x", "y", "z", "force", "enabled" };
				break;
#endif
			default:
				allowed = Array.Empty<string>();
				break;
		}
		Dictionary<string, string> values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
		for (int i = 1; i < args.Length; i++)
		{
			string text = args[i];
			int equals = text.IndexOf('=');
			string name;
			string value;
			if (equals < 0 && positionalName != null && i == 1)
			{
				name = positionalName;
				value = text;
			}
			else
			{
				if (equals <= 0 || equals == text.Length - 1 || text.IndexOf('=', equals + 1) >= 0)
				{
					error = L10n.Text("参数格式应为 name=value。", "Use name=value.");
					return false;
				}
				name = text.Substring(0, equals);
				value = text.Substring(equals + 1);
			}
			bool allowedName = false;
			foreach (string allowedNameItem in allowed)
			{
				if (string.Equals(allowedNameItem, name, StringComparison.OrdinalIgnoreCase))
				{
					allowedName = true;
					break;
				}
			}
			if (!allowedName)
			{
				error = L10n.Text("未知参数：", "Unknown argument: ") + name;
				return false;
			}
			if (!values.TryAdd(name, value))
			{
				error = L10n.Text("重复参数：", "Duplicate argument: ") + name;
				return false;
			}
		}
		if (operation == "start-pt")
		{
			if (!values.TryGetValue("startFloor", out string? startFloor) || (startFloor != "21" && startFloor != "31" && startFloor != "71"))
			{
				error = L10n.Text("start-pt 需要 startFloor=21、31 或 71。", "start-pt requires startFloor=21, 31 or 71.");
				return false;
			}
			if (!values.TryGetValue("confirm", out string? confirmation) || !string.Equals(confirmation, "start-pt-ddh", StringComparison.Ordinal))
			{
				error = L10n.Text("start-pt 需要 confirm=start-pt-ddh。", "start-pt requires confirm=start-pt-ddh.");
				return false;
			}
		}
		else if (operation == "leave")
		{
			if (!values.TryGetValue("confirm", out string? confirmation) || !string.Equals(confirmation, "leave-deep-dungeon", StringComparison.Ordinal))
			{
				error = L10n.Text("leave 需要 confirm=leave-deep-dungeon。", "leave requires confirm=leave-deep-dungeon.");
				return false;
			}
		}
		else if (operation == "delete-save")
		{
			if (!values.TryGetValue("slotNumber", out string? slotNumber) || (slotNumber != "1" && slotNumber != "2"))
			{
				error = L10n.Text("delete-save 需要 slotNumber=1 或 2。", "delete-save requires slotNumber=1 or 2.");
				return false;
			}
			if (!values.TryGetValue("confirm", out string? confirmation) || !string.Equals(confirmation, "delete-pt-save-slot", StringComparison.Ordinal))
			{
				error = L10n.Text("delete-save 需要 confirm=delete-pt-save-slot。", "delete-save requires confirm=delete-pt-save-slot.");
				return false;
			}
		}
		error = string.Empty;
		return true;
	}
}

internal static class FsdStartCommandRouter
{
	internal static bool BareStartShouldResume(int argumentCount, bool progressionPauseLocked)
	{
		return argumentCount == 1 && progressionPauseLocked;
	}
}

internal static class FsdCommandStatusFormatter
{
	internal static string Format(in FsdActivitySnapshot snapshot)
	{
		return FsdActivityPresenter.StatusLine(in snapshot);
	}
}

public sealed class FsdCommandDispatcher
{
	private readonly Action _toggleWindow;
	private readonly Action<string[]> _execute;
	private readonly Action<string> _printChat;
	private readonly Action? _toggleMini;

	public FsdCommandDispatcher(Action toggleWindow, Action<string[]> execute, Action<string> printChat, Action? toggleMini = null)
	{
		_toggleWindow = toggleWindow;
		_execute = execute;
		_printChat = printChat;
		_toggleMini = toggleMini;
	}

	public bool Dispatch(string arguments)
	{
		if (!FsdCommandParser.TryParse(arguments, out FsdCommandInvocation invocation, out string error))
		{
			_printChat(error);
			return false;
		}
		if (invocation.ToggleMini)
		{
			_toggleMini?.Invoke();
			return true;
		}
		if (invocation.ToggleWindow)
		{
			_toggleWindow();
			return true;
		}
		_execute(invocation.Arguments);
		return true;
	}
}
