namespace DeepDungeon.Fsd.Dalamud.Runtime;

internal readonly record struct FloorWorkPolicy(bool SearchHoard, bool DiscoveryOnly, bool HarvestChests, bool OpenGold, bool OpenSilver, bool OpenBronze, bool AllowBandedOnHarvest = true, int MemberIndex = 0, int MemberCount = 0, bool TreasureLeader = false)
{
	internal bool ScoutForHoard(bool passageOpen, bool blindSearch, bool hasPoints) =>
		TreasureLeader && !passageOpen && blindSearch && !hasPoints;

	internal bool LeaderCanClear(bool acquired, bool passageOpen) =>
        TreasureLeader && acquired && !passageOpen;

    internal bool ClearFirst(bool passageOpen, bool quotaFailed) =>
		MemberCount > 1 && MemberIndex == 0 && !passageOpen && !quotaFailed;
}
