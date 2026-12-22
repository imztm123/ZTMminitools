namespace DeepDungeon.Fsd.Core;

public sealed class FloorEvidenceSemanticEvent
{
	public uint MessageId { get; set; }

	public int RelativeMilliseconds { get; set; }

	public bool Accepted { get; set; }
}
