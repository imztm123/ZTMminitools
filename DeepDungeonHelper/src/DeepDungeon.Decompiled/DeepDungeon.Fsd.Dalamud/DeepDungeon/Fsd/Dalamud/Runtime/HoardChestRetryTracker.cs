// Deep Dungeon Helper modification notice:
// Based on transparent-duck/NewFolder3. Modified by LeftEarbud, 2026-12-23.
// Released under GNU GPLv3; see LICENSE (AS IS, NO WARRANTY).
using System;
using System.Collections.Generic;
using System.Numerics;
using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Dalamud.Runtime.Floor;

namespace DeepDungeon.Fsd.Dalamud.Runtime;

internal enum HoardChestLifecycleState
{
	RevealedUnopened,
	RetryPending,
	ExhaustedUnconfirmed,
	ConfirmedCompleted,
	ExternallyCompleted,
	Cancelled
}

[Flags]
internal enum HoardInterruptionFlags
{
	None = 0,
	InCombat = 1,
	PlayerDead = 2,
	ActionsBlocked = 4,
	MovementBlocked = 8,
	MaskedDt = 16
}

internal readonly record struct HoardOpportunity(bool Direct=false,bool Clear=false,int Blockers=0,
    bool Isolated=false,bool Distant=false);

internal sealed class HoardChestRetryEntry
{
	internal const uint BandedChestBaseId = 2007543u;

	private const int MaxInteractionRetries = 3;

	private const int MaxObservationRetries = 3;

    // A blocked reveal is parked once, not retried every route rebuild.
    // Keep the original floor entry, active-time budget and loot attribution.
    private DateTime _parked,_betterSince,_idleSince;
    private int _blockers;
    private bool _otherWork;
    internal bool Parked => _parked!=default && IsRetryPending;
    internal bool Returned { get; private set; }

    internal bool Park(DateTime now,int blockers)
    {
        if (!IsPending || Parked || InteractionFailures!=0 || ActiveSeconds>=MaxActiveSeconds) return false;
        if (Returned || ObservationFailures>=MaxObservationRetries)
        {
            MarkExhausted("bounded-return-failed",now);
            return false;
        }
        ++ObservationFailures;
        _blockers=blockers;
        _parked=now;
        _idleSince=_betterSince=default;
        _otherWork=false;
        State=HoardChestLifecycleState.RetryPending;
        NextRetryAtUtc=now.AddSeconds(5);
        LastFailureReason="waiting-for-clearance";
        return true;
    }

    internal void OtherWorkCompleted() { if(Parked) _otherWork=true; }

    internal bool Recheck(DateTime now,bool idle,bool allowed,HoardOpportunity opportunity)
    {
        if(!Parked) return false;
        if(now<_parked || (now-_parked).TotalSeconds>=150)
        {
            MarkExhausted("clearance-window-expired",now);
            return true;
        }
        if (!allowed || !idle) { _betterSince=_idleSince=default; return false; }
        if (_idleSince==default) _idleSince=now;
        bool better=opportunity.Direct || opportunity.Clear ||
            (opportunity.Blockers>0 && opportunity.Blockers<_blockers && opportunity.Isolated) ||
            (opportunity.Distant && _otherWork);
        if (!better) _betterSince=default;
        else if (_betterSince==default) _betterSince=now;
        if (better && now>=NextRetryAtUtc && (now-_betterSince).TotalMilliseconds>=600)
        {
            Returned=true;
            _parked=NextRetryAtUtc=default;
            State=HoardChestLifecycleState.RevealedUnopened;
            LastFailureReason="clearance-recheck";
            return true;
        }
        if ((now-_idleSince).TotalSeconds<8) return false;
        MarkExhausted("no-clearance-change",now);
        return true;
    }
	private const double MaxActiveSeconds = 45.0;

	private readonly byte _floor;

	internal ulong EntityId { get; private set; }

	internal Vector3 Position { get; private set; }

	internal HoardChestLifecycleState State { get; private set; } = HoardChestLifecycleState.RevealedUnopened;

	internal int InteractionFailures { get; private set; }

	internal int ObservationFailures { get; private set; }

	internal double ActiveSeconds { get; private set; }

	internal DateTime NextRetryAtUtc { get; private set; }

	internal string LastFailureReason { get; private set; } = string.Empty;

	internal HoardInterruptionFlags LastInterruptionFlags { get; private set; }

	internal int InterruptionCount { get; private set; }

	private DateTime LastInterruptionLogAtUtc;

	internal bool LastTargetable { get; private set; }

	internal byte LastNativeState { get; private set; }

	internal byte LastNativeFlags { get; private set; }

	internal int LastHoardCount { get; private set; } = -1;

	internal NativeTreasureCompletionKind LastCompletionKind { get; private set; }

	internal bool IsPending => State == HoardChestLifecycleState.RevealedUnopened || State == HoardChestLifecycleState.RetryPending || State == HoardChestLifecycleState.Cancelled;

	internal bool IsHistoricalCancelled { get; private set; }

	internal bool IsBlockingPending => State == HoardChestLifecycleState.RevealedUnopened || State == HoardChestLifecycleState.RetryPending || (State == HoardChestLifecycleState.Cancelled && !IsHistoricalCancelled);

	internal bool IsRetryPending => State == HoardChestLifecycleState.RetryPending;

	internal bool IsActive { get; private set; }

	internal void MarkActive()
	{
		IsActive = true;
	}

	internal void MarkInactive()
	{
		IsActive = false;
	}

	internal bool IsResolvedOrExhausted => State == HoardChestLifecycleState.ConfirmedCompleted || State == HoardChestLifecycleState.ExternallyCompleted || State == HoardChestLifecycleState.ExhaustedUnconfirmed;

	internal bool IsExhausted => State == HoardChestLifecycleState.ExhaustedUnconfirmed;

	internal HoardChestRetryEntry(byte floor, Vector3 position, ulong entityId)
	{
		_floor = floor;
		Position = position;
		EntityId = entityId;
	}

	internal bool Observe(FloorChestEvidence chest, DateTime now, int hoardCount)
	{
        // A neighbouring actor cannot inherit a delayed return or its reward.
        if ((Parked || Returned) && (EntityId!=0 && EntityId!=chest.Object.EntityId ||
            Vector3.DistanceSquared(Position,chest.Object.Position)>.25f)) return false;
		EntityId = chest.Object.EntityId;
		Position = chest.Object.Position;
		LastHoardCount = hoardCount;
		bool flag = chest.NativeStateAvailable && chest.NativeCompletionKind == NativeTreasureCompletionKind.TreasureState && NativeTreasureCompletionPlanner.IsOpenedState((byte)chest.State, (byte)chest.Flags);
		bool flag2 = LastTargetable != chest.Object.IsTargetable || LastNativeState != (byte)chest.State || LastNativeFlags != (byte)chest.Flags || LastCompletionKind != chest.NativeCompletionKind;
		LastTargetable = chest.Object.IsTargetable;
		LastNativeState = (byte)chest.State;
		LastNativeFlags = (byte)chest.Flags;
		LastCompletionKind = chest.NativeCompletionKind;
		if (flag)
		{
			bool num = State != HoardChestLifecycleState.ConfirmedCompleted;
			if (num)
			{
				MarkCompleted("native-treasure-opened", now);
			}
			return num;
		}
		if (State == HoardChestLifecycleState.ConfirmedCompleted || State == HoardChestLifecycleState.ExternallyCompleted || State == HoardChestLifecycleState.ExhaustedUnconfirmed)
		{
			return false;
		}
		if (State == HoardChestLifecycleState.RevealedUnopened && flag2)
		{
			Log("observed", now);
		}
		return false;
	}

	internal void BeginAttemptIfReady(DateTime now)
	{
		if (!Parked && State == HoardChestLifecycleState.RetryPending && now >= NextRetryAtUtc)
		{
			State = HoardChestLifecycleState.RevealedUnopened;
			NextRetryAtUtc = DateTime.MinValue;
		}
	}

	internal bool AddActiveTime(double seconds, DateTime now)
	{
		if (!IsPending || seconds <= 0.0)
		{
			return false;
		}
		ActiveSeconds += seconds;
		if (ActiveSeconds >= MaxActiveSeconds)
		{
			MarkExhausted("active-time-limit", now);
			return true;
		}
		return false;
	}

	internal void RecordInterruption(HoardInterruptionFlags interruptionFlags, string reason, DateTime now)
	{
		if (IsResolvedOrExhausted)
		{
			return;
		}
		HoardInterruptionFlags previousFlags = LastInterruptionFlags;
		InterruptionCount++;
		LastInterruptionFlags = interruptionFlags;
		LastFailureReason = reason;
		if (previousFlags != interruptionFlags || LastInterruptionLogAtUtc == DateTime.MinValue || LastInterruptionLogAtUtc + TimeSpan.FromSeconds(5.0) <= now)
		{
			LastInterruptionLogAtUtc = now;
			Log("interrupted-pause[" + interruptionFlags + "]", now);
		}
	}

	internal void RecordFailure(bool navigationFailure, bool interrupted, string reason, DateTime now, HoardInterruptionFlags interruptionFlags = HoardInterruptionFlags.None)
	{
		if (Parked || State == HoardChestLifecycleState.ConfirmedCompleted || State == HoardChestLifecycleState.ExternallyCompleted || State == HoardChestLifecycleState.ExhaustedUnconfirmed || State == HoardChestLifecycleState.Cancelled)
		{
			return;
		}
		LastFailureReason = reason;
		if (ActiveSeconds >= MaxActiveSeconds)
		{
			MarkExhausted("active-time-limit", now);
			return;
		}
		if (interrupted)
		{
			HoardInterruptionFlags previousFlags = LastInterruptionFlags;
			InterruptionCount++;
			LastInterruptionFlags = interruptionFlags;
			State = HoardChestLifecycleState.RetryPending;
			NextRetryAtUtc = now.AddSeconds(1.5);
			if (previousFlags != interruptionFlags || LastInterruptionLogAtUtc == DateTime.MinValue || LastInterruptionLogAtUtc + TimeSpan.FromSeconds(5.0) <= now)
			{
				LastInterruptionLogAtUtc = now;
				Log("interrupted-pause[" + interruptionFlags + "]", now);
			}
			return;
		}
		if (navigationFailure)
		{
			ObservationFailures++;
			if (ObservationFailures > MaxObservationRetries)
			{
				MarkExhausted("observation-retries-exhausted", now);
				return;
			}
			State = HoardChestLifecycleState.RetryPending;
			NextRetryAtUtc = now + Backoff(ObservationFailures, navigation: true);
		}
		else
		{
			InteractionFailures++;
			if (InteractionFailures > MaxInteractionRetries)
			{
				MarkExhausted("interaction-retries-exhausted", now);
				return;
			}
			State = HoardChestLifecycleState.RetryPending;
			NextRetryAtUtc = now + Backoff(InteractionFailures, navigation: false);
		}
		Log("failure", now);
	}

	internal void MarkCompleted(string reason, DateTime now)
	{
		if (State == HoardChestLifecycleState.ConfirmedCompleted || State == HoardChestLifecycleState.ExternallyCompleted)
		{
			return;
		}
		State = HoardChestLifecycleState.ConfirmedCompleted;
		NextRetryAtUtc = DateTime.MinValue;
		Log("completed:" + reason, now);
	}

	internal void MarkExternallyCompleted(int hoardCount, string reason, DateTime now)
	{
		if (!IsPending || IsHistoricalCancelled)
		{
			return;
		}
		State = HoardChestLifecycleState.ExternallyCompleted;
		LastHoardCount = hoardCount;
		NextRetryAtUtc = DateTime.MinValue;
		LastFailureReason = "hoard-count-increased:" + reason;
		Log("external-completed:" + reason, now);
	}

	internal void ReopenIfCancelled()
	{
		if (State == HoardChestLifecycleState.Cancelled && !IsHistoricalCancelled)
		{
			State = HoardChestLifecycleState.RevealedUnopened;
			NextRetryAtUtc = DateTime.MinValue;
			LastFailureReason = string.Empty;
			IsHistoricalCancelled = false;
		}
	}

	internal void MarkCancelled(string reason, DateTime now, bool historical = false)
	{
		if (State == HoardChestLifecycleState.ConfirmedCompleted || State == HoardChestLifecycleState.ExternallyCompleted || State == HoardChestLifecycleState.ExhaustedUnconfirmed)
		{
			return;
		}
		State = HoardChestLifecycleState.Cancelled;
		IsHistoricalCancelled = historical;
		NextRetryAtUtc = DateTime.MinValue;
		LastFailureReason = reason;
		Log("cancelled", now);
	}

	internal void MarkExhausted(string reason, DateTime now)
	{
		if (State == HoardChestLifecycleState.ConfirmedCompleted || State == HoardChestLifecycleState.ExternallyCompleted)
		{
			return;
		}
		if (State != HoardChestLifecycleState.ExhaustedUnconfirmed)
		{
			State = HoardChestLifecycleState.ExhaustedUnconfirmed;
			NextRetryAtUtc = DateTime.MinValue;
			LastFailureReason = reason;
			Service.Log?.Warning($"[HoardChest] floor={_floor} state=ExhaustedUnconfirmed entity={EntityId} reason={reason} activeSec={ActiveSeconds:0.0} interactionFailures={InteractionFailures} observationFailures={ObservationFailures} position=({Position.X:0.0},{Position.Y:0.0},{Position.Z:0.0})");
		}
	}

	private static TimeSpan Backoff(int failures, bool navigation)
	{
		if (navigation)
		{
			return failures switch
			{
				1 => TimeSpan.FromSeconds(2.0), 
				2 => TimeSpan.FromSeconds(4.0), 
				_ => TimeSpan.FromSeconds(6.0), 
			};
		}
		return failures switch
		{
			1 => TimeSpan.FromSeconds(2.0), 
			2 => TimeSpan.FromSeconds(4.0), 
			_ => TimeSpan.FromSeconds(8.0), 
		};
	}

	private void Log(string eventName, DateTime now)
	{
		Service.Log?.Info($"[HoardChest] floor={_floor} event={eventName} state={State} entity={EntityId} targetable={LastTargetable} nativeState={LastNativeState} nativeFlags={LastNativeFlags} completionKind={LastCompletionKind} hoardCount={LastHoardCount} activeSec={ActiveSeconds:0.0} interactionFailures={InteractionFailures} observationFailures={ObservationFailures} interrupted={InterruptionCount} interruptionFlags={LastInterruptionFlags} retryInSec={(NextRetryAtUtc > now ? (NextRetryAtUtc - now).TotalSeconds : 0.0):0.0} reason={LastFailureReason} position=({Position.X:0.0},{Position.Y:0.0},{Position.Z:0.0})");
	}
}

internal sealed class HoardChestRetryTracker
{
	private const float PositionClusterMeters = 2f;

	private readonly byte _floor;

	private readonly List<HoardChestRetryEntry> _entries = new List<HoardChestRetryEntry>();

	internal HoardChestRetryTracker(byte floor)
	{
		_floor = floor;
	}

	internal bool HasPending
	{
		get
		{
			foreach (HoardChestRetryEntry entry in _entries)
			{
				if (entry.IsPending)
				{
					return true;
				}
			}
			return false;
		}
	}

    internal HoardChestRetryEntry ParkedChest
    {
        get
        {
            foreach(var entry in _entries) if(entry.Parked) return entry;
            return null;
        }
    }

	internal bool HasBlockingPending
	{
		get
		{
			foreach (HoardChestRetryEntry entry in _entries)
			{
				if (entry.IsBlockingPending)
				{
					return true;
				}
			}
			return false;
		}
	}

	// This read-only view never releases a retry or changes hoard/exit ownership.
	internal (int Pending, int Waiting, int RemainingMs) SprintRetryWindow(DateTime now)
	{
		int pending = 0, waiting = 0;
		double remaining = 0;
		foreach (var entry in _entries)
		{
			if (!entry.IsRetryPending) continue;
			pending++;
			if (entry.NextRetryAtUtc <= now) continue;
			waiting++;
			remaining = Math.Max(remaining, (entry.NextRetryAtUtc - now).TotalMilliseconds);
		}
		return (pending, waiting, (int)Math.Min(int.MaxValue, Math.Ceiling(remaining)));
	}

	internal bool HasRetryPending
	{
		get
		{
			foreach (HoardChestRetryEntry entry in _entries)
			{
				if (entry.IsRetryPending)
				{
					return true;
				}
			}
			return false;
		}
	}

	internal bool HasResolvedOrExhausted
	{
		get
		{
			foreach (HoardChestRetryEntry entry in _entries)
			{
				if (entry.IsResolvedOrExhausted)
				{
					return true;
				}
			}
			return false;
		}
	}

	internal HoardChestRetryEntry GetOrCreate(Vector3 position)
	{
		HoardChestRetryEntry hoardChestRetryEntry = Find(position);
		if (hoardChestRetryEntry != null)
		{
			return hoardChestRetryEntry;
		}
		HoardChestRetryEntry hoardChestRetryEntry2 = new HoardChestRetryEntry(_floor, position, 0uL);
		_entries.Add(hoardChestRetryEntry2);
		return hoardChestRetryEntry2;
	}

	internal HoardChestRetryEntry? Find(Vector3 position)
	{
		HoardChestRetryEntry hoardChestRetryEntry = null;
		float num = PositionClusterMeters * PositionClusterMeters;
		foreach (HoardChestRetryEntry entry in _entries)
		{
			float num2 = Vector3.DistanceSquared(entry.Position, position);
			if (num2 <= num)
			{
				num = num2;
				hoardChestRetryEntry = entry;
			}
		}
		return hoardChestRetryEntry;
	}

	internal bool Observe(FloorChestEvidence chest, DateTime now, int hoardCount)
	{
		if (chest.Kind != FloorChestKind.Banded)
		{
			return false;
		}
		HoardChestRetryEntry orCreate = GetOrCreate(chest.Object.Position);
		return orCreate.Observe(chest, now, hoardCount);
	}

	internal string LastCompletionFailureReason { get; private set; } = string.Empty;

	internal bool TryGetActiveAttributionTarget(out ulong entityId, out Vector3 position)
	{
		entityId = 0uL;
		position = default(Vector3);
		HoardChestRetryEntry? active = null;
		foreach (HoardChestRetryEntry entry in _entries)
		{
			if (!entry.IsActive || (entry.State != HoardChestLifecycleState.RevealedUnopened && entry.State != HoardChestLifecycleState.RetryPending && entry.State != HoardChestLifecycleState.Cancelled))
			{
				continue;
			}
			if (active != null)
			{
				return false;
			}
			active = entry;
		}
		if (active == null)
		{
			return false;
		}
		entityId = active.EntityId;
		position = active.Position;
		return true;
	}

	internal bool MarkCompletedByHoardCount(int previousCount, int currentCount, DateTime now, Vector3? targetPosition = null, ulong targetEntityId = 0uL)
	{
		if (currentCount <= previousCount)
		{
			LastCompletionFailureReason = "count-not-increased";
			return false;
		}
		List<HoardChestRetryEntry> candidates = new List<HoardChestRetryEntry>();
		List<HoardChestRetryEntry> activeCandidates = new List<HoardChestRetryEntry>();
		foreach (HoardChestRetryEntry entry in _entries)
		{
			bool eligible = entry.State == HoardChestLifecycleState.RevealedUnopened
				|| entry.State == HoardChestLifecycleState.RetryPending
				|| (entry.State == HoardChestLifecycleState.Cancelled && !entry.IsHistoricalCancelled);
			if (!eligible)
			{
				continue;
			}
			if (targetEntityId != 0uL && entry.EntityId != targetEntityId)
			{
				continue;
			}
			if (targetPosition.HasValue && Vector3.DistanceSquared(entry.Position, targetPosition.Value) > 4f)
			{
				continue;
			}
			candidates.Add(entry);
			if (entry.IsActive)
			{
				activeCandidates.Add(entry);
			}
		}
		HoardChestRetryEntry? selected = null;
		if (activeCandidates.Count == 1)
		{
			selected = activeCandidates[0];
		}
		else if (candidates.Count == 1 && activeCandidates.Count == 0)
		{
			selected = candidates[0];
		}
		if (selected == null)
		{
			LastCompletionFailureReason = candidates.Count == 0 ? "no-matching-target" : "ambiguous-targets";
			return false;
		}
		selected.MarkExternallyCompleted(currentCount, "hoard-count-increased", now);
		LastCompletionFailureReason = string.Empty;
		return true;
	}

	internal bool CancelPending(Vector3 position, string reason, DateTime now, bool historical = false)
	{
		HoardChestRetryEntry? entry = Find(position);
		if (entry == null)
		{
			return false;
		}
		if (entry.State != HoardChestLifecycleState.RetryPending && entry.State != HoardChestLifecycleState.RevealedUnopened)
		{
			return false;
		}
		entry.MarkCancelled(reason, now, historical);
		return true;
	}

	internal bool IsExhaustedTargetWithNoOtherTryableChests(Vector3 targetPosition, out HoardChestRetryEntry? target)
	{
		target = Find(targetPosition);
		if (target == null || !target.IsExhausted)
		{
			return false;
		}
		foreach (HoardChestRetryEntry entry in _entries)
		{
			if (ReferenceEquals(entry, target))
			{
				continue;
			}
			if (!entry.IsResolvedOrExhausted && !entry.IsHistoricalCancelled)
			{
				return false;
			}
		}
		return true;
	}

	internal bool ShouldSuppressSite(Vector3 position)
	{
		HoardChestRetryEntry hoardChestRetryEntry = Find(position);
		if (hoardChestRetryEntry == null)
		{
			return false;
		}
		return hoardChestRetryEntry.Parked || hoardChestRetryEntry.IsResolvedOrExhausted || hoardChestRetryEntry.IsHistoricalCancelled;
	}
}
