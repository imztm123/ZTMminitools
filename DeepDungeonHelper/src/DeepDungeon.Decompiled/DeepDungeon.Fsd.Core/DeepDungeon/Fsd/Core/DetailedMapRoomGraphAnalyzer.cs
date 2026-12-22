using System;
using System.Collections.Generic;

namespace DeepDungeon.Fsd.Core;

public static class DetailedMapRoomGraphAnalyzer
{
	public static DetailedMapRoomGraphPresentation Analyze(DetailedMapCatalogRoom room)
	{
		ArgumentNullException.ThrowIfNull(room, "room");
		ArgumentNullException.ThrowIfNull(room.Candidates, "room.Candidates");
		int num = room.Candidates.Length;
		if (num == 0)
		{
			return Create(DetailedMapRoomGraphPresentationState.NoPositions, Array.Empty<DetailedMapRoomObservedEdge>(), Array.Empty<RawWorldPosition>());
		}
		bool flag = false;
		int[] array = new int[num];
		int[] array2 = new int[num];
		Array.Fill(array2, -1);
		List<DetailedMapRoomObservedEdge> list = new List<DetailedMapRoomObservedEdge>(num);
		for (int i = 0; i < num; i++)
		{
			DetailedMapCatalogCandidate detailedMapCatalogCandidate = room.Candidates[i] ?? throw new ArgumentException("Room contains a null candidate.", "room");
			for (int j = 0; j < i; j++)
			{
				if (RawWorldPosition.CanonicallyEquals(room.Candidates[j].Position, detailedMapCatalogCandidate.Position))
				{
					flag = true;
				}
			}
			DetailedMapCatalogSuccessor successor = detailedMapCatalogCandidate.Successor;
			if (successor == null)
			{
				flag = true;
			}
			else if (successor.State == DetailedMapSuccessorState.Conflict)
			{
				flag = true;
			}
			else
			{
				if (successor.State != DetailedMapSuccessorState.ObservedUnique)
				{
					continue;
				}
				if (!successor.Target.HasValue)
				{
					flag = true;
					continue;
				}
				int num2 = DetailedMapRoomCandidatePlanner.FindUniqueCandidate(room.Candidates, successor.Target.Value);
				if (num2 < 0)
				{
					flag = true;
					continue;
				}
				list.Add(new DetailedMapRoomObservedEdge(detailedMapCatalogCandidate.Position, successor.Target.Value));
				array2[i] = num2;
				array[num2]++;
				if (i == num2 || array[num2] > 1)
				{
					flag = true;
				}
			}
		}
		if (HasCycle(array2))
		{
			flag = true;
		}
		if (flag)
		{
			return Create(DetailedMapRoomGraphPresentationState.Conflict, list.ToArray(), Array.Empty<RawWorldPosition>());
		}
		if (list.Count == 0)
		{
			return Create(DetailedMapRoomGraphPresentationState.Candidate, Array.Empty<DetailedMapRoomObservedEdge>(), Array.Empty<RawWorldPosition>());
		}
		if (list.Count != num - 1)
		{
			return Create(DetailedMapRoomGraphPresentationState.Partial, list.ToArray(), Array.Empty<RawWorldPosition>());
		}
		int num3 = -1;
		int num4 = -1;
		for (int k = 0; k < num; k++)
		{
			bool flag2 = array[k] == 0 && array2[k] >= 0;
			bool flag3 = array[k] == 1 && array2[k] < 0;
			bool flag4 = array[k] == 1 && array2[k] >= 0;
			if (flag2)
			{
				if (num3 >= 0)
				{
					return Create(DetailedMapRoomGraphPresentationState.Partial, list.ToArray(), Array.Empty<RawWorldPosition>());
				}
				num3 = k;
			}
			else if (flag3)
			{
				if (num4 >= 0)
				{
					return Create(DetailedMapRoomGraphPresentationState.Partial, list.ToArray(), Array.Empty<RawWorldPosition>());
				}
				num4 = k;
			}
			else if (!flag4)
			{
				return Create(DetailedMapRoomGraphPresentationState.Partial, list.ToArray(), Array.Empty<RawWorldPosition>());
			}
		}
		if (num3 < 0 || num4 < 0)
		{
			return Create(DetailedMapRoomGraphPresentationState.Partial, list.ToArray(), Array.Empty<RawWorldPosition>());
		}
		RawWorldPosition[] array3 = new RawWorldPosition[num];
		int num5 = num3;
		for (int l = 0; l < num; l++)
		{
			if (num5 < 0)
			{
				return Create(DetailedMapRoomGraphPresentationState.Partial, list.ToArray(), Array.Empty<RawWorldPosition>());
			}
			array3[l] = room.Candidates[num5].Position;
			num5 = array2[num5];
		}
		if (num5 >= 0 || !RawWorldPosition.CanonicallyEquals(in array3[^1], room.Candidates[num4].Position))
		{
			return Create(DetailedMapRoomGraphPresentationState.Partial, list.ToArray(), Array.Empty<RawWorldPosition>());
		}
		return Create(DetailedMapRoomGraphPresentationState.Complete, list.ToArray(), array3);
	}

	private static bool HasCycle(IReadOnlyList<int> outgoing)
	{
		byte[] array = new byte[outgoing.Count];
		for (int i = 0; i < outgoing.Count; i++)
		{
			int num = i;
			while (num >= 0 && array[num] == 0)
			{
				array[num] = 1;
				num = outgoing[num];
			}
			if (num >= 0 && array[num] == 1)
			{
				return true;
			}
			num = i;
			while (num >= 0 && array[num] == 1)
			{
				array[num] = 2;
				num = outgoing[num];
			}
		}
		return false;
	}

	private static DetailedMapRoomGraphPresentation Create(DetailedMapRoomGraphPresentationState state, DetailedMapRoomObservedEdge[] edges, RawWorldPosition[] order)
	{
		return new DetailedMapRoomGraphPresentation
		{
			State = state,
			ObservedEdges = edges,
			CompleteChainOrder = order
		};
	}
}
