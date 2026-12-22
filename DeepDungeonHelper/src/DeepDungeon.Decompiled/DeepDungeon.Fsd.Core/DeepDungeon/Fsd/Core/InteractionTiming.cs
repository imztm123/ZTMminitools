using System;

namespace DeepDungeon.Fsd.Core;

public static class InteractionTiming
{
	private static readonly TimeSpan NormalRetryInterval = TimeSpan.FromSeconds(1L);

	public static TimeSpan GetRetryInterval(bool aggressive = false)
	{
		if (!aggressive)
		{
			return NormalRetryInterval;
		}
		return TimeSpan.Zero;
	}

	public static int GetRetryMilliseconds(bool aggressive = false)
	{
		return (int)GetRetryInterval(aggressive).TotalMilliseconds;
	}
}
