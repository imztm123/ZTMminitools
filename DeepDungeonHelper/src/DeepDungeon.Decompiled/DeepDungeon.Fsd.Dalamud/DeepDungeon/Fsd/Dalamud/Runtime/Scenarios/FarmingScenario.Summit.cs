#nullable enable
using System;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Scenarios;

internal sealed partial class FarmingScenario
{
    private long _nextSummitRead, _nextSummitDiagnostic;

    private bool UpdateSummitPayment(RunContext ctx,SummitReceipt pending)
    {
        var owner=CreatedSaveProof.Current();
        bool valid=_entered && !ctx.AttemptAborted && !ctx.DutyFailureObserved &&
            ctx.DutyCompletionObserved && ctx.TerminalRoomObserved && ctx.TerminalRewardsRequired &&
            !ctx.TerminalRewardVerified && !ctx.TerminalReviewRequested && !ctx.TerminalStayRequested &&
            pending.Dungeon==session.Plan.DungeonId && _entryFloor+9==pending.Floor &&
            (session.Owner==default || pending.SameOwner(session.Owner));
        if (ctx.Duty.IsInDuty)
        {
            if (valid && ctx.CanExitForSettlement) return true;
            return RejectSummitPayment(ctx,pending,"invalid-before-exit");
        }

        long now=Environment.TickCount64;
        if (valid && now<_nextSummitRead) return false;
        _nextSummitRead=now+150;
        var total=DeepDungeonLootTracker.LoadedRewardCount(pending.Item);
        var slots=DeepDungeonLootTracker.PersonalBagCount(pending.Item);
        var state=pending.Settle(now,owner,valid,total,slots);
        if (state!=SummitPayment.Waiting || now>=_nextSummitDiagnostic)
        {
            _nextSummitDiagnostic=now+5000;
            ctx.RecordDiagnostic?.Invoke("terminal-reward-settlement",new {
                pending.Dungeon,pending.Floor,pending.Item,pending.ObjectBase,pending.Before,
                aggregate=total,bag=slots,delta=slots-pending.Before,state=state.ToString(),
                evidence=pending.Evidence.ToString(),sameOwner=pending.SameOwner(owner) });
        }
        if (state==SummitPayment.Waiting)
        {
            ctx.StatusLine=L10n.Text("退本后正在核对本轮登顶奖励增量，未确认前不会清档。",
                "Checking the summit reward increase after exit. Save cleanup is on hold.");
            return false;
        }
        if (state!=SummitPayment.Received)
            return RejectSummitPayment(ctx,pending,state.ToString());

        ctx.TerminalRewardVerified=true;
        ctx.TerminalRewardsRequired=false;
        ctx.PendingSummit=null;
        Service.Log.Info($"[ResultRoom] Dungeon {pending.Dungeon} item {pending.Item} confirmed after exit: {pending.Before} -> {slots}.");
        return true;
    }

    private bool RejectSummitPayment(RunContext ctx,SummitReceipt pending,string reason)
    {
        ctx.StatusIsError=_aborted=_complete=true;
        ctx.StatusLine=L10n.Text($"未能核验本次登顶奖励（物品 {pending.Item}），已停止并保留存档，不会重开。",
            $"Summit reward {pending.Item} could not be verified. Stopped without resetting the save or restarting.");
        ctx.RecordDiagnostic?.Invoke("terminal-reward-unverified",new {
            pending.Dungeon,pending.Floor,pending.Item,pending.Before,reason,afterExit=!ctx.Duty.IsInDuty });
        return false;
    }
}
