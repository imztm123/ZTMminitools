namespace DeepDungeon.Fsd.Core;

public sealed class SightResearchDecisionObservation
{
	public int PolicyVersion { get; set; } = 3;

	public SightResearchDecisionKind Kind { get; set; }

	public SightResearchRevealResource RevealResource { get; set; }

	public bool Eligible { get; set; }

	public string Reason { get; set; } = "exact-indicator-unresolved";

	public int DecisionRelativeMilliseconds { get; set; }

	public bool ActionAttempted { get; set; }

	public bool ActionDispatched { get; set; }

	public int? ActionRelativeMilliseconds { get; set; }

	public int SightStockBefore { get; set; }

	public int? SightStockAfter { get; set; }

	public int ResourceStockBefore { get; set; }

	public bool AuthoritativeRevealConfirmed { get; set; }

	public int? AuthoritativeRevealRelativeMilliseconds { get; set; }

	public bool JointScanComplete { get; set; }
}
