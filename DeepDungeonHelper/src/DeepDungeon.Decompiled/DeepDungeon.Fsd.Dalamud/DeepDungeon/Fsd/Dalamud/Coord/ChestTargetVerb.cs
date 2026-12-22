using System.Numerics;
using DeepDungeon.Fsd.Core;

namespace DeepDungeon.Fsd.Dalamud.Coord;

internal readonly record struct ChestTargetVerb(ulong TargetId, Vector3 Position, NavigationRange Range) : IClaimVerb
{
	public string Describe()
	{
		return $"chest({TargetId:X})";
	}
}
