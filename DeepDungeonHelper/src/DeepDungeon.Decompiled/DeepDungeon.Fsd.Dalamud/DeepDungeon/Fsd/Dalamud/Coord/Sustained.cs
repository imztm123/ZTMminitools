using System;
using System.Collections.Generic;

namespace DeepDungeon.Fsd.Dalamud.Coord;

internal sealed class Sustained<T> where T : notnull
{
	private readonly int _requiredSamples;

	private T? _pending;

	private int _pendingCount;

	private long _seq;

	internal Observation<T> Current { get; private set; }

	internal T? Pending => _pending;

	internal Sustained(T initial, int requiredSamples = 3)
	{
		ArgumentOutOfRangeException.ThrowIfLessThan(requiredSamples, 1, "requiredSamples");
		_requiredSamples = requiredSamples;
		Current = new Observation<T>(initial, DateTime.MinValue, 0L);
	}

	internal bool Sample(T value, DateTime now)
	{
		if (EqualityComparer<T>.Default.Equals(value, Current.Value))
		{
			_pending = default;
			_pendingCount = 0;
			return false;
		}
		if (!EqualityComparer<T>.Default.Equals(value, _pending))
		{
			_pending = value;
			_pendingCount = 1;
		}
		else if (++_pendingCount < _requiredSamples)
		{
			return false;
		}
		_pending = default;
		_pendingCount = 0;
		Current = new Observation<T>(value, now, ++_seq);
		return true;
	}
}
