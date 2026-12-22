using System.Numerics;

namespace DeepDungeon.Fsd.Dalamud.Coord;

public readonly record struct DirectionalVerb(Vector2 Direction, Vector3? Target, float? Radius, Vector2? Force) : IClaimVerb
{
	public string Describe()
	{
		return $"walk({Direction.X:F2},{Direction.Y:F2})";
	}
}
