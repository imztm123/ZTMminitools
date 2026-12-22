using System;
using System.Collections.Generic;
using System.Linq;

namespace DeepDungeon.Fsd.Core;

public static class DetailedMapRoomCandidatePlanner
{
	public static DetailedMapRoomCandidatePlan BuildPriorityOrder(DetailedMapCatalog catalog, DetailedMapCatalogRoom? room, byte floor, IReadOnlyList<RawWorldPosition> observedSightTraps, int? probeDepthOverride = null)
	{
		ArgumentNullException.ThrowIfNull(catalog, "catalog");
		ArgumentNullException.ThrowIfNull(observedSightTraps, "observedSightTraps");
		if (!catalog.TryGetFloorIndex(floor, out var floorIndex))
		{
			throw new ArgumentOutOfRangeException("floor", floor, "The floor is outside the detailed-map catalog scope.");
		}
		if (room == null)
		{
			return new DetailedMapRoomCandidatePlan(Array.Empty<DetailedMapRoomCandidate>(), Array.Empty<DetailedMapRoomCandidate>(), UsePalantirFallback: true);
		}
		if (room.Candidates.All((DetailedMapCatalogCandidate candidate) => candidate.Successor.State == DetailedMapSuccessorState.Unknown && candidate.HoardCountsByFloor[floorIndex] == 0))
		{
			return new DetailedMapRoomCandidatePlan(Array.Empty<DetailedMapRoomCandidate>(), Array.Empty<DetailedMapRoomCandidate>(), UsePalantirFallback: true);
		}
		HashSet<int> hashSet = new HashSet<int>();
		for (int num = 0; num < observedSightTraps.Count; num++)
		{
			int num2 = FindUniqueCandidate(room.Candidates, observedSightTraps[num]);
			if (num2 < 0)
			{
				continue;
			}
			DetailedMapCatalogSuccessor successor = room.Candidates[num2].Successor;
			if (successor.State == DetailedMapSuccessorState.ObservedUnique && successor.Target.HasValue)
			{
				int num3 = FindUniqueCandidate(room.Candidates, successor.Target.Value);
				if (num3 >= 0)
				{
					hashSet.Add(num3);
				}
			}
		}
		DetailedMapRoomCandidate[] array = (from candidate in hashSet.Select(CreateCandidate)
			orderby candidate.HoardObservationCount descending, candidate.Position.X, candidate.Position.Y, candidate.Position.Z
			select candidate).ToArray();
		if (array.Length != 0)
		{
			return new DetailedMapRoomCandidatePlan(array, Array.Empty<DetailedMapRoomCandidate>(), UsePalantirFallback: false);
		}
		int count = probeDepthOverride ?? GetFixedProbeDepth(floor);
		DetailedMapRoomGraphPresentation detailedMapRoomGraphPresentation = DetailedMapRoomGraphAnalyzer.Analyze(room);
		DetailedMapRoomCandidate[] ordinaryCandidates;
		if (detailedMapRoomGraphPresentation.State == DetailedMapRoomGraphPresentationState.Complete)
		{
			ordinaryCandidates = detailedMapRoomGraphPresentation.CompleteChainOrder.Skip(1).Take(count).Select((RawWorldPosition position) =>
			{
				int candidateIndex = FindUniqueCandidate(room.Candidates, in position);
				return CreateCandidate(candidateIndex);
			})
				.ToArray();
		}
		else
		{
			if (!room.Candidates.Any((DetailedMapCatalogCandidate candidate) => candidate.HoardCountsByFloor[floorIndex] > 0))
			{
				return new DetailedMapRoomCandidatePlan(Array.Empty<DetailedMapRoomCandidate>(), Array.Empty<DetailedMapRoomCandidate>(), UsePalantirFallback: true);
			}
			ordinaryCandidates = (from candidate in Enumerable.Range(0, room.Candidates.Length).Select(CreateCandidate)
				orderby candidate.HoardObservationCount descending, candidate.Position.X, candidate.Position.Y, candidate.Position.Z
				select candidate).Take(count).ToArray();
		}
		return new DetailedMapRoomCandidatePlan(Array.Empty<DetailedMapRoomCandidate>(), ordinaryCandidates, UsePalantirFallback: false);
		DetailedMapRoomCandidate CreateCandidate(int candidateIndex)
		{
			DetailedMapCatalogCandidate detailedMapCatalogCandidate = room.Candidates[candidateIndex];
			return new DetailedMapRoomCandidate(detailedMapCatalogCandidate.Position, detailedMapCatalogCandidate.HoardCountsByFloor[floorIndex]);
		}
	}

	public static int GetFixedProbeDepth(byte floor)
	{
		switch (floor % 10)
		{
		case 1:
			return 1;
		case 2:
		case 3:
		case 4:
			return 2;
		case 5:
		case 6:
		case 7:
		case 8:
		case 9:
			return 3;
		default:
			throw new ArgumentOutOfRangeException("floor", floor, "The fixed detailed-map strategy does not apply to boss floors.");
		}
	}

	public static int FindUniqueCandidate(IReadOnlyList<DetailedMapCatalogCandidate> candidates, in RawWorldPosition position)
	{
		int num = -1;
		for (int i = 0; i < candidates.Count; i++)
		{
			if (RawWorldPosition.CanonicallyEquals(candidates[i].Position, in position))
			{
				if (num >= 0)
				{
					return -1;
				}
				num = i;
			}
		}
		return num;
	}
}
