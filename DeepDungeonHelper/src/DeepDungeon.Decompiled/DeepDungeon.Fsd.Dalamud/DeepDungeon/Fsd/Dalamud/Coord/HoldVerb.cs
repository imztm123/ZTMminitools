namespace DeepDungeon.Fsd.Dalamud.Coord;

public readonly record struct HoldVerb(double? Until = null) : IClaimVerb
{
	public string Describe()
	{
		double? until = Until;
		if (until.HasValue)
		{
			double valueOrDefault = until.GetValueOrDefault();
			return $"hold(until {valueOrDefault:F2})";
		}
		return "hold";
	}
}
