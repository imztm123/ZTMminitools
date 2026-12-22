namespace DeepDungeon.Fsd.Core;

public sealed class HoardYieldFloorEstimate
{
	public byte Floor { get; init; }

	public int EligibleExposureCount { get; init; }

	public int HoardPositiveCount { get; init; }

	public double EstimatedHoardProbability { get; init; }
}
