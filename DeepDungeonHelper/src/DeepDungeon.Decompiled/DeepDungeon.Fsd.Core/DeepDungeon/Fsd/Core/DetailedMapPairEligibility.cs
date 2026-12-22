namespace DeepDungeon.Fsd.Core;

public sealed class DetailedMapPairEligibility
{
	public bool Eligible { get; init; }

	public bool JointScanComplete { get; init; }

	public string Reason { get; init; } = string.Empty;
}
