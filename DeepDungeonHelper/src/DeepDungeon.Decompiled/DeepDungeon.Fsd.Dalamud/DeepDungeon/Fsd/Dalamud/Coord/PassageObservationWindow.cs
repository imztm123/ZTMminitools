namespace DeepDungeon.Fsd.Dalamud.Coord;

// Route rebuilds may read the same object snapshot many times.
internal sealed class PassageObservationWindow
{
	private long? _firstEmptyAt;
	private long _sequence;

	internal void Reset() => _firstEmptyAt = null;

	internal bool AwaitingConfirmation(int lampCount, bool valid, long sequence, long now)
	{
		if (lampCount != 0 || !valid)
		{
			Reset();
			return lampCount == 0;
		}
		if (!_firstEmptyAt.HasValue)
		{
			_firstEmptyAt = now;
			_sequence = sequence;
		}
		return now - _firstEmptyAt.Value < 3000 || sequence <= _sequence;
	}
}
