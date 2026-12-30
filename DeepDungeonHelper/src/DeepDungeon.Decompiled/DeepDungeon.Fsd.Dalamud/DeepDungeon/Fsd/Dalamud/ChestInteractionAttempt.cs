using System;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;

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
	internal bool SilverCapacityDeferred;
	private uint _dispatchingSilver;
	private uint? _earlySilver;
	internal uint SilverEntity => _dispatchingSilver != 0 ? _dispatchingSilver : EntityId;

	internal void BeginSilver(uint entity)
	{
		_dispatchingSilver = entity;
		_earlySilver = null;
	}

	internal bool ObserveSilver(uint row)
	{
		if (Waypoint.Kind != FloorChestKind.Silver || row == 0 || PendingSilverOvercapStoneRowId.HasValue ||
			SilverCapacityDeferred || _earlySilver.HasValue) return false;
		if (_dispatchingSilver != 0)
		{
			if (EntityId != 0 && EntityId != _dispatchingSilver) return false;
			_earlySilver = row;
			return true;
		}
		if (AwaitingSilverReopen || EntityId == 0 || NativeDispatchCount == 0 || AcceptanceRecorded) return false;
		PendingSilverOvercapStoneRowId = row;
		return true;
	}

	internal void EndSilver(bool sent)
	{
		if (sent && _dispatchingSilver != 0 && _earlySilver.HasValue)
			PendingSilverOvercapStoneRowId = _earlySilver;
		_dispatchingSilver = 0;
		_earlySilver = null;
	}

	internal bool AwaitingSilverReopen;
	internal bool SilverReopenDispatched;

	internal Runtime.Floor.GoldReceipt Gold;
    // A TW-only, unverified coffer is skipped for this floor, never marked looted.
    internal bool GoldCapacityDeferred;
    internal bool GoldSlotsKnownFree;
    internal bool NeedsGoldRetry=>Gold!=null && Gold.IsOwner(this) && Gold.Pending;
    internal bool NeedsCapacityRetry=>NeedsGoldRetry || NeedsSilverRetry;
    internal bool AwaitingReopen=>AwaitingSilverReopen || NeedsGoldRetry && Gold!.AwaitingReopen;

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
