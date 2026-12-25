using DeepDungeon.Fsd.Core;

namespace DeepDungeon.Fsd.Dalamud;

/// <summary>
/// Temporary suppress lease for the built-in movement speed hook. It never
/// changes MovementSpeedEnabled; the configured switch is only consulted when
/// deciding whether speed may be applied after all pause leases are released.
/// </summary>
internal static class BossKiteSpeedPauseBridge
{
	public const string KiteLease = "boss-kite:orbit";
	public const string OffsetSyncSpeedLease = "offset:sync-pulse";
	private static readonly SpeedPauseLeaseSet Leases = new();
	public static bool IsPaused { get { lock (Leases) return Leases.IsPaused; } }
	public static void Acquire(string lease) { lock (Leases) Leases.Acquire(lease); }
	public static void Release(string lease) { lock (Leases) Leases.Release(lease); }
}
