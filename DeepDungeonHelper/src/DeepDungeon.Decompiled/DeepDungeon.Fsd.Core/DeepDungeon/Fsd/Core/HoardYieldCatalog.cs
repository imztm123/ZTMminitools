using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace DeepDungeon.Fsd.Core;

public sealed class HoardYieldCatalog
{
	public const int CurrentSchemaVersion = 1;

	[JsonIgnore]
	private Dictionary<(int LayoutIndex, int RoomIndex), HoardYieldRoom>? _roomsByKey;

	public int SchemaVersion { get; init; } = 1;

	public string ScenarioKey { get; init; } = string.Empty;

	public uint TerritoryId { get; init; }

	public int[] Floors { get; init; } = Array.Empty<int>();

	public double FiniteCandidatePrior { get; init; }

	public double ExactFloorPriorStrength { get; init; }

	public HoardYieldFloorEstimate[] FloorEstimates { get; init; } = Array.Empty<HoardYieldFloorEstimate>();

	public HoardYieldRoom[] Rooms { get; init; } = Array.Empty<HoardYieldRoom>();

	public void WarmRoomLookup()
	{
		if (_roomsByKey == null)
		{
			_roomsByKey = Rooms.ToDictionary((HoardYieldRoom room) => (LayoutIndex: room.LayoutIndex, RoomIndex: room.RoomIndex), (HoardYieldRoom room) => room);
		}
	}

	public bool TryGetRoom(int layoutIndex, int roomIndex, out HoardYieldRoom room)
	{
		WarmRoomLookup();
		return _roomsByKey.TryGetValue((layoutIndex, roomIndex), out room);
	}
}
