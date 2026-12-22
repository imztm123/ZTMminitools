using System;
using System.Numerics;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;

namespace DeepDungeon.Fsd.Dalamud.Coord;

internal sealed class FloorObservation
{
	internal Sustained<int> RoomIndex { get; } = new Sustained<int>(-1);

	internal FloorFacts Assemble(int floor, int rawRoomIndex, DateTime now, Vector3 playerPosition, bool inCombat, bool playerDead, bool passageOpen, FloorObjectEvidenceSnapshot? evidence, Vector3? passageDestination = null, Vector3? passageRoomCenter = null, int passageRoomIndex = -1, Vector3? passageActorPosition = null)
	{
		RoomIndex.Sample(rawRoomIndex, now);
		return new FloorFacts(floor, RoomIndex.Current.Value, RoomIndex.Current, playerPosition, ActorPose.Ordinary(playerPosition, playerDead, inCombat), inCombat, playerDead, passageOpen, evidence, passageDestination, passageRoomCenter, passageRoomIndex, passageActorPosition);
	}
}
