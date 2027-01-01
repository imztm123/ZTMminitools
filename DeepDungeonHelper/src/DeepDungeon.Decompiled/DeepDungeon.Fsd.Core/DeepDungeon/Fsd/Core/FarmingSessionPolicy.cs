#nullable enable
// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-24.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
namespace DeepDungeon.Fsd.Core;

public static class FarmingSessionPolicy
{
	public const int MaxConsecutiveFailures = 3;

	public static bool ReachedStopBoundary(FarmingPlan plan, in FarmingAttemptResult result)
	{
		if (result.InactivityExpelled) return false;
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
		return Decide(plan, in result, consecutiveFailures: 0);
	}

	public static int AdvanceConsecutiveFailures(int consecutiveFailures, in FarmingAttemptResult result)
	{
		if (result.InactivityExpelled) return consecutiveFailures;
		if (result.DutyFailed)
		{
			return consecutiveFailures + 1;
		}
		if (result.DutyCompleted && !result.Aborted)
		{
			return 0;
		}
		return consecutiveFailures;
	}

	public static FarmingSessionDecision Decide(FarmingPlan plan, in FarmingAttemptResult result, int consecutiveFailures)
	{
		// An inactivity removal must outrank even a coincident failure/abort.
		if (result.InactivityExpelled)
			return new(false, result.EntryFloor, false, false, "因长时间无操作被系统强制退出，已停止探索并保留存档。");
		if (plan.Target!=null) return TargetHoard.Decide(plan,in result);
        if (plan.ClimbSeries && (!plan.ValidSeries() || result.Aborted || result.DutyFailed ||
            !result.DutyCompleted || result.EntryFloor<plan.StartFloor))
            return new(false,result.EntryFloor,false,false,"连续登顶未正常通关，已停止并保留存档。");
		if (plan.IsSavedClimb && (!plan.ValidSavedClimb() || !result.DutyCompleted || result.DutyFailed || result.Aborted || result.EntryFloor < plan.StartFloor))
		{
			return new(false, result.EntryFloor, false, false, "接手登顶未正常通关，已停止并保留原存档。");
		}
		if (plan.EmergencyTakeover)
		{
			string message = (result.DutyCompleted && !result.DutyFailed && !result.Aborted)
				? string.Empty
				: "紧急接手已停止；保留游戏内存档，未删除存档、未进入下一层。";
			return new FarmingSessionDecision(CountCycle: false, result.EntryFloor, DeleteOwnedSave: false, RecoverFailure: false, message);
		}
		if (plan.IsTeam && (result.DutyFailed || result.Aborted || !result.DutyCompleted))
			return new(false, result.EntryFloor, false, false, "组队探索未正常通关，停止并保留存档。");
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
			if (plan.Mode != FarmingMode.DeepProgression && plan.Mode != FarmingMode.SpeedLeveling && plan.Mode != FarmingMode.Hoard)
			{
				return new FarmingSessionDecision(CountCycle: false, plan.StartFloor, deleteOwnedSave, RecoverFailure: false, "本次攻略失败，未计完成次数。");
			}
			if (!plan.HoldOnFailure && consecutiveFailures + 1 >= MaxConsecutiveFailures)
			{
				return new FarmingSessionDecision(CountCycle: false, result.EntryFloor, DeleteOwnedSave: false, RecoverFailure: false, $"连续失败已达 {MaxConsecutiveFailures} 次，已触发熔断保护并自动停止；保留现场与存档，请检查装备、职业配置或日志后再继续。");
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
			return new FarmingSessionDecision(CountCycle: true, plan.StartFloor, DeleteOwnedSave: plan.ClimbSeries ? plan.FreshSeries && plan.AnotherClimb : !plan.IsTeam && !plan.IsSavedClimb, RecoverFailure: false, string.Empty);
		}
		if (plan.Mode == FarmingMode.SpeedLeveling)
		{
			return new FarmingSessionDecision(CountCycle: true, plan.StartFloor, DeleteOwnedSave: true, RecoverFailure: false, string.Empty);
		}
		return new FarmingSessionDecision(CountCycle: true, plan.StartFloor, deleteOwnedSave, RecoverFailure: false, string.Empty);
	}
}
