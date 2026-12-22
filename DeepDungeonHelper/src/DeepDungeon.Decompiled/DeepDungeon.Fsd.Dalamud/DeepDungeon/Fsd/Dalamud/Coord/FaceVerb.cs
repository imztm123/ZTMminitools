namespace DeepDungeon.Fsd.Dalamud.Coord;

public readonly record struct FaceVerb(float Heading) : IClaimVerb
{
	public string Describe()
	{
		return $"face({Heading:F2})";
	}
}
