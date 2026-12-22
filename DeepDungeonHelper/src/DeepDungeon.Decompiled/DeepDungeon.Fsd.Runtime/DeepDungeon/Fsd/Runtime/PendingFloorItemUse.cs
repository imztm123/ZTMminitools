using System;

namespace DeepDungeon.Fsd.Runtime;

public sealed class PendingFloorItemUse
{
	private bool _unconfirmedRecorded;

	public required FloorItemUseKey Key { get; init; }

	public required FloorItemUsePurpose Purpose { get; init; }

	public required int CountBeforeDispatch { get; init; }

	public required int AttemptNumber { get; init; }

	public required DateTime DispatchedAtUtc { get; init; }

	public required string Reason { get; init; }

	public bool BlocksFloorSetup { get; init; }

	public long SightLogSequenceBeforeDispatch { get; init; }

	public long MazerootLogSequenceBeforeDispatch { get; init; }

	public long IntuitionAttemptId { get; init; }

	public bool AuthoritativeConfirmationObserved { get; private set; }

	public void ObserveAuthoritativeConfirmation()
	{
		AuthoritativeConfirmationObserved = true;
	}

	public bool TryRecordUnconfirmed()
	{
		if (_unconfirmedRecorded)
		{
			return false;
		}
		_unconfirmedRecorded = true;
		return true;
	}
}
