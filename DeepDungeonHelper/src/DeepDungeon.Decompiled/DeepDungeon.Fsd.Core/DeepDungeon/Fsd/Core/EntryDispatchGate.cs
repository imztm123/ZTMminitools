namespace DeepDungeon.Fsd.Core;

public sealed class EntryDispatchGate
{
	private string _revision = string.Empty;

	private long _seenAt;

	private long _lastDispatchAt = long.MinValue;

	private bool _controlWasDisabled;

	public EntryDispatchReceipt? Pending { get; private set; }

	public void ObserveDisabledControl(string revision)
	{
		if (Pending.HasValue && revision == _revision)
		{
			_controlWasDisabled = true;
		}
	}

	public void Observe(string revision, long now, bool preservePending = false)
	{
		if (!(revision == _revision) || _controlWasDisabled)
		{
			_revision = revision;
			_controlWasDisabled = false;
			_seenAt = now;
			if (!preservePending)
			{
				_lastDispatchAt = long.MinValue;
				Pending = null;
			}
		}
	}

	public bool ResultStillUnconfirmed(long now)
	{
		if (Pending.HasValue)
		{
			return now - _lastDispatchAt >= InteractionTiming.GetRetryMilliseconds();
		}
		return false;
	}

	public void ClearReceipt()
	{
		Pending = null;
	}

	public bool IsStable(long now)
	{
		return now - _seenAt >= 150;
	}

	public bool CanDispatch(long now, bool sameActionStillOffered = false)
	{
		if ((!Pending.HasValue | sameActionStillOffered) && IsStable(now))
		{
			if (_lastDispatchAt != long.MinValue)
			{
				return now - _lastDispatchAt >= InteractionTiming.GetRetryMilliseconds();
			}
			return true;
		}
		return false;
	}

	public void RecordDispatch(long now, EntryDispatchReceipt? receipt = null)
	{
		_lastDispatchAt = now;
		if (receipt.HasValue)
		{
			Pending = receipt;
		}
	}
}
