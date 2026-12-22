namespace DeepDungeon.Fsd.Runtime;

public sealed class FarmingPreferences
{
	public bool? BandedEnabled { get; set; }

	public bool OpenGold { get; set; }

	public bool OpenSilver { get; set; }

	public bool OpenBronze { get; set; }

	public int Cycles { get; set; } = 1;

	public bool Infinite { get; set; }
}
