namespace DeepDungeon.Fsd.Core;

public sealed class FloorEvidenceEffectTransition
{
	public FloorEvidenceEffect Effect { get; set; }

	public int RelativeMilliseconds { get; set; }

	public bool Active { get; set; }

	public int Stock { get; set; }

	public string Source { get; set; } = string.Empty;
}
