using System;

namespace DeepDungeon.Fsd.Core;

public sealed class HoardYieldCandidate
{
	public RawWorldPosition Position { get; init; }

	public int FloorsetHoardCount { get; init; }

	public int EligibleExposureCount { get; init; }

	public double FloorsetPosteriorWeight { get; init; }

	public HoardYieldCandidateFloor[] Floors { get; init; } = Array.Empty<HoardYieldCandidateFloor>();
}
