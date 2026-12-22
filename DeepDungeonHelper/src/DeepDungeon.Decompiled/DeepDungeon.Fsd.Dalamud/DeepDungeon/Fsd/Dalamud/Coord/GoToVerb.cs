using System.Numerics;
using MasterPlayer.MechanicRuntime;

namespace DeepDungeon.Fsd.Dalamud.Coord;

public readonly record struct GoToVerb(Vector3 Dest, float Radius) : IClaimVerb
{
	public NavigationPath? Path { get; init; } = null;

	internal ulong EncounterId { get; init; } = 0uL;

	public string Describe()
	{
		return $"goto({Dest.X:F1},{Dest.Z:F1}) r{Radius:F1}";
	}
}
