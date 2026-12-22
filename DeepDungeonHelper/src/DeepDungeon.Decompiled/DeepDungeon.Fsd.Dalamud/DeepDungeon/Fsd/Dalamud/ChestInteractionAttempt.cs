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
