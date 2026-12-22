using System;
using System.Numerics;

namespace DeepDungeon.Fsd.Core;

public static class PassageNavigationPolicy
{
	public static int? RoutingRoom(bool usedActor, int passageRoom, int playerRoom)
	{
		if (passageRoom < 0 || (usedActor && playerRoom == passageRoom))
		{
			return null;
		}
		return passageRoom;
	}

	public static bool TryProjectActor(Vector3 actor, Vector3? meshPoint, out Vector3 destination)
	{
		destination = actor;
		if (meshPoint.HasValue)
		{
			Vector3 valueOrDefault = meshPoint.GetValueOrDefault();
			if (float.IsFinite(valueOrDefault.X) && float.IsFinite(valueOrDefault.Y) && float.IsFinite(valueOrDefault.Z) && !(Math.Abs(valueOrDefault.Y - actor.Y) > 4f) && !(Vector2.DistanceSquared(new Vector2(actor.X, actor.Z), new Vector2(valueOrDefault.X, valueOrDefault.Z)) > 0.0625f))
			{
				destination = valueOrDefault;
				return true;
			}
		}
		return false;
	}
}
