namespace DeepDungeon.Fsd.Core;

public sealed class FloorRoomVisit
{
	public int RoomIndex { get; set; }

	public int FirstSeenRelativeMilliseconds { get; set; }

	public int LastSeenRelativeMilliseconds { get; set; }
}
