// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-23.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;
using System.Diagnostics;
using System.IO;

namespace DeepDungeon.Fsd.Dalamud;

internal static class FsdIncidentDirectory
{
	internal static bool TryOpen(string directory, Action<string> launch, out string error)
	{
		try
		{
			Directory.CreateDirectory(directory);
			launch(directory);
			error = string.Empty;
			return true;
		}
		catch (Exception ex)
		{
			error = L10n.Text("打开异常快照目录失败：", "Could not open snapshot folder: ") + ex.Message;
			return false;
		}
	}

	internal static void LaunchExplorer(string directory)
	{
		Process.Start(new ProcessStartInfo
		{
			FileName = "explorer.exe",
			Arguments = "\"" + directory + "\"",
			UseShellExecute = true
		});
	}
}
