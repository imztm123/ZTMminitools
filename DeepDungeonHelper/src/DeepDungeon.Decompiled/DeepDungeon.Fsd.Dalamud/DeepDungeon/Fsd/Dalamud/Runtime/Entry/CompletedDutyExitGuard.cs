using DeepDungeon.Fsd.Core;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Entry;

internal sealed class CompletedDutyExitGuard
{
    private long? clearSince;
    private long nextAttempt;
    private long nextLog;
    private int requests, confirmations, results;

    internal void Pause() => clearSince = null;

    internal bool ShouldLog(long now)
    {
        if (now < nextLog) return false;
        nextLog = now + 5000;
        return true;
    }

    internal int Count(ExitAction action) => action switch
    {
        ExitAction.RequestDutyExit => requests,
        ExitAction.ConfirmDutyExit => confirmations,
        ExitAction.LeaveResult => results,
        _ => 0
    };

    internal string WaitReason(ExitFacts facts, ExitAction action, long now)
    {
        if (facts.Transitioning || facts.InCombat || !facts.InDuty)
        {
            Pause();
            return "等待脱战和副本状态稳定";
        }
        clearSince ??= now;
        if (now - clearSince.Value < 1500) return "等待通关状态稳定";
        if (action == ExitAction.Wait) return "等待可识别的退本窗口";
        if (Count(action) >= 3) return "退本重试已达上限，请手动退出副本";
        if (now < nextAttempt) return "等待退本响应";
        return "";
    }

    internal void Attempted(ExitAction action, long now)
    {
        switch (action)
        {
            case ExitAction.RequestDutyExit: requests++; break;
            case ExitAction.ConfirmDutyExit: confirmations++; break;
            case ExitAction.LeaveResult: results++; break;
            default: return;
        }
        nextAttempt = now + (action == ExitAction.RequestDutyExit ? 500 : 3000);
    }

    // The validated result window can appear after the initial exit confirmation.
    internal static bool AdvancesToResult(string pending, ExitAction action) =>
        pending == nameof(ExitAction.ConfirmDutyExit) && action == ExitAction.LeaveResult;
}
