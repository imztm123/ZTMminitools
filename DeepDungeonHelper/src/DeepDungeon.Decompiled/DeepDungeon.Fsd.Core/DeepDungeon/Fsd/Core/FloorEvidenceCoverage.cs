namespace DeepDungeon.Fsd.Core;

public sealed class FloorEvidenceCoverage
{
	public int CompletedObjectEvidenceScans { get; set; }

	public int FirstObjectEvidenceRelativeMilliseconds { get; set; }

	public int LastObjectEvidenceRelativeMilliseconds { get; set; }

	public bool ObjectEvidenceUnavailable { get; set; }
}
