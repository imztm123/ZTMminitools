using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace DeepDungeon.Fsd.Core;

public sealed class DetailedMapCatalog
{
	public const int CurrentSchemaVersion = 1;

	[JsonIgnore]
	private Dictionary<(int LayoutIndex, int RoomIndex), DetailedMapCatalogRoom>? _roomsByKey;

	public int SchemaVersion { get; init; } = 1;

	public string ScenarioKey { get; init; } = string.Empty;

	public string ReleaseId { get; init; } = string.Empty;

	public string ModelSha256 { get; init; } = string.Empty;

	public string? HoardYieldSha256 { get; init; }

	public string DisplayName { get; init; } = string.Empty;

	public uint TerritoryId { get; init; }

	public int[] Floors { get; init; } = Array.Empty<int>();

	public DetailedMapCatalogFloorSample[] FloorSamples { get; init; } = Array.Empty<DetailedMapCatalogFloorSample>();

	public DetailedMapCatalogRoom[] Rooms { get; init; } = Array.Empty<DetailedMapCatalogRoom>();

	public void WarmRoomLookup()
	{
		if (_roomsByKey == null)
		{
			_roomsByKey = Rooms.ToDictionary((DetailedMapCatalogRoom room) => (LayoutIndex: room.LayoutIndex, RoomIndex: room.RoomIndex), (DetailedMapCatalogRoom room) => room);
		}
	}

	public bool TryGetRoom(int layoutIndex, int roomIndex, out DetailedMapCatalogRoom room)
	{
		WarmRoomLookup();
		return _roomsByKey.TryGetValue((layoutIndex, roomIndex), out room);
	}

	public bool TryGetFloorIndex(byte floor, out int floorIndex)
	{
		for (int i = 0; i < Floors.Length; i++)
		{
			if (Floors[i] == floor)
			{
				floorIndex = i;
				return true;
			}
		}
		floorIndex = -1;
		return false;
	}
}
