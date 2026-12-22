namespace DeepDungeon.Fsd.Core;

public sealed class ActiveTrapPositionObservation
{
	public RawWorldPosition RawWorldPosition { get; set; }

	public int RoomIndex { get; set; }

	public RawWorldPosition? RoomCenter { get; set; }

	public ActiveTrapObservationSource Source { get; set; }

	public uint BaseId { get; set; }

	public ulong GameObjectId { get; set; }

	public int FirstSeenRelativeMilliseconds { get; set; }

	public int LastSeenRelativeMilliseconds { get; set; }

	public int ObservationCount { get; set; }
}
