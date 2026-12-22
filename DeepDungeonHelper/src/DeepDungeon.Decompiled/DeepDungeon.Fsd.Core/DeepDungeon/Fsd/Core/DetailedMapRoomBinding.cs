namespace DeepDungeon.Fsd.Core;

public sealed class DetailedMapRoomBinding
{
	public int RoomIndex { get; init; }

	public uint ConnectionFlags { get; init; }

	public RawWorldPosition RoomCenter { get; init; }
}
