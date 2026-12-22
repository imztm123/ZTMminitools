namespace DeepDungeon.Fsd.Core;

public sealed class HoardYieldCandidateFloor
{
	public byte Floor { get; init; }

	public int ExactHoardCount { get; init; }

	public int EligibleExposureCount { get; init; }

	public double PosteriorWeight { get; init; }
}
