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

	public PreparedSaveBinding Source { get; private set; } = new PreparedSaveBinding(reusable: false, null, null, plan.MaxFloor);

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
		ResumeCharacter = null;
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

	public PreparedSaveBinding PrepareSource()
	{
		Source.ConfigureForEntry(Plan.ReusesSave, (Plan.SaveUse == SaveUse.Prepared) ? ((int?)null) : new int?(NextFloor), (OwnedSlot >= 0) ? new int?(OwnedSlot) : ((int?)null), Plan.MaxFloor);
		return Source;
	}

	public bool BindCreatedSave(int slot)
	{
		OwnedSlot = slot;
		return slot >= 0;
	}

	public void ConfirmOwnedSaveDeleted()
	{
		OwnedSlot = -1;
		int maxFloor = Plan.MaxFloor;
		Source = new PreparedSaveBinding(reusable: false, null, null, maxFloor);
	}

	public void CompleteAttempt(in FarmingSessionDecision decision, int discoveries)
	{
		NextFloor = decision.NextFloor;
		Discoveries += discoveries;
		if (decision.RecoverFailure)
		{
			Failures++;
		}
	}

	public void CompleteAttempt(in FarmingAttemptResult result, in FarmingSessionDecision decision, int discoveries)
	{
		NextFloor = decision.NextFloor;
		Discoveries += discoveries;
		ConsecutiveFailures = FarmingSessionPolicy.AdvanceConsecutiveFailures(ConsecutiveFailures, in result);
		if (decision.RecoverFailure)
		{
			Failures++;
		}
	}
}
