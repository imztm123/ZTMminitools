using DeepDungeon.Fsd.Core;
using DeepDungeon.Fsd.Runtime;

namespace DeepDungeon.Fsd.Dalamud;

/// <summary>
/// Temporary suppress lease for the built-in movement speed hook. It never
/// changes MovementSpeedEnabled; the configured switch is only consulted when
/// deciding whether speed may be applied after all pause leases are released.
/// </summary>
internal static class BossKiteSpeedPauseBridge
{
    internal static bool OrthosGuard(in DeepDungeonStateSnapshot state, bool combat, bool alive) =>
        combat && alive && state is { IsValid: true, IsInDeepDungeonTerritory: true, IsInDuty: true,
            IsTransitioning: false, DungeonId: 3, Floor: 80, FloorKind: DeepDungeonFloorKind.Boss };

    internal static bool PilgrimGuard(in DeepDungeonStateSnapshot state,bool combat,bool alive) =>
        combat && alive && state is { IsValid:true, IsInDeepDungeonTerritory:true, IsInDuty:true,
            IsTransitioning:false, DungeonId:4, Floor:90, FloorKind:DeepDungeonFloorKind.Boss };

    internal static bool SuppressOrbitSpeed(in DeepDungeonStateSnapshot state, bool inCombat, bool orbitSelected) =>
        orbitSelected && inCombat && state is { IsValid: true, IsInDeepDungeonTerritory: true, IsInDuty: true,
            IsTransitioning: false, FloorKind: DeepDungeonFloorKind.Boss };

    public const string KiteLease = "boss-kite:orbit";
	public const string OffsetSyncSpeedLease = "offset:sync-pulse";
	private static readonly SpeedPauseLeaseSet Leases = new();
	public static bool IsPaused { get { lock (Leases) return Leases.IsPaused; } }
	public static void Acquire(string lease) { lock (Leases) Leases.Acquire(lease); }
	public static void Release(string lease) { lock (Leases) Leases.Release(lease); }
}
