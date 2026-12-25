#nullable enable
// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-26.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System.Collections.Generic;

namespace DeepDungeon.Fsd.Core;

public static class HoardEntryPolicy
{
	public static bool IsValidEntry(uint dungeonId, int startFloor)
	{
		return dungeonId switch
		{
			1u => startFloor == 1 || startFloor == 51,
			2u => startFloor == 1 || startFloor == 21,
			3u => startFloor == 1 || startFloor == 21,
			4u => startFloor == 21 || startFloor == 31 || startFloor == 71,
			_ => false,
		};
	}

	public static IReadOnlyList<int> GetEntryFloors(uint dungeonId)
	{
		return dungeonId switch
		{
			1u => new[] { 1, 51 },
			2u => new[] { 1, 21 },
			3u => new[] { 1, 21 },
			4u => new[] { 21, 31, 71 },
			_ => new[] { 21 },
		};
	}

	public static int DefaultEntry(uint dungeonId)
	{
		return dungeonId == 4u ? 21 : 1;
	}

	public static int NormalizeEntry(uint dungeonId, int startFloor)
	{
		return IsValidEntry(dungeonId, startFloor) ? startFloor : DefaultEntry(dungeonId);
	}

	public static string GetEntryLabel(int startFloor)
	{
		return $"{startFloor}–{startFloor + 9} 层";
	}
}
