using System.Numerics;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;

namespace DeepDungeon.Fsd.Dalamud.Coord;

internal readonly record struct FloorFacts(int Floor, int RoomIndex, Observation<int> RoomIndexObs, Vector3 PlayerPosition, ActorPose Pose, bool InCombat, bool PlayerDead, bool PassageOpen, FloorObjectEvidenceSnapshot? Evidence, Vector3? PassageDestination = null, Vector3? PassageRoomCenter = null, int PassageRoomIndex = -1, Vector3? PassageActorPosition = null);
