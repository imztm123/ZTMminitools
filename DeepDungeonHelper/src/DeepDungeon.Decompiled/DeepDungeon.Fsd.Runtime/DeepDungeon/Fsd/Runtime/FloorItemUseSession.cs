using System;
using System.Collections.Generic;
using DeepDungeon.Fsd.Core;

namespace DeepDungeon.Fsd.Runtime;

public sealed class FloorItemUseSession
{
	private readonly Dictionary<FloorItemUseKey, int> _unconfirmedAttempts = new Dictionary<FloorItemUseKey, int>();

	private readonly Dictionary<FloorItemUseKey, DateTime> _deferredItemsUntilUtc = new Dictionary<FloorItemUseKey, DateTime>();

	public PendingFloorItemUse? Pending { get; private set; }

	public DateTime NextUseAtUtc { get; private set; } = DateTime.MinValue;

	public bool DispatchedThisUpdate { get; private set; }

	public void BeginUpdate()
	{
		DispatchedThisUpdate = false;
	}

	public bool IsBlocked(FloorItemUseKey key, DateTime now)
	{
		if (!_deferredItemsUntilUtc.TryGetValue(key, out var value))
		{
			return false;
		}
		if (now < value)
		{
			return true;
		}
		_deferredItemsUntilUtc.Remove(key);
		_unconfirmedAttempts.Remove(key);
		return false;
	}

	public void DelayRejectedRequest(DateTime now)
	{
		NextUseAtUtc = now.AddSeconds(1.0);
	}

	public PendingFloorItemUse Begin(FloorItemUseKey key, FloorItemUsePurpose purpose, int countBeforeDispatch, DateTime dispatchedAtUtc, string reason, bool blocksFloorSetup, long sightLogSequenceBeforeDispatch, long mazerootLogSequenceBeforeDispatch, long intuitionAttemptId)
	{
		int num = ((!_unconfirmedAttempts.TryGetValue(key, out var value)) ? 1 : (value + 1));
		_unconfirmedAttempts[key] = num;
		Pending = new PendingFloorItemUse
		{
			Key = key,
			Purpose = purpose,
			CountBeforeDispatch = countBeforeDispatch,
			AttemptNumber = num,
			DispatchedAtUtc = dispatchedAtUtc,
			Reason = reason,
			BlocksFloorSetup = blocksFloorSetup,
			SightLogSequenceBeforeDispatch = sightLogSequenceBeforeDispatch,
			MazerootLogSequenceBeforeDispatch = mazerootLogSequenceBeforeDispatch,
			IntuitionAttemptId = intuitionAttemptId
		};
		DispatchedThisUpdate = true;
		NextUseAtUtc = dispatchedAtUtc.AddMilliseconds(3000.0);
		return Pending;
	}

	public FloorItemUseConfirmationDecisionKind Observe(int currentCount, bool authoritativeConfirmation, DateTime now)
	{
		PendingFloorItemUse pendingFloorItemUse = Pending ?? throw new InvalidOperationException("No pending floor item request.");
		int elapsedMilliseconds = (int)Math.Clamp((now - pendingFloorItemUse.DispatchedAtUtc).TotalMilliseconds, 0.0, 2147483647.0);
		return FloorItemUseConfirmationPolicy.Decide(new FloorItemUseConfirmationSnapshot(pendingFloorItemUse.CountBeforeDispatch, currentCount, pendingFloorItemUse.AuthoritativeConfirmationObserved | authoritativeConfirmation, pendingFloorItemUse.AttemptNumber, elapsedMilliseconds));
	}

	public void Confirm(PendingFloorItemUse pending)
	{
		if (Pending == pending)
		{
			_unconfirmedAttempts.Remove(pending.Key);
			Pending = null;
		}
	}

	public void ReleaseForRetry(PendingFloorItemUse pending)
	{
		if (Pending == pending)
		{
			Pending = null;
		}
	}

	public void Exhaust(PendingFloorItemUse pending, DateTime now)
	{
		if (Pending == pending)
		{
			_deferredItemsUntilUtc[pending.Key] = now.AddMilliseconds(3000.0);
			Pending = null;
		}
	}

	public void Cancel()
	{
		Pending = null;
		_unconfirmedAttempts.Clear();
		_deferredItemsUntilUtc.Clear();
		NextUseAtUtc = DateTime.MinValue;
		DispatchedThisUpdate = false;
	}
}
