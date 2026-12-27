namespace DeepDungeon.Fsd.Dalamud.Runtime.Floor;

internal static class EnemyChaseTopologyRanking
{
	public static bool ShouldReplaceSticky(int currentGraphHops, int candidateGraphHops)
	{
		return candidateGraphHops < currentGraphHops;
	}

	public static bool IsBetter(in EnemyChaseCandidateRank candidate, in EnemyChaseCandidateRank incumbent)
	{
		if (candidate.Risk != incumbent.Risk)
			return candidate.Risk < incumbent.Risk;
		if (candidate.GraphHops != incumbent.GraphHops)
		{
			return candidate.GraphHops < incumbent.GraphHops;
		}
		int num = candidate.DistanceSquared.CompareTo(incumbent.DistanceSquared);
		if (num == 0)
		{
			return candidate.GameObjectId < incumbent.GameObjectId;
		}
		return num < 0;
	}
}
