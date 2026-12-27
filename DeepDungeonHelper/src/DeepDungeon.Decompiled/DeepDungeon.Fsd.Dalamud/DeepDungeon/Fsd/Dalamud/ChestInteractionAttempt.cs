using System;

namespace DeepDungeon.Fsd.Dalamud;

internal sealed class ChestInteractionAttempt
{
	internal uint EntityId;

	internal DateTime InteractionStartedAtUtc;

	internal long EvidenceSequenceAtStart;

	internal DateTime NextInteractAt;

	internal DateTime NextRejectionDiagnosticAt;

	internal DateTime NextNativeAttemptDiagnosticAt;

	internal bool Reapproaching;

	internal bool AcceptanceRecorded;

	internal uint? PendingGoldOvercapSlotIndex;

	internal uint? PendingSilverOvercapStoneRowId;

	internal bool SilverReliefIssued;
	internal bool AwaitingSilverReopen;
	internal bool SilverReopenDispatched;

	internal bool NeedsSilverRetry => PendingSilverOvercapStoneRowId.HasValue || AwaitingSilverReopen;

	internal void PrepareSilverReopen()
	{
		// Retain the exact entity. Only the next real dispatch starts a new completion window.
		PendingSilverOvercapStoneRowId = null;
		AwaitingSilverReopen = true;
		AcceptanceRecorded = false;
		NextInteractAt = DateTime.MinValue;
		Reapproaching = false;
	}

	internal int InteractionCallCount;

	internal int NativeDispatchCount;

	internal ulong? LastNativeReturn;

	internal DateTime NextWaitDiagnosticAt;

	internal string? LastWaitDiagnosticReason;

	internal string? LastRejectionReason;

	internal ChestInteractionTarget Waypoint { get; }

	internal ChestInteractionAttempt(ChestInteractionTarget waypoint)
	{
		Waypoint = waypoint;
	}
}
