#nullable enable
using System.Collections.Generic;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;
using DeepDungeon.Fsd.Runtime;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Scenarios;

internal sealed partial class FarmingScenario
{
    private bool VerifyNewClimb => Session.Plan.FreshSeries;
    private bool RequireCreatedProof => SaveEventCompat.Strict || Directed || VerifyNewClimb;
    private bool _climbSettled;

    private bool CheckSeries(RunContext ctx)
    {
        var plan=Session.Plan;
        if (!plan.ClimbSeries) return true;
        if (ctx.Duty.IsTransitioning || ctx.Duty.StateReadFailed || DutyState.IsClientTransitioning) return false;
        var owner=CreatedSaveProof.Current();
        if (owner.Actor==0 || owner.Job==0) return false;
        if (!plan.ValidSeries() || !Session.CheckOwner(owner) ||
            (Session.ResumeCharacter.HasValue && Session.ResumeCharacter!=owner.Actor) ||
            (!plan.IsTeam && Service.PartyList.Length>1))
            return RejectEntry(ctx,L10n.Text("连续登顶的角色、职业或队伍已变更。已保留存档。",
                "Character, job or party changed. Stopped with saves kept."));
        return true;
    }

    internal static bool CanSettleClimb(FarmingPlan p,int start,bool cleared,bool failed,bool aborted,bool reward) =>
        p.ValidSeries() && start==p.TerminalEntryFloor && cleared && !failed && !aborted && reward;

    // The lobby can only report that the others settled. Each client still
    // requires its own reward, initial empty row, sibling and current identity.
    private bool SettleClimb(RunContext ctx)
    {
        if (!CanSettleClimb(Session.Plan,_entryFloor,ctx.DutyCompletionObserved,ctx.DutyFailureObserved,
            ctx.AttemptAborted || _aborted,ctx.TerminalRewardVerified) || ctx.Duty.IsInDuty ||
            Session.Owner!=CreatedSaveProof.Current())
            return RejectEntry(ctx,L10n.Text("本轮登顶奖励或角色未核验，已停止并保留存档。",
                "Summit reward or character unverified. Stopped with saves kept."));
        if (_climbSettled) return true;
        var plan=Session.Plan;
        if (plan.FreshSeries && plan.AnotherClimb &&
            CreatedSaveProof.Get(Session)?.PermitSummit(Session,true)!=true)
            return RejectEntry(ctx,L10n.Text("无法确认本轮新建存档，已保留存档。","New save not verified. All saves kept."));
        if (plan.IsTeam)
        {
            _receipts??=new TeamLobby(plan,_entryFloor,ctx,"climb-receipts",summit:true);
            _receipts.MemberVerified();
            if (!_receipts.Update(ctx)) return false;
            _receipts.Dispose();
            _receipts=null;
        }
        _climbSettled=true;
        ctx.RecordDiagnostic?.Invoke("climb-reward-agreed",new {plan.DungeonId, plan.ClimbsDone,
            plan.Infinite,plan.TargetCycles,plan.IsSavedClimb,plan.AnotherClimb,plan.IsTeam});
        return true;
    }

    private bool CanConfirmClimbReset()
    {
        var p=Session.Plan;
        if (!_climbSettled || !p.FreshSeries || !p.AnotherClimb || !p.ValidSeries() ||
            Session.Owner!=CreatedSaveProof.Current() || Session.PersistPause!=null ||
            _context is not {TerminalRewardVerified:true, DutyCompletionObserved:true,
                DutyFailureObserved:false,AttemptAborted:false} ctx || ctx.Token.IsCancellationRequested ||
            ctx.Duty.IsInDuty || ctx.Duty.IsTransitioning || ctx.Duty.StateReadFailed) return false;
        return p.IsTeam ? TeamRoster.TryRead(p.Mode,p.FixedParty.Role,out var party,out _) &&
            party.Key==p.TeamRoster && party.Count==p.MemberCount && party.Index==p.MemberIndex :
            Service.PartyList.Length<=1;
    }

    internal static bool CompletedClimbRow(FarmingPlan p,IReadOnlyList<SaveSlotSnapshot> rows,int slot,int entry)
    {
        if (!p.FreshSeries || !p.AnotherClimb || !p.ValidSeries() || entry!=p.TerminalEntryFloor ||
            slot is <0 or >1 || slot==p.PreservedClimbSlot || !MemberSaveCheck.ValidRows(rows)) return false;
        var row=rows[slot];
        return !row.Empty && row.StartFloor==p.MaxFloor && (row.CompletedSelectable || row.Enterable)
            && !string.IsNullOrWhiteSpace(row.RowFingerprint);
    }
}
