#nullable enable
// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-24.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;
using DeepDungeon.Fsd.Core;

namespace DeepDungeon.Fsd.Runtime;

internal sealed class FarmingSession(FarmingPlan plan, int ownedSlot = -1)
{
	public FarmingPlan Plan { get; } = plan;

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
        if (Plan.Mode != FarmingMode.Hoard || PauseHoard == null || (!cycle && !retry)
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
		if (Plan.IsTeam || targets != FarmingTargetPolicy.Constrain(Plan.Mode, targets, Plan.AllowPalaceSilver))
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
		if (Plan.IsSavedClimb) return false;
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
		NextFloor = decision.NextFloor;
		Discoveries += discoveries;
		ConsecutiveFailures = FarmingSessionPolicy.AdvanceConsecutiveFailures(ConsecutiveFailures, in result);
		if (decision.RecoverFailure)
		{
			Failures++;
		}
	}
}
