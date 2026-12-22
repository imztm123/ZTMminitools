namespace DeepDungeon.Fsd.Core;

public sealed class FloorRoomBinding
{
	public int RoomIndex { get; set; }

	public uint ConnectionFlags { get; set; }

	public RawWorldPosition RoomCenter { get; set; }

	public string BindingSource { get; set; } = string.Empty;
}
