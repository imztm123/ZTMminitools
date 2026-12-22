using System;
using DeepDungeon.Fsd.Runtime;
using FFXIVClientStructs.FFXIV.Client.Game.InstanceContent;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Search;

internal static class DeepDungeonChestData
{
	private const byte BronzeChestType = 1;

	private const byte SilverChestType = 2;

	private const byte GoldChestType = 3;

	public unsafe static bool IsRoomRevealed(InstanceContentDeepDungeon* dd, int roomIndex)
	{
		if (dd == null || roomIndex < 0 || roomIndex >= dd->MapData.Length)
		{
			return false;
		}
		return (dd->MapData[roomIndex] & InstanceContentDeepDungeon.RoomFlags.Revealed) != 0;
	}

	public unsafe static bool RoomHasEnabledChest(InstanceContentDeepDungeon* dd, int roomIndex, RunOptions config)
	{
		if (dd == null || config == null)
		{
			return false;
		}
		Span<InstanceContentDeepDungeon.DeepDungeonChestInfo> chests = dd->Chests;
		for (int i = 0; i < chests.Length; i++)
		{
			InstanceContentDeepDungeon.DeepDungeonChestInfo deepDungeonChestInfo = chests[i];
			if (deepDungeonChestInfo.RoomIndex == roomIndex && IsEnabledChestType(deepDungeonChestInfo.ChestType, config))
			{
				return true;
			}
		}
		return false;
	}

	public unsafe static bool RoomHasKnownChestEntry(InstanceContentDeepDungeon* dd, int roomIndex)
	{
		if (dd == null)
		{
			return false;
		}
		Span<InstanceContentDeepDungeon.DeepDungeonChestInfo> chests = dd->Chests;
		for (int i = 0; i < chests.Length; i++)
		{
			InstanceContentDeepDungeon.DeepDungeonChestInfo deepDungeonChestInfo = chests[i];
			if (deepDungeonChestInfo.RoomIndex == roomIndex && deepDungeonChestInfo.ChestType != 0)
			{
				return true;
			}
		}
		return false;
	}

	public static bool IsEnabledChestType(byte chestType, RunOptions config)
	{
		if (config == null)
		{
			return false;
		}
		return chestType switch
		{
			1 => config.OpenBronze, 
			2 => config.OpenSilver, 
			3 => config.OpenGold, 
			_ => false, 
		};
	}
}
