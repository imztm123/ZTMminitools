#nullable enable
// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-24.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;
using System.Collections.Generic;
using DeepDungeon.Fsd.Core;

namespace DeepDungeon.Fsd.Runtime;

internal sealed class FarmingSession(FarmingPlan plan, int ownedSlot = -1)
{
	public FarmingPlan Plan { get; private set; } = plan;
    internal int SacksReceived { get; private set; }
    internal int DirectedSets { get; private set; }
    internal int DirectedRounds { get; private set; }
    internal bool ReachedSacks => Plan.Target is { Quantity: >0 } t && SacksReceived>=t.Quantity;
    internal bool PlanConfirmed { get; private set; } = !plan.TeamMember;
    internal (ulong Actor,uint Job) Owner { get; private set; }

    internal bool CheckOwner((ulong Actor,uint Job) current)
    {
        if (current.Actor==0 || current.Job==0) return false;
        if (Owner==default) Owner=current;
        return current==Owner;
    }

    internal bool AcceptLeaderGoal(TargetHoard goal)
    {
        if (!Plan.TeamMember || Plan.Target==null || !goal.Valid(Plan.DungeonId)) return false;
        if (PlanConfirmed) return Plan.Target==goal;
        if (DirectedSets!=0 || OwnedSlot>=0) return false;
        int start=HoardBand.Find(Plan.DungeonId,goal.Item)!.FirstEntry;
        Plan=Plan with {Target=goal,StartFloor=start,TargetCycles=Math.Max(1,goal.Rounds),Infinite=goal.Rounds==0};
        NextFloor=start;
        PlanConfirmed=true;
        return true;
    }

    internal bool SelectEntrance(int floor)
    {
        if (OwnedSlot>=0 || Plan.TargetBand is not { } band || !PlanConfirmed ||
            (band.EntryMask & HoardBand.Bit(floor))==0) return false;
        NextFloor=floor;
        return true;
    }

    private TargetHoardMeter? _lastReceipt;
    internal bool Credit(int entry, TargetHoardMeter receipt)
    {
        if (_lastReceipt==receipt) return true;
        if (NextFloor!=entry || Plan.TargetBand is not { } band || !band.Collects(entry) ||
            receipt.Item!=band.Item || receipt.Delta is not int increase || increase>int.MaxValue-SacksReceived)
            return false;
        SacksReceived+=increase;
        _lastReceipt=receipt;
        return true;
    }

	public PreparedSaveBinding Source { get; private set; } = new PreparedSaveBinding(reusable: false, null, null, plan.MaxFloor, savedClimb: plan.IsSavedClimb);

	public bool BandedEnabled { get; private set; } = plan.BandedEnabled;

	public bool OpenGold { get; private set; } = plan.OpenGold;

	public bool OpenSilver { get; private set; } = plan.OpenSilver;

	public bool OpenBronze { get; private set; } = plan.OpenBronze;

	public int NextFloor { get; private set; } = plan.StartFloor;

	public int OwnedSlot { get; private set; } = ownedSlot;

	public int Failures { get; private set; }

	public int ConsecutiveFailures { get; private set; }

	public int Discoveries { get; private set; }

	// Hoard sets finish and delete their owned save before a new cycle starts.
    public Action<int, int, bool>? PauseHoard { get; set; }

    public bool TryPauseHoard(bool cycle, bool retry, int completed, int target, bool infinite)
    {
        if (Plan.Mode != FarmingMode.Hoard || PauseHoard == null || (Plan.Target==null && !cycle && !retry)
            || (!infinite && completed >= target)) return false;
        var callback = PauseHoard;
        PauseHoard = null;
        callback(completed, target, infinite);
        return true;
    }

    public Func<SaveSlotSnapshot, string?>? PersistPause { get; set; }

	public Func<string?>? ConfirmResume { get; private set; }

	public Action<string>? RejectResumeSource { get; private set; }

	public ulong? ResumeCharacter { get; private set; }

	private bool _attachCurrentSet;

	internal static FarmingSession FromSave(FarmingPlan plan, int slot, ulong character, bool inDuty)
	{
		if (!plan.ValidSavedClimb() || character == 0 || slot is < -1 or > 1)
			throw new ArgumentException("Invalid saved climb.");
		return new FarmingSession(plan, slot) { ResumeCharacter = character, _attachCurrentSet = inDuty };
	}

    internal bool SetSavedRepeat(int count,bool unlimited)
    {
        if (!Plan.ValidSavedClimb() || Plan.ClimbSeries || count<1 || ConfirmResume!=null) return false;
        var p=Plan with { ClimbSeries=unlimited || count>1, TargetCycles=count, Infinite=unlimited };
        if (!p.ValidSavedClimb()) return false;
        Plan=p;
        return true;
    }

    // No transfer of a borrowed slot, source binding, resume callback or deletion receipt.
    internal FarmingSession? NextClimb(int completed,bool credited,(ulong Actor,uint Job) current)
    {
        if (!Plan.ValidSeries() || !Plan.AnotherClimb || completed!=Plan.ClimbsDone+1 ||
            !credited || Owner==default || Owner!=current || current.Actor==0 || current.Job==0 ||
            (Plan.IsSavedClimb ? !Plan.ValidSavedClimb() || current.Actor!=ResumeCharacter : OwnedSlot!=-1))
            return null;
        var next=Plan with { SaveUse=SaveUse.Create,StartFloor=Plan.SummitRush ? FarmingPlan.SummitEntry(Plan.DungeonId):1,
            PreservedClimbSlot=Plan.IsSavedClimb ? OwnedSlot : Plan.PreservedClimbSlot,
            ClimbsDone=completed,BandedEnabled=BandedEnabled,OpenGold=OpenGold,OpenSilver=OpenSilver,OpenBronze=OpenBronze };
        return next.ValidSeries() ? new FarmingSession(next){ Owner=current } : null;
    }

	internal FarmingEntryDecision DecideEntry(in FarmingEntryFacts facts, uint dungeon)
	{
		if (!Plan.IsSavedClimb)
			return FarmingEntryPolicy.Decide(facts, dungeon, NextFloor, OwnedSlot);
		if (!facts.Ready || (facts.InDuty && facts.Floor <= 0))
			return new(FarmingEntryAction.Wait, L10n.Text("等待读取当前楼层。", "Waiting for the current floor."));
		if (!Plan.ValidSavedClimb() || !ResumeCharacter.HasValue || Plan.DungeonId != dungeon ||
			_attachCurrentSet != facts.InDuty || facts.InDuty && (facts.DungeonId != dungeon ||
				facts.Floor < NextFloor || facts.Floor >= NextFloor + 10 || NextFloor != Plan.StartFloor))
			return new(FarmingEntryAction.Conflict, L10n.Text("副本或层段已变更，接手登顶已停止，保留原档。", "Duty or set changed. Climb stopped. Save preserved."));
		return facts.InDuty
			? new(FarmingEntryAction.Attach, L10n.Text("接手当前层，继续登顶。", "Taking over the current floor and climbing to the summit."))
			: new(FarmingEntryAction.Enter, L10n.Text("正在核对登顶存档。", "Checking the climb save."));
	}

	internal bool AcceptClimbSlot(int slot)
	{
		if (!Plan.IsSavedClimb || slot is < 0 or > 1 || (OwnedSlot >= 0 && OwnedSlot != slot) ||
			Source.Pinned is not { } source || source.Index != slot || source.StartFloor != NextFloor)
			return false;
		OwnedSlot = slot;
		return true;
	}

	public void RestoreCheckpoint(SaveSlotSnapshot slot, int failures, ulong character, Func<string?> confirmResume, Action<string> rejectResumeSource)
	{
		NextFloor = slot.StartFloor;
		OwnedSlot = slot.Index;
		Failures = failures;
		ConsecutiveFailures = 0;
		Source.PinCheckpoint(slot);
		ConfirmResume = confirmResume;
		RejectResumeSource = rejectResumeSource;
		ResumeCharacter = character;
	}

	public void MarkResumed()
	{
		Source.ReleaseCheckpointPin();
		ConfirmResume = null;
		RejectResumeSource = null;
		if (!Plan.IsSavedClimb) ResumeCharacter = null;
	}

	public bool TrySetTargets(in FarmingTargets targets)
	{
		if (Plan.Target!=null || Plan.IsTeam || Plan.ClimbSeries || targets != FarmingTargetPolicy.Constrain(Plan.Mode, targets, Plan.AllowPalaceSilver))
		{
			return false;
		}
		BandedEnabled = targets.Hoard;
		OpenGold = targets.Gold;
		OpenSilver = targets.Silver;
		OpenBronze = targets.Bronze;
		return true;
	}

	public PreparedSaveBinding PrepareSource(int? verifyFloor = null)
	{
		Source.ConfigureForEntry(Plan.ReusesSave, Plan.SaveUse == SaveUse.Prepared ? null : verifyFloor ?? NextFloor,
			OwnedSlot >= 0 ? OwnedSlot : null, Plan.MaxFloor);
		return Source;
	}

	public bool BindCreatedSave(int slot)
	{
		if (Plan.IsSavedClimb || slot==Plan.PreservedClimbSlot) return false;
		OwnedSlot = slot;
		return slot >= 0;
	}

	public void ConfirmOwnedSaveDeleted()
	{
		if (Plan.IsSavedClimb) throw new InvalidOperationException("A player-owned climb save may not be deleted.");
		OwnedSlot = -1;
		int maxFloor = Plan.MaxFloor;
		Source = new PreparedSaveBinding(reusable: false, null, null, maxFloor);
	}

	public void CompleteAttempt(in FarmingSessionDecision decision, int discoveries)
	{
		_attachCurrentSet = false;
        AttachFloor=0;
		NextFloor = decision.NextFloor;
		Discoveries += discoveries;
		if (decision.RecoverFailure)
		{
			Failures++;
		}
	}

	public void CompleteAttempt(in FarmingAttemptResult result, in FarmingSessionDecision decision, int discoveries)
	{
		_attachCurrentSet = false;
        AttachFloor=0;
		NextFloor = decision.NextFloor;
		Discoveries += discoveries;
		if (Plan.Target!=null && decision.Error.Length==0)
        {
            DirectedSets++;
            if (decision.CountCycle) DirectedRounds++;
        }
		ConsecutiveFailures = FarmingSessionPolicy.AdvanceConsecutiveFailures(ConsecutiveFailures, in result);
		if (decision.RecoverFailure)
		{
			Failures++;
		}
	}
    internal bool NeedsPartyScan { get; private set; }
    internal int RequestedEntry { get; private set; }
    internal int AttachFloor { get; private set; }

    internal static FarmingSession FromPartySave(FarmingPlan plan,int requested,int slot,ulong character,uint job,bool inside)
    {
        if (!plan.IsTeam || !plan.ValidSavedClimb() || job==0 || !TeamPolicy.Ranged(job) ||
            (inside && (requested<plan.StartFloor || requested>=plan.StartFloor+10 || requested>=plan.MaxFloor)) ||
            (!inside && requested!=0 && requested!=plan.StartFloor))
            throw new ArgumentException("Invalid party climb.");
        var result=FromSave(plan,slot,character,inside);
        result.RequestedEntry=requested;
        result.AttachFloor=inside ? requested : 0;
        result.NeedsPartyScan=!inside;
        result.Owner=(character,job);
        return result;
    }

    internal bool SelectPartySave(int floor,IReadOnlyList<SaveSlotSnapshot> rows,out string error)
    {
        error=L10n.Text("接手存档不匹配。已保留存档。","Party save mismatch. Save kept.");
        if (!Plan.IsTeam || !Plan.ValidSavedClimb() || _attachCurrentSet ||
            !NeedsPartyScan && floor!=NextFloor || NeedsPartyScan && RequestedEntry!=0 && RequestedEntry!=floor)
            return false;
        var binding=PrepareSource(floor);
        if (!binding.Observe(rows,out var slot,out error)) return false;
        if (NeedsPartyScan)
        {
            Plan=Plan with { StartFloor=floor };
            NextFloor=floor;
            NeedsPartyScan=false;
        }
        if (!AcceptClimbSlot(slot.Index)) return false;
        binding.PinCheckpoint(slot);
        return true;
    }

}
