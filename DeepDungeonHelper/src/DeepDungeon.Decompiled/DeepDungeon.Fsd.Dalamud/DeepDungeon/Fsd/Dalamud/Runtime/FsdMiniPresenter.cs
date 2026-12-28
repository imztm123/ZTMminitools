// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-23.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
#nullable enable
using System;

namespace DeepDungeon.Fsd.Dalamud.Runtime;

internal static class FsdMiniPresenter
{
	internal static string FormatFloor(in FsdActivitySnapshot snapshot)
	{
		if (snapshot.HasValidFloor && snapshot.Floor.HasValue)
		{
			return (L10n.English ? $"Floor {snapshot.Floor.Value}" : L10n.Chinese($"第 {snapshot.Floor.Value} 层"));
		}
		if (snapshot.Kind == FsdActivityKind.Transitioning)
		{
			return L10n.Text("过图中", "Loading");
		}
		return L10n.Text("城外", "Outside");
	}

	internal static string FormatStats(int? hoardsAcquired, int? hoardsSkipped)
	{
		return L10n.Text("宝藏 ", "Found ") + FormatCount(hoardsAcquired) + L10n.Text("  跳过 ", "  Missed ") + FormatCount(hoardsSkipped);
	}

	internal static string FormatLine(in FsdActivitySnapshot snapshot, int? hoardsAcquired, int? hoardsSkipped)
	{
		return "◆ " + FormatFloor(in snapshot) + " · " + FsdActivityPresenter.Label(in snapshot) + " │ " + FormatStats(hoardsAcquired, hoardsSkipped);
	}

	internal static bool TryStop(bool canStop, Action stop)
	{
		if (!canStop)
		{
			return false;
		}
		stop();
		return true;
	}

	private static string FormatCount(int? value)
	{
		return value.HasValue ? value.Value.ToString() : "—";
	}
}
