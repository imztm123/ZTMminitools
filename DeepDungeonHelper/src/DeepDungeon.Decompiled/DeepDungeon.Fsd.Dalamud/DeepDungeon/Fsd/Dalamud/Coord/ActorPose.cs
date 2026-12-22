using System.Numerics;

namespace DeepDungeon.Fsd.Dalamud.Coord;

public readonly record struct ActorPose(Vector3 Feet, float Facing, float Speed, PoseMotion Motion, ushort[]? Statuses, bool Dead, bool InCombat)
{
	internal bool NativeOwned => Motion != PoseMotion.Ordinary;

	internal static ActorPose Ordinary(Vector3 feet, bool dead, bool inCombat)
	{
		return new ActorPose(feet, 0f, 0f, PoseMotion.Ordinary, null, dead, inCombat);
	}
}
