using System.Numerics;

namespace DeepDungeon.Fsd.Dalamud.Coord;

public readonly record struct JumpVerb(Vector2 Direction, Vector3? Takeoff) : IClaimVerb
{
	public string Describe()
	{
		return $"jump({Direction.X:F2},{Direction.Y:F2})";
	}
}
