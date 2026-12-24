namespace DeepDungeon.Fsd.Core;

public static class FarmingSessionPolicy
{
	public static bool ReachedStopBoundary(FarmingPlan plan, in FarmingAttemptResult result)
	{
		if (plan.Mode == FarmingMode.DeepProgression)
		{
			int? stopAfterFloor = plan.StopAfterFloor;
			if (stopAfterFloor.HasValue)
			{
				int valueOrDefault = stopAfterFloor.GetValueOrDefault();
				if (result.DutyCompleted && !result.DutyFailed && !result.Aborted)
				{
					return result.EntryFloor + 9 >= valueOrDefault;
				}
			}
		}
		return false;
	}

	public static FarmingSessionDecision Decide(FarmingPlan plan, in FarmingAttemptResult result)
	{
		bool deleteOwnedSave = EurekaOrthosPolicy.AllowsSaveDeletion(plan.DungeonId) && plan.SaveUse == SaveUse.Create;
		if (plan.HoldOnFailure && (result.DutyFailed || result.Aborted))
		{
			return new FarmingSessionDecision(CountCycle: false, result.EntryFloor, DeleteOwnedSave: false, RecoverFailure: false, "诊断已停止；保留副本与存档，等待人工处理。");
		}
		if (result.Aborted)
		{
			return new FarmingSessionDecision(CountCycle: false, plan.StartFloor, deleteOwnedSave, RecoverFailure: false, "本次入本已中止，未计完成次数。");
		}
		if (result.DutyFailed)
		{
			if (plan.Mode != FarmingMode.DeepProgression)
			{
				return new FarmingSessionDecision(CountCycle: false, plan.StartFloor, deleteOwnedSave, RecoverFailure: false, "本次攻略失败，未计完成次数。");
			}
			return new FarmingSessionDecision(CountCycle: false, plan.StartFloor, DeleteOwnedSave: true, RecoverFailure: true, string.Empty);
		}
		if (plan.ReusesSave)
		{
			return new FarmingSessionDecision(result.HarvestCompleted, 0, DeleteOwnedSave: false, RecoverFailure: false, result.HarvestCompleted ? string.Empty : "采集未正常收尾，未计完成次数。");
		}
		if (!result.DutyCompleted)
		{
			return new FarmingSessionDecision(CountCycle: false, result.EntryFloor, DeleteOwnedSave: false, RecoverFailure: false, "未观测到通关或败北；保留存档，停止接续。");
		}
		if (plan.Mode == FarmingMode.DeepProgression)
		{
			int num = ((plan.DungeonId == 1) ? 191 : 91);
			if (result.EntryFloor < 1 || result.EntryFloor > num || result.EntryFloor % 10 != 1)
			{
				return new FarmingSessionDecision(CountCycle: false, result.EntryFloor, DeleteOwnedSave: false, RecoverFailure: false, "攻略起点无效，停止接续。");
			}
			if (result.EntryFloor < num)
			{
				return new FarmingSessionDecision(CountCycle: false, result.EntryFloor + 10, DeleteOwnedSave: false, RecoverFailure: false, string.Empty);
			}
			return new FarmingSessionDecision(CountCycle: true, plan.StartFloor, DeleteOwnedSave: true, RecoverFailure: false, string.Empty);
		}
		return new FarmingSessionDecision(CountCycle: true, plan.StartFloor, deleteOwnedSave, RecoverFailure: false, string.Empty);
	}
}
