#nullable enable
// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-24.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System.Collections.Generic;

namespace DeepDungeon.Fsd.Core;

public static class SpeedLevelingPolicy
{
	public static bool IsMode(FarmingMode? mode)
	{
		return mode == FarmingMode.SpeedLeveling;
	}

	public static bool IsValidEntry(uint dungeonId, int startFloor)
	{
		return dungeonId switch
		{
			1u => startFloor == 1 || startFloor == 51,
			2u => startFloor == 1 || startFloor == 21,
			3u => startFloor == 1 || startFloor == 21,
			4u => startFloor == 1 || startFloor == 21 || startFloor == 31 || startFloor == 51 || startFloor == 71,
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
			4u => new[] { 1, 21, 31, 51, 71 },
			_ => new[] { 1 },
		};
	}

	public static int NormalizeEntry(uint dungeonId, int startFloor)
	{
		return IsValidEntry(dungeonId, startFloor) ? startFloor : 1;
	}

	public static string GetEntryLabel(int startFloor)
	{
		return $"{startFloor}–{startFloor + 9} 层";
	}

	public static bool AllowsStartFloorValidation(uint dungeonId, int startFloor, bool hasResumeSlot, int? stopAfterFloor)
	{
		return !hasResumeSlot && !stopAfterFloor.HasValue && IsValidEntry(dungeonId, startFloor);
	}

	public static bool AllowsFloorClearOnOpenPassage(FarmingMode? mode, bool passageOpen)
	{
		return mode != FarmingMode.SpeedLeveling || !passageOpen;
	}

	public static bool AllowsAutomaticPomanderSlot(uint dungeonId, uint slotIndex)
	{
		if (slotIndex is 6u or 9u or 13u)
		{
			return false;
		}
		return dungeonId switch
		{
			1u or 2u => slotIndex is 0u or 1u or 2u or 3u or 4u or 5u or 7u or 8u or 10u or 14u,
			3u => slotIndex is 0u or 1u or 2u or 3u or 4u or 5u or 7u or 8u or 10u or 12u or 14u,
			4u => slotIndex is 0u or 1u or 2u or 3u or 4u or 5u or 7u or 8u or 10u or 11u or 14u,
			_ => false,
		};
	}
}
