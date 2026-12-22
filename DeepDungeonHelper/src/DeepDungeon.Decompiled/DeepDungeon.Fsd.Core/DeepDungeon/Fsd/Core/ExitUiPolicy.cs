namespace DeepDungeon.Fsd.Core;

public static class ExitUiPolicy
{
	public static ExitAction Decide(in ExitFacts facts, bool returnToEntrance)
	{
		if (facts.Transitioning)
		{
			return ExitAction.Wait;
		}
		if (!facts.InDuty && (!returnToEntrance || facts.AtEntrance))
		{
			return ExitAction.Complete;
		}
		ExitUiKind ui = facts.Ui;
		if (ui == ExitUiKind.Incomplete || ui == ExitUiKind.Unknown)
		{
			return ExitAction.Wait;
		}
		if (facts.Ui == ExitUiKind.Result)
		{
			return ExitAction.LeaveResult;
		}
		if (facts.InDuty)
		{
			if (facts.InCombat)
			{
				return ExitAction.Wait;
			}
			return facts.Ui switch
			{
				ExitUiKind.DutyConfirmation => ExitAction.ConfirmDutyExit, 
				ExitUiKind.None => (!facts.DutyExitPresent) ? ExitAction.RequestDutyExit : ExitAction.ApproachDutyExit, 
				_ => ExitAction.Wait, 
			};
		}
		if (!facts.RestExitPresent)
		{
			return ExitAction.Wait;
		}
		return facts.Ui switch
		{
			ExitUiKind.RestConfirmation => ExitAction.ConfirmRestExit, 
			ExitUiKind.None => ExitAction.ApproachRestExit, 
			_ => ExitAction.Wait, 
		};
	}
}
