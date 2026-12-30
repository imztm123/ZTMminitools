using DeepDungeon.Fsd.Core;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Entry;

internal sealed class CompletedDutyExitGuard
{
    private long? clearSince;
    private long nextAttempt;
    private long nextLog;
    private int requests, confirmations, results;

    private long? started;
    private long? pausedAt;
    private int probes;

    internal void Pause(long now)
    {
        clearSince = null;
        if (started.HasValue) pausedAt ??= now;
    }

    // One deadline per completed boss, even if different unknown windows
    // alternate or a dispatch receipt is waiting for a UI change.
    internal bool Expired(long now)
    {
        started ??= now;
        if (pausedAt.HasValue)
        {
            started += System.Math.Max(0, now - pausedAt.Value);
            pausedAt = null;
        }
        return now - started.Value >= 30000;
    }

    internal bool ShouldRefresh(long now, ExitUiKind kind)
    {
        if (!started.HasValue || kind is not (ExitUiKind.Unknown or ExitUiKind.Incomplete) ||
            probes >= 2 || now - started.Value < (probes == 0 ? 3000 : 12000)) return false;
        probes++;
        return true;
    }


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
            Pause(now);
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
