using System.Numerics;

namespace DeepDungeon.Fsd.Dalamud.Coord;

internal readonly record struct AttackTargetVerb(ulong TargetId, Vector3 Position, bool AllowUnaggroedRaise = false) : IClaimVerb
{
	internal bool IsProactivePull { get; init; }

	internal bool IsHoardBlocker { get; init; }

    public string Describe()
	{
		return $"attack({TargetId:X})";
	}
}
