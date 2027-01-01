#nullable enable
using System;
using System.Collections.Generic;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.GameState;
using DeepDungeon.Fsd.Dalamud.Runtime.Entry;
using DeepDungeon.Fsd.Runtime;

namespace DeepDungeon.Fsd.Dalamud.Runtime.Scenarios;

internal sealed partial class FarmingScenario
{
    private long _attachBegan;
    private bool BorrowedParty => session.Plan.IsSavedClimb && session.Plan.IsTeam;
    private TeamLobby? _climbLobby;
    private ClimbAgreement? _agreement;
    private IReadOnlyList<SaveSlotSnapshot>? _inspected;

    private void ResetClimbCheck()
    {
        _climbLobby?.Dispose();
        _climbLobby=null;
        _agreement=null;
        _inspected=null;
    }

    private bool CheckPartyOwner(RunContext ctx)
    {
        if (ctx.Duty.StateReadFailed || ctx.Duty.IsTransitioning || DutyState.IsClientTransitioning) return false;
        var current=CreatedSaveProof.Current();
        if (current.Actor==0 || current.Job==0) return false;
        if (!session.Plan.ValidSavedClimb() || session.ResumeCharacter!=current.Actor ||
            !session.CheckOwner(current) || !TeamPolicy.Ranged(current.Job))
            return RejectEntry(ctx,L10n.Text("角色、职业或接手凭据已变化，保留原档。",
                "Character, job or takeover identity changed. Save preserved."));
        return true;
    }

    // No NPC, slot selection, or entry command while attaching inside the instance.
    private bool AgreeInside(RunContext ctx)
    {
        if (!CheckPartyOwner(ctx)) return false;
        var facts=new FarmingEntryFacts(true,ctx.Duty.IsInDuty,ctx.Duty.DungeonId,ctx.Duty.Floor);
        if (ctx.Duty.Floor!=session.AttachFloor ||
            session.DecideEntry(facts,session.Plan.DungeonId).Action!=FarmingEntryAction.Attach ||
            ctx.DutyCompletionObserved || ctx.DutyFailureObserved || ctx.AttemptAborted)
            return RejectEntry(ctx,L10n.Text("接手期间副本或楼层已变化，请全队重新核对。保留原档。",
                "Duty or floor changed during takeover. Check the party again. Saves kept."));
        if (_attachBegan==0) _attachBegan=Environment.TickCount64;
        if (Environment.TickCount64-_attachBegan>180000)
            return RejectEntry(ctx,L10n.Text("原队接手确认超时，未改动存档。请全员重新接手。",
                "Party takeover timed out. Saves kept. Everyone should start takeover again."));
        if (!PartyPresence.Alive(session.Plan.MemberCount+1))
        {
            ResetClimbCheck();
            ctx.StatusLine=L10n.Text("等待全队存活并进入同一副本。","Waiting for the party to be alive in this duty.");
            return false;
        }
        _agreement??=new(session.Plan,session.AttachFloor,new(PartyClimbSlots.Bit(session.NextFloor),0));
        _climbLobby??=new TeamLobby(session.Plan,session.AttachFloor,ctx,"inside-climb",climb:_agreement);
        _climbLobby.MemberVerified();
        if (!_climbLobby.Update(ctx)) return false;
        if (_agreement.Agreed!=session.NextFloor || !TeamRoster.TryRead(session.Plan.Mode,
            session.Plan.FixedParty.Role,out var current,out _) || current.Key!=session.Plan.TeamRoster)
            return RejectEntry(ctx,L10n.Text("队伍接手核对失败，保留存档。","Party takeover check failed. Saves kept."));
        ResetClimbCheck();
        session.MarkResumed();
        BeginDuty(ctx,session.NextFloor);
        ctx.RecordDiagnostic?.Invoke("party-climb-attached",new {entry=_entryFloor,floor=ctx.Duty.Floor,rush=session.Plan.SummitRush});
        return true;
    }

    // All participants inspect their own lists and finish closing them.
    // A completed inspection is not a receipt for a new save.
    private bool InspectClimb(RunContext ctx)
    {
        if (!CheckPartyOwner(ctx)) return false;
        if (ctx.Duty.IsInDuty) return RejectEntry(ctx,L10n.Text("核档未完成已入场，停止并保留存档。",
            "Duty started before the save check. Stopped with saves preserved."));
        if (!_manualSaveOpener.InspectMember(ctx,_dungeon,session,MemberRead.Climb,
            session.NextFloor,session.NextFloor,out var rows)) return false;
        var choices=PartyClimbSlots.Choices(rows,session.Plan.MaxFloor,session.RequestedEntry,session.OwnedSlot);
        if (choices.Floors==0)
            return RejectEntry(ctx,L10n.Text("未找到符合条件的可进入存档，已停止。请核对槽位、层数和职业。",
                "No eligible save. Check your slot, floor and job. No changes made."));
        _inspected=rows;
        _agreement=new(session.Plan,0,choices);
        ctx.Entrance.RevalidateMember();
        ctx.RecordDiagnostic?.Invoke("party-climb-inspected",new { area=session.Plan.DungeonId,
            explicitSlot=session.OwnedSlot>=0,requested=session.RequestedEntry,ambiguous=choices.Ambiguous!=0 });
        return true;
    }

    private bool AgreeOutside(RunContext ctx)
    {
        if (!CheckPartyOwner(ctx)) return false;
        if (ctx.Duty.IsInDuty) return RejectEntry(ctx,L10n.Text("队伍核档前不可入场。已保留原档。","Premature duty entry. Save preserved."));
        if (_agreement==null || _inspected==null) { InspectClimb(ctx); return false; }
        _climbLobby??=new TeamLobby(session.Plan,session.RequestedEntry,ctx,"saved-climb",climb:_agreement);
        _climbLobby.MemberVerified();
        if (!_climbLobby.Update(ctx)) return false;
        if (!session.SelectPartySave(_agreement.Agreed,_inspected,out string error)) return RejectEntry(ctx,error);
        ctx.FarmingPlan=session.Plan;
        ctx.RecordDiagnostic?.Invoke("party-climb-agreed",new { entry=session.NextFloor,slot=session.OwnedSlot,
            member=session.Plan.TeamMember,rush=session.Plan.SummitRush });
        ResetClimbCheck();
        _memberPrepared=session.Plan.TeamMember;
        return true;
    }
}
