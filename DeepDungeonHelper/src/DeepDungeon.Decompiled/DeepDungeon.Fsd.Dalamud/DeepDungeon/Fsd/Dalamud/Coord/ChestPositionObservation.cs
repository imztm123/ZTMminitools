// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-22.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System.Numerics;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Runtime.Navigation;

namespace DeepDungeon.Fsd.Dalamud.Coord;

internal readonly record struct ChestPositionObservation(bool Available, bool WaitingForReply, bool InRange, bool SightBlocked, ulong GameObjectId, Vector3 Position, NavigationRange Range = default(NavigationRange), CombatSight NormalSight = CombatSight.Unknown, CombatSight OffsetSight = CombatSight.Unknown, bool HasYOffset = false);
