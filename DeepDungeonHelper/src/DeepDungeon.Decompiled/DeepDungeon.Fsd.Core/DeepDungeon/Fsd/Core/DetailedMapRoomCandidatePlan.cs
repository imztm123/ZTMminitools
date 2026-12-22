using System.Collections.Generic;

namespace DeepDungeon.Fsd.Core;

public readonly record struct DetailedMapRoomCandidatePlan(IReadOnlyList<DetailedMapRoomCandidate> DirectCandidates, IReadOnlyList<DetailedMapRoomCandidate> OrdinaryCandidates, bool UsePalantirFallback);
