using System;
using System.Numerics;

namespace DeepDungeon.SmartDiveTp
{
    /// <summary>
    /// Host adapter boundary. DDH implements this using Service / FFXIVClientStructs.
    /// The standalone module never references DDH, Dalamud, or Teleport.Protected directly.
    /// </summary>
    public interface ISmartDiveTpEnvironment
    {
        bool IsOnFrameworkThread { get; }

        bool TryGetLocalPlayer(out SmartDivePlayerState player);

        /// <summary>
        /// Safety / scope gate. Must veto normal and packet teleport unless the player is
        /// logged in and in the open world (not in a duty, deep dungeon, cutscene, or zone transition).
        /// </summary>
        bool AllowTeleport(in SmartDivePlayerState player, Vector3 target, out string? denialReason);

        /// <summary>
        /// XTP TeleportGround.TryFloorBelow equivalent. Return false if no safe floor is found.
        /// </summary>
        bool TryFindFloorBelow(Vector3 origin, float maxDistance, out Vector3 floor);

        /// <summary>
        /// XTP TP4FlyDive equivalent used to drop an in-flight player down before sending the packet.
        /// </summary>
        void SetFlyDiveCoordinates(Vector3 position);

        /// <summary>Normal coordinate teleport fallback (XTP TeleportMe / SetPos equivalent).</summary>
        void TeleportBySetPosition(Vector3 target);

        void RequestDismount();

        void ScheduleOnFrameworkThread(TimeSpan delay, Action action);

        /// <summary>
        /// Scan a signature and return the int32 at match+4, or 0 if unavailable.
        /// </summary>
        int ScanOpcode(string signature);

        /// <summary>
        /// Send one already-built packet. Return false and set error on failure.
        /// </summary>
        bool TrySendPacket(byte[] packet, out string? error);

        /// <summary>User-facing notification hook; DDH can localize these message codes.</summary>
        void NotifyUser(SmartDiveUserMessage message, string? detail = null);

        void Log(SmartDiveLogLevel level, string message);
    }
}
