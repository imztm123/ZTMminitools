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
			return $"第 {snapshot.Floor.Value} 层";
		}
		if (snapshot.Kind == FsdActivityKind.Transitioning)
		{
			return "过图中";
		}
		return "城外";
	}

	internal static string FormatStats(int? hoardsAcquired, int? hoardsSkipped)
	{
		return "宝藏 " + FormatCount(hoardsAcquired) + "  跳过 " + FormatCount(hoardsSkipped);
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
