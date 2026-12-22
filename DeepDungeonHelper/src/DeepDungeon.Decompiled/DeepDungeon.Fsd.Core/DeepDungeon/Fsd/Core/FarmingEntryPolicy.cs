namespace DeepDungeon.Fsd.Core;

public static class FarmingEntryPolicy
{
	public static FarmingEntryDecision Decide(in FarmingEntryFacts facts, uint dungeonId, int entryFloor, int ownedSlot)
	{
		if (!facts.Ready || (facts.InDuty && facts.Floor <= 0))
		{
			return new FarmingEntryDecision(FarmingEntryAction.Wait, "等待过图、角色及副本资料。");
		}
		if (!facts.InDuty)
		{
			return new FarmingEntryDecision(FarmingEntryAction.Enter, "由入口确认来源并入场。");
		}
		if (facts.DungeonId != dungeonId || facts.Floor < entryFloor || facts.Floor >= entryFloor + 10)
		{
			return new FarmingEntryDecision(FarmingEntryAction.Conflict, "目前副本的地宫／层段与任务不符；保留副本与存档。");
		}
		if (ownedSlot < 0 || ownedSlot > 1)
		{
			return new FarmingEntryDecision(FarmingEntryAction.Conflict, "目前副本缺少已指定的来源槽位；保留副本与存档。");
		}
		return new FarmingEntryDecision(FarmingEntryAction.Attach, "接管目前副本。");
	}
}
