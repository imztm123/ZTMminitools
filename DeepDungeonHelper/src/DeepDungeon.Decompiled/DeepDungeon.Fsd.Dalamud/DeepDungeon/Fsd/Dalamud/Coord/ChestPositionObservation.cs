using System.Numerics;
using DeepDungeon.Fsd.Core;

namespace DeepDungeon.Fsd.Dalamud.Coord;

internal readonly record struct ChestPositionObservation(bool Available, bool WaitingForReply, bool InRange, bool SightBlocked, ulong GameObjectId, Vector3 Position, NavigationRange Range = default(NavigationRange));
