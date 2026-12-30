using System;
using System.Collections.Generic;

namespace DeepDungeon.Fsd.Dalamud.GameState;

public sealed class DungeonData
{
	public uint DungeonId;

	public string Name = string.Empty;

	public uint AetheryteId;

    internal System.Numerics.Vector3 EntrancePosition;
    internal float EntranceFacing;

	public uint NpcBaseId;

	public ushort TerritoryIdOutside;

	public uint DutyDungeonId;

	public uint NpcDataId;

	public Dictionary<int, string> FloorsetNeedleByStartFloor = new Dictionary<int, string>();

	public Dictionary<uint, (int startFloor, int endFloor)> TerritoryFloorRanges = new Dictionary<uint, (int, int)>();

	public uint RecoveryPotionItemId;

	public string RecoveryPotionName = string.Empty;

	public uint PotsherdItemId;

	public uint[] HoardItemIds = Array.Empty<uint>();
}
