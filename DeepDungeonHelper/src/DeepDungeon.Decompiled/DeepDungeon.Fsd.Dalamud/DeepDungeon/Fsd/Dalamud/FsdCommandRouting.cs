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
	internal static readonly FsdCommandEntry[] Common =
	{
		new FsdCommandEntry("/ddh", "打开或关闭主窗口。", Advanced: false),
		new FsdCommandEntry("/ddh mini", "切换主窗口与迷你状态条。", Advanced: false),
		new FsdCommandEntry("/ddh start", "使用首页当前选择开始探索。", Advanced: false),
		new FsdCommandEntry("/ddh stop", "停止当前探索。", Advanced: false),
		new FsdCommandEntry("/ddh status", "查看当前探索状态。", Advanced: false),
		new FsdCommandEntry("/ddh help", "查看命令帮助。", Advanced: false)
	};

	internal static readonly FsdCommandEntry[] AdvancedCommands =
	{
		new FsdCommandEntry("/ddh start [stopAfterFloor=10..200] [startFloor=1..191] [resumeSlot=0|1] [holdOnFailure=true|false] [holdAfterClear=true|false]", "带参启动探索。", Advanced: true),
		new FsdCommandEntry("/ddh los [y=<绝对世界 Y> | yOffset=<相对射线偏移>]", "查看当前目标视线。", Advanced: true),
		new FsdCommandEntry("/ddh los hover=true|false", "实时视线与施法起点记录。", Advanced: true),
		new FsdCommandEntry("/ddh terrain-capture output=<目录> | enabled=false", "捕获地图地形数据。", Advanced: true),
		new FsdCommandEntry("/ddh terrain-export", "导出地图地形数据。", Advanced: true),
		new FsdCommandEntry("/ddh nav-debug [goto=x,z|stop]", "导航调试。", Advanced: true),
		new FsdCommandEntry("/ddh preflight [startFloor=21|31|71]", "城前检查。", Advanced: true),
		new FsdCommandEntry("/ddh close-entry", "关闭入口窗口。", Advanced: true),
		new FsdCommandEntry("/ddh leave confirm=leave-deep-dungeon", "强制离开当前深层迷宫。", Advanced: true),
		new FsdCommandEntry("/ddh delete-save slotNumber=1|2 confirm=delete-pt-save-slot", "删除指定深层迷宫存档。", Advanced: true),
		new FsdCommandEntry("/ddh start-pt startFloor=21|31|71 confirm=start-pt-ddh [targetLoops=1..] [infinite=true|false] [leaveMode=default|finish|hoard|immediate|boss|minutes]", "启动朝圣交错路专用探索。", Advanced: true)
	};

	internal static readonly string[] KnownOperations =
	{
		"help", "status", "start", "stop", "mini", "los", "terrain-capture", "terrain-export",
		"nav-debug", "preflight", "close-entry", "leave", "delete-save", "start-pt"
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
			return "/ddh leave confirm=<填写 leave-deep-dungeon>";
		}
		if (entry.Syntax.StartsWith("/ddh delete-save ", StringComparison.Ordinal))
		{
			return "/ddh delete-save slotNumber=<填写 1 或 2> confirm=<填写 delete-pt-save-slot>";
		}
		if (entry.Syntax.StartsWith("/ddh start-pt ", StringComparison.Ordinal))
		{
			return "/ddh start-pt startFloor=<填写 21、31 或 71> confirm=<填写 start-pt-ddh>";
		}
		return entry.Syntax;
	}

	internal static string[] BuildHelpLines()
	{
		List<string> lines = new List<string> { "[深宫引路人] 常用指令：" };
		foreach (FsdCommandEntry entry in Common)
		{
			lines.Add((entry.Syntax + " - " + entry.Summary).Replace("\r", string.Empty, StringComparison.Ordinal));
		}
		lines.Add("高级与维护指令：");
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
			error = "未知命令。使用 /ddh help 查看帮助。";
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
					error = "参数格式应为 name=value。";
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
				error = "未知参数：" + name;
				return false;
			}
			if (!values.TryAdd(name, value))
			{
				error = "重复参数：" + name;
				return false;
			}
		}
		if (operation == "start-pt")
		{
			if (!values.TryGetValue("startFloor", out string? startFloor) || (startFloor != "21" && startFloor != "31" && startFloor != "71"))
			{
				error = "start-pt 需要 startFloor=21、31 或 71。";
				return false;
			}
			if (!values.TryGetValue("confirm", out string? confirmation) || !string.Equals(confirmation, "start-pt-ddh", StringComparison.Ordinal))
			{
				error = "start-pt 需要 confirm=start-pt-ddh。";
				return false;
			}
		}
		else if (operation == "leave")
		{
			if (!values.TryGetValue("confirm", out string? confirmation) || !string.Equals(confirmation, "leave-deep-dungeon", StringComparison.Ordinal))
			{
				error = "leave 需要 confirm=leave-deep-dungeon。";
				return false;
			}
		}
		else if (operation == "delete-save")
		{
			if (!values.TryGetValue("slotNumber", out string? slotNumber) || (slotNumber != "1" && slotNumber != "2"))
			{
				error = "delete-save 需要 slotNumber=1 或 2。";
				return false;
			}
			if (!values.TryGetValue("confirm", out string? confirmation) || !string.Equals(confirmation, "delete-pt-save-slot", StringComparison.Ordinal))
			{
				error = "delete-save 需要 confirm=delete-pt-save-slot。";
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