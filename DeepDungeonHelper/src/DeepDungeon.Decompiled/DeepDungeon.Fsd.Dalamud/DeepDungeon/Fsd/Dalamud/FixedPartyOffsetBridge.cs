using System;

namespace DeepDungeon.Fsd.Dalamud;

/// <summary>
/// Single process-wide bridge between FSD fixed-party controllers and the
/// NewFolder3 Y-axis packet hook. Leases are reference-counted in the bridge;
/// the Y-axis controller owns the actual zero offset state.
/// </summary>
public static class FixedPartyOffsetBridge
{
	public static bool TeamRanged { get; internal set; }
	public static bool TeamActive { get; internal set; }
	public const string SelfDeathLease = "fixed-party:self-death";
	public const string PartyRaiseLease = "fixed-party:party-raise";
	public const string CombatRaiseLease = "combat:raise";
	public const string ChestRaiseLease = "chest:raise";

	private static Action<string, float>? _acquire;
	private static Action<string>? _release;
	private static readonly object Gate = new();
	private static readonly System.Collections.Generic.Dictionary<string, int> ActiveLeases = new(StringComparer.Ordinal);

	public static void Register(Action<string, float> acquire, Action<string> release)
	{
		lock (Gate)
		{
			_acquire = acquire;
			_release = release;
		}
	}

	public static void Unregister(Action<string, float> acquire, Action<string> release)
	{
		lock (Gate)
		{
			if (_acquire == acquire) _acquire = null;
			if (_release == release) _release = null;
			ActiveLeases.Clear();
		}
	}

	public static void Acquire(string lease)
	{
		Acquire(lease, 0f);
	}

	public static void Acquire(string lease, float targetOffset)
	{
		lock (Gate)
		{
			_acquire?.Invoke(lease, targetOffset);
			ActiveLeases[lease] = ActiveLeases.TryGetValue(lease, out int count) ? count + 1 : 1;
		}
	}

	public static void Release(string lease)
	{
		lock (Gate)
		{
			if (!ActiveLeases.TryGetValue(lease, out int count) || count <= 0)
			{
				return;
			}
			if (count == 1)
			{
				ActiveLeases.Remove(lease);
				_release?.Invoke(lease);
			}
			else
			{
				ActiveLeases[lease] = count - 1;
			}
		}
	}

	public static void AcquireOnce(string lease, float targetOffset = 0f)
	{
		lock (Gate)
		{
			if (ActiveLeases.ContainsKey(lease)) return;
			_acquire?.Invoke(lease, targetOffset);
			ActiveLeases[lease] = 1;
		}
	}

	public static void AcquireOrUpdate(string lease, float targetOffset)
	{
		lock (Gate)
		{
			_acquire?.Invoke(lease, targetOffset);
			ActiveLeases[lease] = ActiveLeases.TryGetValue(lease, out int count) ? Math.Max(1, count) : 1;
		}
	}

	public static bool IsActive(string lease)
	{
		lock (Gate)
		{
			return ActiveLeases.ContainsKey(lease);
		}
	}

	public static void ForceRelease(string lease)
	{
		lock (Gate)
		{
			if (!ActiveLeases.Remove(lease)) return;
			_release?.Invoke(lease);
		}
	}
}
