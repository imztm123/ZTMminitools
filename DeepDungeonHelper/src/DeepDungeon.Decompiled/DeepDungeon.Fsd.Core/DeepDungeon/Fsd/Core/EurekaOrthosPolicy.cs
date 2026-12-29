#nullable enable
// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-24.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;

namespace DeepDungeon.Fsd.Core;

public enum EurekaOrthosStonePurpose
{
	None,
	BossDemiclone,
	SilverChestOvercap,
	SpeedLevelingDemiclone,
    ConfiguredDemiclone
}

public static class EurekaOrthosPolicy
{
	public const uint DungeonId = 3u;

	public const int FirstFloor = 1;

	public const int LastFloor = 100;

	// DeepDungeon row 3 MagiciteSlot definitions (runtime type byte = slot index + 1).
	public const byte DemicloneUno = 1;
	public const byte DemicloneDoga = 2;
	public const byte DemicloneOnion = 3;
	public const uint StormsPomanderSlotIndex = 12u;

	// Client BNpcName rows for friendly summoned demiclone entities.
	public const uint DemicloneUnoNameId = 12321u;
	public const uint DemicloneDogaNameId = 12320u;
	public const uint DemicloneOnionNameId = 12319u;

	private static readonly byte[] BossDemiclonePriority = new byte[] { DemicloneUno, DemicloneOnion, DemicloneDoga };
	private static readonly byte[] SilverOvercapDemiclonePriority = new byte[] { DemicloneDoga, DemicloneOnion, DemicloneUno };

	public static bool IsEurekaOrthos(uint dungeonId)
	{
		return dungeonId == DungeonId;
	}

	public static bool AllowsSaveDeletion(uint dungeonId)
	{
		return true;
	}

	public static bool AllowsProgressionPause(uint dungeonId)
	{
		return true;
	}

	public static bool AllowsAutomaticPomanderSlot(uint dungeonId, uint slotIndex)
	{
		return AllowsAutomaticPomanderSlot(dungeonId, slotIndex, null);
	}

	public static bool AllowsAutomaticPomanderSlot(uint dungeonId, uint slotIndex, FarmingMode? mode)
	{
		if (mode == FarmingMode.DeepProgression && slotIndex == 5u) return false;
		if (mode == FarmingMode.HoardDiscovery)
		{
			return HoardDiscoveryPomanderPolicy.IsAllowedAutomaticSlot(slotIndex);
		}
		if (mode == FarmingMode.SpeedLeveling)
		{
			return SpeedLevelingPolicy.AllowsAutomaticPomanderSlot(dungeonId, slotIndex);
		}
		return !IsEurekaOrthos(dungeonId) || slotIndex is 1u or 2u or 3u or 4u or 5u or 7u or 8u or 10u or 13u or 14u;
	}

	public static bool IsDemicloneTypeId(byte typeId)
	{
		return typeId is DemicloneUno or DemicloneDoga or DemicloneOnion;
	}

	public static bool IsDemicloneFriendlyNameId(uint nameId)
	{
		return nameId is DemicloneUnoNameId or DemicloneDogaNameId or DemicloneOnionNameId;
	}

	public static bool AllowsAutomaticStone(uint dungeonId, byte stoneId, EurekaOrthosStonePurpose purpose)
	{
		return AllowsAutomaticStone(dungeonId, stoneId, purpose, null);
	}

	public static bool AllowsAutomaticStone(uint dungeonId, byte stoneId, EurekaOrthosStonePurpose purpose, FarmingMode? mode)
	{
		if (mode == FarmingMode.HoardDiscovery) return false;
        if (!IsEurekaOrthos(dungeonId))
		{
			return true;
		}
		if (mode == FarmingMode.SpeedLeveling)
		{
			// Speed leveling keeps demiclones for the Boss room. Non-boss
			// regular use and silver-chest overcap relief are both disabled.
			return purpose == EurekaOrthosStonePurpose.BossDemiclone && IsDemicloneTypeId(stoneId);
		}
		return IsDemicloneTypeId(stoneId) && (purpose == EurekaOrthosStonePurpose.BossDemiclone || purpose == EurekaOrthosStonePurpose.SilverChestOvercap || purpose == EurekaOrthosStonePurpose.ConfiguredDemiclone || (purpose == EurekaOrthosStonePurpose.SpeedLevelingDemiclone && mode == FarmingMode.SpeedLeveling));
	}

	public static byte SelectSpeedLevelingDemiclone(uint dungeonId, ReadOnlySpan<byte> magicite, byte banId, bool anyDemicloneConfirmed, bool hasPending, bool friendlyDemiclonePresent, Func<byte, bool> isBlockedForFloor)
	{
		if (!IsEurekaOrthos(dungeonId) || banId == 6 || anyDemicloneConfirmed || hasPending || friendlyDemiclonePresent)
		{
			return 0;
		}
		return FirstAvailableDemiclone(magicite, SilverOvercapDemiclonePriority, isBlockedForFloor);
	}

	public static byte SelectBossDemiclone(uint dungeonId, ReadOnlySpan<byte> magicite, byte banId, bool anyDemicloneConfirmed, bool hasPending, bool friendlyDemiclonePresent, Func<byte, bool> isBlockedForFloor)
	{
		if (!IsEurekaOrthos(dungeonId) || banId == 6 || hasPending || friendlyDemiclonePresent)
		{
			return 0;
		}
		return FirstAvailableDemiclone(magicite, BossDemiclonePriority, isBlockedForFloor);
	}

	public static byte SelectSilverOvercapDemiclone(uint dungeonId, ReadOnlySpan<byte> magicite, byte banId, int occupiedStoneSlots, bool anyDemicloneConfirmed, bool friendlyDemiclonePresent, bool forbiddenStatus, Func<byte, bool> isBlockedForFloor)
	{
		if (!IsEurekaOrthos(dungeonId) || banId == 6 || occupiedStoneSlots < 3 || anyDemicloneConfirmed || friendlyDemiclonePresent || forbiddenStatus)
		{
			return 0;
		}
		return FirstAvailableDemiclone(magicite, SilverOvercapDemiclonePriority, isBlockedForFloor);
	}

	private static byte FirstAvailableDemiclone(ReadOnlySpan<byte> magicite, byte[] priority, Func<byte, bool> isBlockedForFloor)
	{
		for (int i = 0; i < priority.Length; i++)
		{
			byte typeId = priority[i];
			bool stocked = false;
			for (int j = 0; j < magicite.Length; j++)
			{
				if (magicite[j] == typeId)
				{
					stocked = true;
					break;
				}
			}
			if (stocked && !isBlockedForFloor(typeId))
			{
				return typeId;
			}
		}
		return 0;
	}

	public static bool AllowsAutomaticBossBuffs(uint dungeonId)
	{
		// U 宫的 Boss 补槽仍由槽位白名单（2/3）与亚灵体专用策略兜底。
		return true;
	}

	public static bool SuppressesLegacyHoardEvent(uint dungeonId, string? eventType)
	{
		return SuppressesLegacyHoardEvent(dungeonId, eventType, null);
	}

	public static bool SuppressesLegacyHoardEvent(uint dungeonId, string? eventType, FarmingMode? mode)
	{
		if (mode == FarmingMode.Hoard)
		{
			return false;
		}
		return IsEurekaOrthos(dungeonId) && (eventType == "hoard-acquired" || eventType == "hoard-abandoned");
	}
}
