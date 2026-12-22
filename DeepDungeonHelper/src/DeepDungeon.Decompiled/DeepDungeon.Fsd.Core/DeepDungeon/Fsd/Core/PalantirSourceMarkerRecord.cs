namespace DeepDungeon.Fsd.Core;

public sealed class PalantirSourceMarkerRecord
{
	public string Id { get; init; } = string.Empty;

	public int Type { get; init; }

	public float X { get; init; }

	public float Y { get; init; }

	public float Z { get; init; }

	public int Confirmations { get; init; }

	public bool Local { get; init; }

	public bool Synced { get; init; }

	public string? QuarantineReason { get; init; }
}
