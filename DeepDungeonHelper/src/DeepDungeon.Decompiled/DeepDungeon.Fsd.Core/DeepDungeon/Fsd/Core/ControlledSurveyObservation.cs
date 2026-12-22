using System;

namespace DeepDungeon.Fsd.Core;

public sealed class ControlledSurveyObservation
{
	public ControlledSurveyFloorRole FloorRole { get; set; }

	public byte[] ScheduledTargetFloors { get; set; } = Array.Empty<byte>();

	public ControlledPtSurveyTargetOutcome Outcome { get; set; }

	public ControlledPtSurveyItemAction CaptureItem { get; set; }

	public ControlledPtIntuitionResolutionSource IntuitionResolutionSource { get; set; }

	public int IntuitionResolutionElapsedMilliseconds { get; set; }

	public int IntuitionResolutionWindowMilliseconds { get; set; }

	public int? AuthoritativeRevealRelativeMilliseconds { get; set; }
}
