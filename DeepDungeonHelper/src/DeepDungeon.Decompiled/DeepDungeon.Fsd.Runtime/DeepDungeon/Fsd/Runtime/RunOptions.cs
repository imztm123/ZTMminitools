namespace DeepDungeon.Fsd.Runtime;

public sealed class RunOptions
{
	public bool OpenGold;

	public bool OpenSilver;

	public bool OpenBronze;

	public bool BandedEnabled = true;

	public bool HarvestChestsRequired;

	public bool DiscoveryOnly;

	public LeaveMode LeaveMode;

	public int LeaveAfterMinutes;

	public bool RequireValidatedAbandonPrompt;

	public RunOptions Copy()
	{
		return new RunOptions
		{
			OpenGold = OpenGold,
			OpenSilver = OpenSilver,
			OpenBronze = OpenBronze,
			BandedEnabled = BandedEnabled,
			HarvestChestsRequired = HarvestChestsRequired,
			DiscoveryOnly = DiscoveryOnly,
			LeaveMode = LeaveMode,
			LeaveAfterMinutes = LeaveAfterMinutes,
			RequireValidatedAbandonPrompt = RequireValidatedAbandonPrompt
		};
	}
}
