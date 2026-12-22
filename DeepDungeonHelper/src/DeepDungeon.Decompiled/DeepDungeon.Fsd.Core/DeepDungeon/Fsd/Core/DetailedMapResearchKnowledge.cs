namespace DeepDungeon.Fsd.Core;

public static class DetailedMapResearchKnowledge
{
	public static DetailedMapHoardPredecessorKnowledge ResolveHoardPredecessor(DetailedMapCatalog? catalog, int layoutIndex, int roomIndex, in RawWorldPosition exactHoardPosition)
	{
		if (catalog == null || !catalog.TryGetRoom(layoutIndex, roomIndex, out DetailedMapCatalogRoom room))
		{
			return DetailedMapHoardPredecessorKnowledge.Unknown;
		}
		bool flag = false;
		for (int i = 0; i < room.Candidates.Length; i++)
		{
			if (RawWorldPosition.CanonicallyEquals(room.Candidates[i].Position, in exactHoardPosition))
			{
				flag = true;
				break;
			}
		}
		if (!flag)
		{
			return DetailedMapHoardPredecessorKnowledge.Unknown;
		}
		int num = 0;
		for (int j = 0; j < room.Candidates.Length; j++)
		{
			DetailedMapCatalogSuccessor successor = room.Candidates[j].Successor;
			if (successor.State != DetailedMapSuccessorState.ObservedUnique)
			{
				continue;
			}
			RawWorldPosition? target = successor.Target;
			if (target.HasValue && RawWorldPosition.CanonicallyEquals(target.GetValueOrDefault(), in exactHoardPosition))
			{
				num++;
				if (num > 1)
				{
					return DetailedMapHoardPredecessorKnowledge.Unknown;
				}
			}
		}
		if (num == 1)
		{
			return DetailedMapHoardPredecessorKnowledge.ObservedUniqueIncoming;
		}
		DetailedMapRoomGraphPresentation detailedMapRoomGraphPresentation = DetailedMapRoomGraphAnalyzer.Analyze(room);
		if (detailedMapRoomGraphPresentation.State != DetailedMapRoomGraphPresentationState.Complete || detailedMapRoomGraphPresentation.CompleteChainOrder.Length == 0 || !RawWorldPosition.CanonicallyEquals(in detailedMapRoomGraphPresentation.CompleteChainOrder[0], in exactHoardPosition))
		{
			return DetailedMapHoardPredecessorKnowledge.Unknown;
		}
		return DetailedMapHoardPredecessorKnowledge.CompleteChainRoot;
	}
}
