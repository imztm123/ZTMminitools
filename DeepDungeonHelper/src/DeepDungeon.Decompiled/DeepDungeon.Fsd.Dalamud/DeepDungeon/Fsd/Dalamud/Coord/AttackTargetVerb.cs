using System.Numerics;

namespace DeepDungeon.Fsd.Dalamud.Coord;

internal readonly record struct AttackTargetVerb(ulong TargetId, Vector3 Position) : IClaimVerb
{
	public string Describe()
	{
		return $"attack({TargetId:X})";
	}
}
