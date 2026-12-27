using DeepDungeon.Fsd.Dalamud.Runtime.Helpers;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

internal readonly record struct EnemyChaseCandidateRank(int GraphHops, float DistanceSquared, ulong GameObjectId, AggroThreat Risk = AggroThreat.Normal);
