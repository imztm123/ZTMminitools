namespace DeepDungeon.Fsd.Core;

public static class EntryUiPolicy
{
	public static EntryDecision Decide(in EntryFacts facts, uint dungeonId, int floor, bool creating)
	{
		if (facts.Transitioning)
		{
			return Wait("等待过图或角色载入。");
		}
		if (facts.InDuty)
		{
			if (facts.Floor == 0)
			{
				return Wait("等待副本楼层资料。");
			}
			if (facts.DungeonId != dungeonId || facts.Floor != floor)
			{
				return Conflict("实际入场地宫／楼层与目标不符。");
			}
			if (!facts.SourceSelected)
			{
				return Conflict("已入场，但无法确认实际来源存档。");
			}
			return new EntryDecision(EntryAction.Complete, "已确认副本、楼层与入场来源。");
		}
		EntryUiKind ui = facts.Ui;
		if (ui == EntryUiKind.Incomplete || ui == EntryUiKind.Unknown)
		{
			return Wait("目前视窗内容未知或尚未完整载入；不操作。");
		}
		if (facts.QueuePending && !facts.QueueMatches)
		{
			return Wait("目前任务申请与入场目标不符；不操作。");
		}
		if (facts.Ui == EntryUiKind.DutyConfirmation)
		{
			if (!facts.SourceSelected)
			{
				return Wait("任务已就绪，但来源存档尚未确认。");
			}
			if (!facts.QueueMatches)
			{
				return Wait("任务确认尚未与目标地宫／楼层匹配。");
			}
			return new EntryDecision(EntryAction.Commence, "确认符合目标的任务入场。");
		}
		if (facts.QueuePending)
		{
			return Wait("等待已提交的入场申请。");
		}
		if (facts.Ui == EntryUiKind.None)
		{
			return new EntryDecision(EntryAction.InteractNpc, "寻找入口 NPC。");
		}
		if (facts.Ui == EntryUiKind.EntranceMenu)
		{
			return new EntryDecision(EntryAction.OpenSaves, "开启读取存档列表。");
		}
		if (facts.Ui == EntryUiKind.ReadSaves)
		{
			return new EntryDecision(EntryAction.SelectSave, "核对来源后选槽。");
		}
		if (!facts.SourceSelected)
		{
			return Wait("此入场对话缺少可确认的来源；不操作。");
		}
		if (!creating)
		{
			return Conflict("既有存档入场出现新建存档对话。");
		}
		switch (facts.Ui)
		{
		case EntryUiKind.PartyChoice:
			return new EntryDecision(EntryAction.SelectFixedParty, "选择固定队伍。");
		case EntryUiKind.FixedPartyConfirmation:
			return new EntryDecision(EntryAction.Confirm, "确认固定队伍入场。");
		case EntryUiKind.SoloExplanation:
			if (facts.SoloParty)
			{
				return new EntryDecision(EntryAction.AdvanceExplanation, "继续已知单人入场说明。");
			}
			break;
		case EntryUiKind.SoloConfirmation:
			if (facts.SoloParty)
			{
				return new EntryDecision(EntryAction.Confirm, "确认单人入场。");
			}
			break;
		case EntryUiKind.FloorChoice:
			return new EntryDecision(EntryAction.SelectFloor, "选择完整匹配的起始层。");
		}
		return Wait("视窗与队伍／入场目标不符；不操作。");
	}

	private static EntryDecision Wait(string reason)
	{
		return new EntryDecision(EntryAction.Wait, reason);
	}

	private static EntryDecision Conflict(string reason)
	{
		return new EntryDecision(EntryAction.Conflict, reason);
	}
}
